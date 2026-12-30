using Game.Core.GM_Config;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Framework.Core.task;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_ServerAdmin;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using SqlSugar;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System;

namespace Game.Core.GM_MailMessage
{
    public sealed class GM_MailMsgMgr
    {
        public static GM_MailMsgMgr Instance { get; } = new();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private const int RewardOverflowSourceType = 100004;
        public int Capacity { get; private set; }

        private readonly TimerTaskWorker deliveryWorker;

        private GM_MailMsgMgr()
        {
            deliveryWorker = new TimerTaskWorker("MailDeliveryWorker", TickMail, interval: 1f, delay: 1f);
        }

        public void Configure(int capacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity), "MailboxCapacity must be explicitly configured.");
            Capacity = capacity;
        }
        public MailResult Execute(long playerId, MailAction action, long mailId = 0)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return ExecuteLocked(playerId, action, mailId);
        }
        private MailResult ExecuteLocked(long playerId, MailAction action, long mailId)
        {
            try
            {
                if (playerId <= 0 || Capacity <= 0 || !Enum.IsDefined(typeof(MailAction), action))
                    return new MailResult { Status = MailStatus.Invalid };
                if (action is MailAction.Summary or MailAction.Headers && Cached(playerId, action) is MailResult cached) return cached;
                var result = action == MailAction.Summary ? ReadSummary(playerId) : RunTransaction(playerId, action, mailId);
                Synchronize(playerId, result);
                if (action == MailAction.Summary) result.Items = Array.Empty<MailData>();
                return result;
            }
            catch (Exception ex) { logger.Error(ex, "Mail operation failed."); return new MailResult { Status = ex is ItemRewardConfigurationException || ex is OverflowException ? MailStatus.InvalidReward : MailStatus.Failed }; }
        }

        public MailResult Send(MailSendCommand command)
        {
            if (Capacity <= 0) return new MailResult { Status = MailStatus.Failed };
            if (!MailRules.ValidSend(command) || command.SourceType is RewardOverflowSourceType or AdminSource)
                return new MailResult { Status = MailStatus.Invalid };
            if (command.Rewards.Any(r => GM_ConfigMgr.Instance.Get<Item>(r.ItemId.ToString()) == null))
                return new MailResult { Status = MailStatus.InvalidReward };
            using var lease = PlayerOperationLock.Acquire(command.PlayerId);
            using (lease.Enter())
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                try
                {
                    db.Ado.BeginTran(); LockPlayer(db, command.PlayerId);
                    var result = new MailResult { Status = MailStatus.Success };
                    Mailmessage previous = command.SourceKey == null ? null : db.Queryable<Mailmessage>().First(m =>
                        m.toPlayerId == command.PlayerId && m.sourceType == command.SourceType && m.sourceKey == command.SourceKey);
                    PurgedMailSource purged = previous != null || command.SourceKey == null ? null : ReadPurgedSource(db, command);
                    if (previous != null)
                    {
                        result.MailId = previous.id;
                        if (!SameSend(db, previous, command)) result.Status = MailStatus.SourceConflict;
                    }
                    else if (purged != null)
                    {
                        result.MailId = purged.mailId;
                        if (purged.payloadHash != ComputeSourceHash(command.SenderId, command.MailType, command.Title,
                            command.Body, command.LifetimeSeconds, command.Rewards))
                            result.Status = MailStatus.SourceConflict;
                    }
                    else
                    {
                        long now = Now();
                        var mail = new Mailmessage { toPlayerId = command.PlayerId, fromPlayerId = command.SenderId,
                            mailType = checked((byte)command.MailType), title = command.Title, msgBody = command.Body,
                            sourceType = command.SourceType, sourceKey = command.SourceKey,
                            sendTime = now, expireTime = checked(now + command.LifetimeSeconds) };
                        InsertMailLocked(db, mail, command.Rewards);
                        result.MailId = mail.id;
                        result.AddedIds.Add(result.MailId);
                        EnforceCapacity(db, command.PlayerId, now, result);
                    }
                    FillSnapshot(db, command.PlayerId, result);
                    db.Ado.CommitTran();
                    Synchronize(command.PlayerId, result);
                    if (result.AddedIds.Count > 0) NotifyOne(command.PlayerId);
                    return result;
                }
                catch (Exception ex) { db.Ado.RollbackTran(); logger.Error(ex, "Mail send failed."); return new MailResult { Status = MailStatus.Failed }; }
            }
        }

        // The reward transaction already owns the player row lock.
        internal static List<long> InsertOverflowLocked(SqlSugarClient db, long playerId, IReadOnlyDictionary<int, long> rewards)
        {
            var ids = new List<long>();
            long now = Now();
            foreach (var batch in rewards.OrderBy(pair => pair.Key).Chunk(256))
            {
                var mail = new Mailmessage
                {
                    toPlayerId = playerId, fromPlayerId = -1, mailType = 1, sourceType = RewardOverflowSourceType,
                    title = "背包道具补发", msgBody = "部分奖励超过背包持有上限，请腾出空间后领取附件。",
                    sendTime = now, expireTime = 0
                };
                InsertMailLocked(db, mail, batch.Select(pair => new MailReward { ItemId = pair.Key, Quantity = pair.Value }).ToArray());
                ids.Add(mail.id);
            }
            return ids;
        }

        private static void InsertMailLocked(SqlSugarClient db, Mailmessage mail, IReadOnlyList<MailReward> rewards)
        {
            mail.targetType = (byte)MailTargetType.Personal;
            mail.operatorName = mail.revokedBy = string.Empty;
            mail.id = db.Insertable(mail).ExecuteReturnBigIdentity();
            if (mail.id <= 0) throw new InvalidOperationException("Mail insertion failed.");
            InsertAttachmentsLocked(db, mail.id, rewards);
        }

        internal static void InsertAttachmentsLocked(SqlSugarClient db, long mailId, IReadOnlyList<MailReward> rewards)
        {
            if (rewards.Count == 0) return;
            var attachments = rewards.Select((reward, index) => new Mailattachment
            {
                mailId = mailId, sortOrder = index + 1, itemId = reward.ItemId, quantity = reward.Quantity
            }).ToArray();
            if (db.Insertable(attachments).ExecuteCommand() != attachments.Length)
                throw new InvalidOperationException("Mail attachments insertion failed.");
        }

        private MailResult ReadSummary(long playerId)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            long now = Now();
            var result = new MailResult { Status = MailStatus.Success, Generation = Volatile.Read(ref generation) };
            var mails = ReadValid(db, playerId, now, summary: true);
            result.Items = mails.Select(x => new MailData { Mail = x }).ToArray();
            SetCounts(result, mails, now);
            return result;
        }

        private MailResult RunTransaction(long playerId, MailAction action, long mailId)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            try
            {
                db.Ado.BeginTran(System.Data.IsolationLevel.ReadCommitted); LockPlayer(db, playerId);
                var result = new MailResult { Status = MailStatus.Success, MailId = mailId };
                long now = Now();
                if (action is MailAction.List or MailAction.Headers) EnforceCapacity(db, playerId, now, result);
                var mails = ReadValid(db, playerId, now, true);
                var target = mails.FirstOrDefault(m => m.id == mailId);
                if (action is MailAction.Read or MailAction.Claim or MailAction.Delete && target == null)
                {
                    var removed = db.Ado.SqlQuery<Mailmessage>("SELECT deleteTime FROM mailrecord WHERE playerId=@playerId AND mailId=@mailId", new { playerId, mailId }).FirstOrDefault();
                    result.Status = action == MailAction.Delete && removed?.deleteTime > 0 ? MailStatus.Success : MailStatus.NotFound;
                }
                else if (action == MailAction.Read) MarkRead(db, target, now, result);
                else if (action == MailAction.Delete)
                {
                    if (!MailRules.CanDelete(target)) result.Status = MailStatus.NotAllowed;
                    else DeleteMail(db, target, now, 1, result);
                }
                else if (action == MailAction.DeleteRead)
                    foreach (var mail in mails.Where(MailRules.CanDelete)) DeleteMail(db, mail, now, 1, result);
                else if (action is MailAction.Claim or MailAction.ClaimAll)
                {
                    if (action == MailAction.ClaimAll)
                        // Mark every valid mail read, including ordinary mail and previously claimed rewards.
                        // This is independent of pagination and of whether there are rewards to grant.
                        foreach (var mail in mails) MarkRead(db, mail, now, result);
                    var selected = action == MailAction.ClaimAll ? mails.Where(m => m.mailType == 1 && m.claimTime == 0).ToArray()
                        : target.mailType == 1 && target.claimTime == 0 ? new[] { target } : Array.Empty<Mailmessage>();
                    if (selected.Length == 0)
                        result.Status = action == MailAction.Claim && target.mailType == 1 && target.claimTime > 0
                            ? MailStatus.Success : MailStatus.NoRewards;
                    else ClaimRewards(db, playerId, selected, now, result);
                }
                FillSnapshot(db, playerId, result);
                db.Ado.CommitTran();
                return result;
            }
            catch { db.Ado.RollbackTran(); throw; }
        }


        private void ClaimRewards(SqlSugarClient db, long playerId, Mailmessage[] mails, long now, MailResult result)
        {
            var ids = mails.Select(mail => mail.id).ToArray();
            var attachments = db.Queryable<Mailattachment>().Where(a => ids.Contains(a.mailId))
                .OrderBy(a => a.sortOrder).ToList().ToLookup(a => a.mailId);
            var overflowMails = new List<(Mailmessage Mail, Dictionary<int, long> Rewards)>();
            var ordinaryMails = new List<(Mailmessage Mail, Dictionary<int, long> Rewards, ItemGrantResult Receipt)>();
            foreach (var mail in mails)
            {
                bool isOverflow = mail.sourceType == RewardOverflowSourceType;
                var rewards = new Dictionary<int, long>();
                if (!attachments.Contains(mail.id)) { result.Status = MailStatus.InvalidReward; return; }
                foreach (var attachment in attachments[mail.id])
                {
                    if (attachment.quantity <= 0 || GM_ConfigMgr.Instance.Get<Item>(attachment.itemId.ToString()) == null)
                    { result.Status = MailStatus.InvalidReward; return; }
                    rewards[attachment.itemId] = checked(rewards.GetValueOrDefault(attachment.itemId) + attachment.quantity);
                }
                if (isOverflow) overflowMails.Add((mail, rewards));
                else ordinaryMails.Add((mail, rewards, new ItemGrantResult()));
            }

            bool claimed = false;
            foreach (var (mail, rewards) in overflowMails)
            {
                var grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rewards, deliverOverflowByMail: false);
                TrackBalances(grant);
                if (grant.Overflow.Count == 0)
                {
                    RecordClaim(mail, grant, true);
                    claimed = true;
                }
                else if (grant.Rewards.Count > 0 || grant.Overflow.Count != rewards.Count ||
                    grant.Overflow.Any(pair => rewards.GetValueOrDefault(pair.Key) != pair.Value))
                {
                    foreach (var attachment in attachments[mail.id])
                        RequireOne(db.Ado.ExecuteCommand("DELETE FROM mailattachment WHERE mailId=@id AND sortOrder=@sortOrder",
                            new { id = mail.id, attachment.sortOrder }));
                    InsertAttachmentsLocked(db, mail.id, grant.Overflow.OrderBy(pair => pair.Key)
                        .Select(pair => new MailReward { ItemId = pair.Key, Quantity = pair.Value }).ToArray());
                    RecordClaim(mail, grant, false);
                    claimed = true;
                }
            }

            if (ordinaryMails.Count > 0)
            {
                var grant = GM_ItemMgr.Instance.GrantBatchLocked(db, playerId,
                    ordinaryMails.SelectMany(m => m.Rewards.Select(pair => (pair.Key, pair.Value, m.Receipt))));
                TrackBalances(grant);
                if (grant.Overflow.Count > 0)
                    result.AddedIds.AddRange(InsertOverflowLocked(db, playerId, grant.Overflow));
                foreach (var entry in ordinaryMails) RecordClaim(entry.Mail, entry.Receipt, true);
                claimed = true;
            }
            if (!claimed)
            {
                result.Status = MailStatus.NotAllowed;
                result.Error = "道具已达到持有上限，请腾出背包空间后再领取。";
            }

            void TrackBalances(ItemGrantResult grant)
            {
                foreach (var pair in grant.Quantities) result.ItemQuantities[pair.Key] = pair.Value;
                result.BaseProgress = grant.BaseProgress ?? result.BaseProgress;
                if (grant.ActivityCycles != null)
                    foreach (var pair in grant.ActivityCycles) result.ActivityCycles[pair.Key] = pair.Value;
                result.GrantedGems |= grant.Gems.Count > 0;
                result.TasksChanged |= grant.TasksChanged;
            }

            void RecordClaim(Mailmessage mail, ItemGrantResult receipt, bool complete)
            {
                string entry = System.Text.Json.JsonSerializer.Serialize(new
                {
                    ClaimedAt = now, Complete = complete, receipt.Rewards, receipt.GemInstances,
                    Remaining = complete ? null : receipt.Overflow,
                    Forwarded = complete && receipt.Overflow.Count > 0 ? receipt.Overflow : null
                }, ItemGrantResult.SnapshotOptions);
                EnsureRecord(db, mail);
                RequireOne(db.Ado.ExecuteCommand("UPDATE mailrecord SET claimTime=@claimedAt,readTime=IF(readTime=0,@now,readTime)," +
                    "claim_snapshot_json=JSON_ARRAY_APPEND(COALESCE(claim_snapshot_json,'[]'),'$',JSON_EXTRACT(@entry,'$')) " +
                    "WHERE mailId=@id AND playerId=@pid AND claimTime=0 AND deleteTime=0",
                    new { now, claimedAt = complete ? now : 0, entry, id = mail.id, pid = playerId }));
                MirrorPersonal(db, mail);
                result.ChangedIds.Add(mail.id);
            }
        }

        private static void LockPlayer(SqlSugarClient db, long playerId)
        {
            if (db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@pid FOR UPDATE", new { pid = playerId }).Count != 1)
                throw new InvalidOperationException("Player does not exist.");
        }
        // Mailbox writes already hold the owning player row lock for the whole transaction.
        private static Mailmessage[] ReadValid(SqlSugarClient db, long playerId, long now, bool protect = false, bool summary = false)
        {
            var args = new { pid = playerId, now, zone = ZoneId };
            // Lock visible headers and this recipient's state. Revocation takes an exclusive lock.
            const string visible = @"m.sendTime<=@now AND (m.expireTime=0 OR m.expireTime>@now)
                AND m.revokedAt=0 AND m.deleteTime=0 AND (m.serverId=0 OR m.serverId=@zone)
                AND ((m.targetType=1 AND m.toPlayerId=@pid) OR
                (m.targetType IN (2,3) AND m.toPlayerId=0 AND m.serverId=@zone AND
                 (m.registerBefore=0 OR m.registerBefore >= (SELECT createTime FROM player WHERE id=@pid))))";
            string select = @"SELECT m.id,m.fromPlayerId,@pid AS toPlayerId," + (summary ? "" : "m.msgBody,") + @"m.targetType,m.sendTime,
                m.userData,COALESCE(r.readTime,m.readTime) readTime,m.mailType,m.title,m.sourceType,m.sourceKey,
                m.expireTime,COALESCE(r.claimTime,m.claimTime) claimTime
                FROM mailmessage m LEFT JOIN mailrecord r ON r.mailId=m.id AND r.playerId=@pid
                WHERE COALESCE(r.deleteTime,0)=0 AND ";
            return MailRules.Sort(db.Ado.SqlQuery<Mailmessage>(select + visible +
                (protect ? " LOCK IN SHARE MODE" : ""), args));
        }

        private static void EnsureRecord(SqlSugarClient db, Mailmessage mail) =>
            db.Ado.ExecuteCommand(@"INSERT INTO mailrecord(playerId,mailId) VALUES(@pid,@id)
                ON DUPLICATE KEY UPDATE mailId=mailrecord.mailId", new { pid = mail.toPlayerId, id = mail.id });

        // Retention and legacy resource reports still consume personal header fields.
        private static void MirrorPersonal(SqlSugarClient db, Mailmessage mail)
        {
            if (mail.targetType != (byte)MailTargetType.Personal) return;
            db.Ado.ExecuteCommand(@"UPDATE mailmessage m JOIN mailrecord r ON r.mailId=m.id AND r.playerId=m.toPlayerId
                SET m.readTime=r.readTime,m.claimTime=r.claimTime,m.deleteTime=r.deleteTime,
                    m.deleteReason=r.deleteReason,m.claim_snapshot_json=r.claim_snapshot_json
                WHERE m.toPlayerId=@pid AND m.id=@id AND m.targetType=1", new { pid = mail.toPlayerId, id = mail.id });

        }

        private void FillSnapshot(SqlSugarClient db, long playerId, MailResult result)
        {
            result.Generation = Volatile.Read(ref generation);
            long now = Now();
            var mails = ReadValid(db, playerId, now);
            var headers = shared;
            long[] ids = mails.Where(m => !headers.ContainsKey(m.id)).Select(m => m.id).ToArray();
            var rewards = (ids.Length == 0 ? new List<Mailattachment>() : db.Queryable<Mailattachment>()
                .Where(a => ids.Contains(a.mailId)).OrderBy(a => a.sortOrder).ToList()).ToLookup(a => a.mailId);
            result.Items = mails.Select(m => new MailData { Mail = m,
                Attachments = headers.TryGetValue(m.id, out var common) ? common.Attachments : rewards[m.id].ToArray() }).ToArray();
            SetCounts(result, mails, now);
        }

        private void SetCounts(MailResult result, Mailmessage[] mails, long now)
        {
            result.Count = mails.Length; result.UnreadCount = mails.Count(m => m.readTime == 0);
            result.HasUnreadRedDot = mails.Any(m => m.mailType == 1 ? m.claimTime == 0 : m.readTime == 0);
            result.ServerTime = now; result.Capacity = Capacity;
        }
        private static void MarkRead(SqlSugarClient db, Mailmessage mail, long now, MailResult result)
        {
            if (mail.readTime > 0) return;
            EnsureRecord(db, mail);
            RequireOne(db.Ado.ExecuteCommand("UPDATE mailrecord SET readTime=@now WHERE mailId=@id AND playerId=@pid AND readTime=0",
                new { now, id = mail.id, pid = mail.toPlayerId }));
            MirrorPersonal(db, mail);
            mail.readTime = now; result.ChangedIds.Add(mail.id);
        }
        private static void DeleteMail(SqlSugarClient db, Mailmessage mail, long now, int reason, MailResult result)
        {
            EnsureRecord(db, mail);
            RequireOne(db.Ado.ExecuteCommand("UPDATE mailrecord SET deleteTime=@now,deleteReason=@reason " +
                "WHERE mailId=@id AND playerId=@pid AND deleteTime=0", new { now, reason, id = mail.id, pid = mail.toPlayerId }));
            MirrorPersonal(db, mail);
            result.DeletedIds.Add(mail.id);
        }
        private void EnforceCapacity(SqlSugarClient db, long playerId, long now, MailResult result)
        {
            foreach (var mail in ReadValid(db, playerId, now, summary: true)
                .Where(mail => mail.targetType == (byte)MailTargetType.Personal)
                .Skip(Capacity).Where(mail => mail.mailType == 0 || mail.claimTime > 0))
                DeleteMail(db, mail, now, 3, result);
        }
        private static bool SameSend(SqlSugarClient db, Mailmessage m, MailSendCommand c)
        {
            var rewards = db.Queryable<Mailattachment>().Where(a => a.mailId == m.id).OrderBy(a => a.sortOrder).ToList();
            return m.fromPlayerId == c.SenderId && m.mailType == c.MailType && m.title == c.Title && m.msgBody == c.Body &&
                m.expireTime - m.sendTime == c.LifetimeSeconds && rewards.Count == c.Rewards.Count &&
                rewards.Select((a, i) => a.itemId == c.Rewards[i].ItemId && a.quantity == c.Rewards[i].Quantity).All(v => v);
        }
        internal void Synchronize(long playerId, MailResult result)
        {
            // Cache synchronization cannot undo a committed transaction.
            try
            {
                if (!GM_ItemMgr.Instance.SyncCommittedQuantities(playerId, result.ItemQuantities,
                    result.BaseProgress, activityCycles: result.ActivityCycles, gemsChanged: result.GrantedGems,
                    tasksChanged: result.TasksChanged))
                    return;
                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity == null) return;
                var c = entity.uMail;
                if (c == null || !ReferenceEquals(c.Session, entity.uPlayer.s))
                    entity.uMail = c = new MailComponent { Session = entity.uPlayer.s };
                bool changed = result.AddedIds.Count + result.ChangedIds.Count + result.DeletedIds.Count > 0 ||
                    c.Count != result.Count || c.UnreadCount != result.UnreadCount;
                if (changed || c.Generation != generation || c.Snapshot == null ||
                    !c.Snapshot.Select(x => x.Mail.id).SequenceEqual(result.Items.Select(x => x.Mail.id))) c.Version++;
                c.Generation = result.Generation;
                c.Snapshot = result.Items.Select(x =>
                {
                    var mail = x.Mail;
                    return new MailData { Mail = new Mailmessage {
                        id = mail.id, title = shared.TryGetValue(mail.id, out var common) ? common.Mail.title : mail.title,
                        mailType = mail.mailType, sendTime = mail.sendTime, expireTime = mail.expireTime,
                        readTime = mail.readTime, claimTime = mail.claimTime, targetType = mail.targetType,
                        toPlayerId = playerId, sourceType = mail.sourceType
                    }};
                }).ToArray();
                TrackPersonalExpiry(playerId, c);
                c.LoadedAt = result.ServerTime;
                c.Count = result.Count; c.UnreadCount = result.UnreadCount; result.MailboxVersion = c.Version;
            }
            catch (Exception ex)
            {
                GM_ItemMgr.InvalidateCommittedRewards(playerId);
                logger.Error(ex, $"Mail committed but cache synchronization failed for player {playerId}.");
            }
        }

        internal void Start()
        {
            if (Capacity <= 0) throw new InvalidOperationException("MailboxCapacity is required.");
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            ReloadSchedule(db, 0);
            deliveryWorker.Start();
        }

        internal void Stop() => deliveryWorker.Stop();

        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private static void RequireOne(int affected)
        { if (affected != 1) throw new InvalidOperationException("Concurrent mail update."); }

        private const int DeletedMailBatchSize = 100;

        // A partial claim keeps claimTime=0. A completed mail may contain claims from different days.
        // Walk a bounded primary-key range, and never overwrite a concurrently appended receipt.
        internal int TrimClaimReceipts(SqlSugarClient db, long cutoff, ref long cursor)
        {
            const int pageSize = 5000;
            long last = db.Ado.SqlQuery<long>(
                $"SELECT COALESCE(MAX(id),0) FROM (SELECT id FROM mailmessage WHERE id>@cursor ORDER BY id LIMIT {pageSize}) page_ids",
                new { cursor }).Single();
            if (last == 0) { cursor = 0; return 0; }
            var rows = db.Ado.SqlQuery<Mailmessage>(
                "SELECT id,claim_snapshot_json FROM mailmessage WHERE id>@cursor AND id<=@last " +
                "AND sendTime<=@cutoff AND (claimTime=0 OR claimTime>@cutoff) AND claim_snapshot_json IS NOT NULL",
                new { cursor, last, cutoff });
            int changes = 0;
            foreach (var row in rows)
            {
                try
                {
                    using var doc = JsonDocument.Parse(row.claim_snapshot_json);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                    var recent = doc.RootElement.EnumerateArray().Where(entry =>
                        entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("ClaimedAt", out var value) ||
                        value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long time) || time > cutoff).ToArray();
                    if (recent.Length == doc.RootElement.GetArrayLength()) continue;
                    changes += db.Ado.ExecuteCommand(
                        @"UPDATE mailmessage m LEFT JOIN mailrecord r ON r.mailId=m.id AND r.playerId=m.toPlayerId
                          SET m.claim_snapshot_json=@snapshot, r.claim_snapshot_json=@snapshot
                          WHERE m.id=@id AND BINARY m.claim_snapshot_json=BINARY @previous",
                        new { row.id, snapshot = recent.Length == 0 ? null : JsonSerializer.Serialize(recent), previous = row.claim_snapshot_json });
                }
                catch (JsonException error) { logger.Error(error, $"Invalid claim history for mail {row.id}."); }
            }
            cursor = last;
            return changes;
        }

        internal int PurgeDeletedMail(DateTime now)
        {
            long cutoff = new DateTimeOffset(now.AddDays(-EconomicOperationPersistence.StandardRetentionDays)).ToUnixTimeSeconds();
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            // Keep both ranges bounded and use ix_mail_expiry(deleteTime, expireTime).
            var candidates = db.Ado.SqlQuery<Mailmessage>($@"
                (SELECT id,toPlayerId,deleteTime AS retiredAt FROM mailmessage
                 WHERE targetType=1 AND sourceType<>@admin AND deleteTime>0 AND deleteTime<=@cutoff
                 ORDER BY deleteTime LIMIT {DeletedMailBatchSize})
                UNION ALL
                (SELECT id,toPlayerId,expireTime AS retiredAt FROM mailmessage
                 WHERE targetType=1 AND sourceType<>@admin AND deleteTime=0 AND expireTime>0 AND expireTime<=@cutoff
                 ORDER BY expireTime LIMIT {DeletedMailBatchSize})
                ORDER BY retiredAt LIMIT {DeletedMailBatchSize}", new { cutoff, admin = AdminSource });
            int deleted = 0;
            foreach (var recipient in candidates.GroupBy(mail => mail.toPlayerId))
            {
                using var lease = PlayerOperationLock.Acquire(recipient.Key);
                using (lease.Enter())
                {
                    try
                    {
                        db.Ado.BeginTran(IsolationLevel.ReadCommitted);
                        db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@pid FOR UPDATE", new { pid = recipient.Key });
                        long[] ids = recipient.Select(mail => mail.id).ToArray();
                        var mails = db.Queryable<Mailmessage>()
                            .Where(mail => ids.Contains(mail.id) && mail.toPlayerId == recipient.Key &&
                                mail.targetType == (byte)MailTargetType.Personal && mail.sourceType != AdminSource &&
                                ((mail.deleteTime > 0 && mail.deleteTime <= cutoff) ||
                                 (mail.deleteTime == 0 && mail.expireTime > 0 && mail.expireTime <= cutoff)))
                            .ToList();
                        foreach (var mail in mails)
                        {
                            if (mail.sourceKey != null) PreserveSource(db, mail);
                            db.Ado.ExecuteCommand("DELETE FROM mailattachment WHERE mailId=@id", new { id = mail.id });
                            RequireOne(db.Ado.ExecuteCommand("DELETE FROM mailmessage WHERE id=@id", new { id = mail.id }));
                        }
                        db.Ado.CommitTran();
                        deleted += mails.Count;
                    }
                    catch (Exception error)
                    {
                        db.Ado.RollbackTran();
                        logger.Error(error, $"Failed to purge deleted mail for player {recipient.Key}.");
                    }
                }
            }
            if (deleted > 0) logger.Info($"mail_retention_cleanup deleted={deleted}");
            return deleted;
        }

        private static void PreserveSource(SqlSugarClient db, Mailmessage mail)
        {
            var rewards = db.Queryable<Mailattachment>().Where(a => a.mailId == mail.id)
                .OrderBy(a => a.sortOrder).ToList()
                .Select(a => new MailReward { ItemId = a.itemId, Quantity = a.quantity });
            string hash = ComputeSourceHash(mail.fromPlayerId, mail.mailType, mail.title, mail.msgBody,
                mail.expireTime - mail.sendTime, rewards);
            RequireOne(db.Ado.ExecuteCommand(
                "INSERT INTO mail_purged_source (toPlayerId,sourceType,sourceKey,mailId,payloadHash) " +
                "VALUES (@toPlayerId,@sourceType,@sourceKey,@id,@hash)",
                new { mail.toPlayerId, mail.sourceType, mail.sourceKey, mail.id, hash }));
        }

        private static PurgedMailSource ReadPurgedSource(SqlSugarClient db, MailSendCommand command) =>
            db.Ado.SqlQuery<PurgedMailSource>(
                "SELECT mailId,payloadHash FROM mail_purged_source " +
                "WHERE toPlayerId=@playerId AND sourceType=@sourceType AND sourceKey=@sourceKey",
                new { playerId = command.PlayerId, sourceType = command.SourceType, sourceKey = command.SourceKey })
                .SingleOrDefault();

        private static string ComputeSourceHash(long senderId, int mailType, string title, string body, long lifetimeSeconds,
            IEnumerable<MailReward> rewards)
        {
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new { senderId, mailType, title, body, lifetimeSeconds, rewards });
            return Convert.ToHexString(SHA256.HashData(payload));
        }

        private const int AdminSource = 100005;
        private static int ZoneId => GM_ServerAdminMgr.Instance.Current?.ServerId ?? 0;
        private long generation;
        // Load the schedule at startup, then refresh only the affected ID after a committed admin write.
        private readonly object reloadGate = new();
        private readonly object scheduleGate = new();
        private readonly MailSchedule schedule = new();
        private readonly Queue<long> pending = new();
        private readonly HashSet<long> queued = new();
        private readonly PriorityQueue<long, long> personalExpiry = new();
        private readonly Dictionary<long, long> nextExpiry = new();
        private volatile Dictionary<long, MailData> shared = new();

        internal sealed class Delivery
        {
            public long id { get; set; }
            public long toPlayerId { get; set; }
            public long registerBefore { get; set; }
            public long sendTime { get; set; }
            public long expireTime { get; set; }
            internal MailData Content;
        }

        internal sealed class MailSchedule
        {
            private readonly Dictionary<long, Delivery> known = new();
            private readonly PriorityQueue<Delivery, long> deadlines = new();
            internal readonly Dictionary<long, Delivery> Active = new();

            internal bool Contains(long id) => known.ContainsKey(id);

            internal void Remove(long id, List<Delivery> changes)
            {
                known.Remove(id);
                if (Active.Remove(id, out var old)) changes.Add(old);
            }

            internal void Put(Delivery row, long now, List<Delivery> changes)
            {
                if (known.ContainsKey(row.id) || row.expireTime <= now) return;
                known.Add(row.id, row);
                if (row.sendTime > now) deadlines.Enqueue(row, row.sendTime);
                else Activate(row, changes);
            }

            private void Activate(Delivery row, List<Delivery> changes)
            {
                Active.Add(row.id, row);
                deadlines.Enqueue(row, row.expireTime);
                changes.Add(row);
            }

            internal bool HasDue(long now) => deadlines.TryPeek(out _, out long at) && at <= now;

            internal void Advance(long now, List<Delivery> changes)
            {
                while (deadlines.TryPeek(out var row, out long time) && time <= now)
                {
                    deadlines.Dequeue();
                    if (!known.TryGetValue(row.id, out var current) || !ReferenceEquals(row, current)) continue;
                    if (row.expireTime <= now) Remove(row.id, changes);
                    else Activate(row, changes);
                }
            }

            internal void Reconcile(Dictionary<long, Delivery> rows, long now, List<Delivery> changes)
            {
                foreach (var id in known.Keys.Where(id => !rows.ContainsKey(id)).ToArray()) Remove(id, changes);
                foreach (var row in rows.Values) Put(row, now, changes);
                Advance(now, changes);
                // Discard stale queue entries left by cancelled future messages.
                if (deadlines.Count > known.Count * 2 + 64)
                {
                    deadlines.Clear();
                    foreach (var row in known.Values)
                        deadlines.Enqueue(row, Active.ContainsKey(row.id) ? row.expireTime : row.sendTime);
                }
            }
        }

        private void TrackPersonalExpiry(long playerId, MailComponent c)
        {
            long next = c.Snapshot.Where(x => x.Mail.targetType == 1 && x.Mail.sourceType != AdminSource &&
                x.Mail.expireTime > 0).Select(x => x.Mail.expireTime).DefaultIfEmpty(0).Min();
            lock (scheduleGate)
            {
                if (next == 0) nextExpiry.Remove(playerId);
                else if (nextExpiry.GetValueOrDefault(playerId) != next)
                {
                    nextExpiry[playerId] = next;
                    personalExpiry.Enqueue(playerId, next);
                }
            }
        }

        internal void InvalidateSnapshots() => Interlocked.Increment(ref generation);

        internal void ReloadSchedule(SqlSugarClient db, long id)
        {
            // Serialize refreshes so a slow full scan cannot overwrite a later send or revoke.
            // No SQL or network calls under scheduleGate.
            lock (reloadGate)
            {
                var rows = db.Ado.SqlQuery<Delivery>(@"SELECT id,toPlayerId,registerBefore,sendTime,expireTime
                    FROM mailmessage WHERE sourceType=100005 AND serverId=@zone AND revokedAt=0 AND expireTime>@now"
                    + (id == 0 ? "" : " AND id=@id"), new { zone = ZoneId, now = Now(), id }).ToDictionary(x => x.id);
                long[] ids;
                lock (scheduleGate)
                    ids = rows.Values.Where(x => x.toPlayerId == 0 && !schedule.Contains(x.id)).Select(x => x.id).ToArray();
                if (ids.Length > 0)
                {
                    var attachments = db.Queryable<Mailattachment>().Where(x => ids.Contains(x.mailId))
                        .OrderBy(x => x.sortOrder).ToList().ToLookup(x => x.mailId);
                    foreach (var mail in db.Queryable<Mailmessage>().Where(x => ids.Contains(x.id)).ToList())
                        rows[mail.id].Content = new MailData { Mail = mail, Attachments = attachments[mail.id].ToArray() };
                }
                var changes = new List<Delivery>();
                lock (scheduleGate)
                {
                    long now = Now();
                    if (id == 0) schedule.Reconcile(rows, now, changes);
                    else if (rows.TryGetValue(id, out var row)) schedule.Put(row, now, changes);
                    else schedule.Remove(id, changes);
                    PublishChanges(changes);
                }
            }
        }

        private void Enqueue(long id)
        {
            if (queued.Add(id)) pending.Enqueue(id);
        }

        private void PublishChanges(List<Delivery> changes)
        {
            if (changes.Count == 0) return;
            InvalidateSnapshots();
            long cutoff = -1;
            foreach (var row in changes)
            {
                if (row.toPlayerId > 0) Enqueue(row.toPlayerId);
                else cutoff = Math.Max(cutoff, row.registerBefore == 0 ? long.MaxValue : row.registerBefore);
            }
            if (cutoff < 0) return;
            shared = schedule.Active.Values.Where(x => x.Content != null).ToDictionary(x => x.id, x => x.Content);
            foreach (var session in SessionMgr.Instance.OnlineSessions())
            {
                long id = session.playerId;
                if (GM_EntityMgr.Instance.Get(id)?.uPlayer.playerInfo?.createTime <= cutoff) Enqueue(id);
            }
        }

        internal void TickMail()
        {
            List<long> batch;
            lock (scheduleGate)
            {
                long now = Now();
                if (schedule.HasDue(now))
                {
                    var changes = new List<Delivery>();
                    schedule.Advance(now, changes);
                    PublishChanges(changes);
                }
                while (personalExpiry.TryPeek(out long playerId, out long time) && time <= now)
                {
                    personalExpiry.Dequeue();
                    if (nextExpiry.GetValueOrDefault(playerId) != time) continue;
                    nextExpiry.Remove(playerId);
                    Enqueue(playerId);
                }
                if (pending.Count == 0) return;
                batch = new List<long>(Math.Min(100, pending.Count));
                while (batch.Count < 100 && pending.TryDequeue(out var id))
                {
                    queued.Remove(id);
                    batch.Add(id);
                }
            }
            foreach (long id in batch) NotifyOne(id);
        }

        private MailResult Cached(long playerId, MailAction action)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            var c = entity?.uMail;
            long now = Now();
            if (c?.Snapshot == null || !ReferenceEquals(c.Session, entity.uPlayer.s) ||
                action == MailAction.Headers && c.Snapshot.Count(x => x.Mail.targetType == 1) > Capacity ||
                c.Generation != Volatile.Read(ref generation) || now - c.LoadedAt >= 30 ||
                c.Snapshot.Any(x => !MailRules.IsValid(x.Mail, now))) return null;
            return new MailResult { Status = MailStatus.Success, Items = action == MailAction.Summary ? Array.Empty<MailData>() : c.Snapshot,
                Count = c.Count, UnreadCount = c.UnreadCount, MailboxVersion = c.Version, Capacity = Capacity,
                ServerTime = now, HasUnreadRedDot = c.Snapshot.Any(x => x.Mail.mailType == 1 ?
                    x.Mail.claimTime == 0 : x.Mail.readTime == 0) };
        }

        internal void OverflowCommitted(long playerId)
        {
            var component = GM_EntityMgr.Instance.Get(playerId)?.uMail;
            if (component != null) component.Snapshot = null;
            NotifyOne(playerId);
        }

        private void NotifyOne(long id)
        {
            try
            {
                var session = GM_EntityMgr.Instance.Get(id)?.uPlayer.s;
                if (session != null && session.playerId == id)
                    MessagePusher.PushMessage(session, new ResMailChanged(), id);
            }
            catch (Exception ex) { logger.Warn(ex, "Mailbox invalidation failed."); }
        }

    }
}
