using Framework.Core.Concurrency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_RedDot;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Game.Core.GM_MailMessage
{
    public sealed partial class GM_MailMsgMgr
    {
        public static GM_MailMsgMgr Instance { get; } = new();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        internal const int UnreadRedDotNodeId = 1001;
        private const int RewardOverflowSourceType = 100004;
        private int scanning;
        public int Capacity { get; private set; }
        private const string ValidWhere = "toPlayerId=@pid AND deleteTime=0 AND (expireTime=0 OR expireTime>@now)";

        private GM_MailMsgMgr() { }

        public void Configure(int capacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity), "MailboxCapacity must be explicitly configured.");
            Capacity = capacity;
        }
        public MailResult Execute(long playerId, MailAction action, long mailId = 0)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            lock (lease.SyncRoot) return ExecuteLocked(playerId, action, mailId);
        }
        private MailResult ExecuteLocked(long playerId, MailAction action, long mailId)
        {
            try
            {
                if (playerId <= 0 || Capacity <= 0 || !Enum.IsDefined(typeof(MailAction), action))
                    return new MailResult { Status = MailStatus.Invalid };
                var result = action == MailAction.Summary ? ReadSummary(playerId) : RunTransaction(playerId, action, mailId);
                Synchronize(playerId, result);
                return result;
            }
            catch (Exception ex) { logger.Error(ex, "Mail operation failed."); return new MailResult { Status = ex is ItemRewardConfigurationException || ex is OverflowException ? MailStatus.InvalidReward : MailStatus.Failed }; }
        }

        public MailResult Send(MailSendCommand command)
        {
            if (Capacity <= 0) return new MailResult { Status = MailStatus.Failed };
            if (!MailRules.ValidSend(command) || command.SourceType == RewardOverflowSourceType)
                return new MailResult { Status = MailStatus.Invalid };
            if (command.Rewards.Any(r => ExcelUtils.GetConfigData<Item>(r.ItemId.ToString()) == null))
                return new MailResult { Status = MailStatus.InvalidReward };
            using var lease = PlayerOperationLock.Acquire(command.PlayerId);
            lock (lease.SyncRoot)
            {
                using var db = DBService.Instance.GetGameInstance();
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
                        Cleanup(db, command.PlayerId, now, result, true);
                    }
                    FillSnapshot(db, command.PlayerId, result);
                    bool redDotChanged = SyncChangedRedDots(db, command.PlayerId, result);
                    db.Ado.CommitTran();
                    if (redDotChanged) GM_RedDotMgr.Instance.PublishCommitted(command.PlayerId);
                    Synchronize(command.PlayerId, result);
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
                if (IsUnreadRedDotEnabled()) WriteUnreadRedDot(db, playerId, mail, now);
                ids.Add(mail.id);
            }
            return ids;
        }

        internal static void PublishOverflowMail(long playerId)
        {
            if (IsUnreadRedDotEnabled()) GM_RedDotMgr.Instance.PublishCommitted(playerId);
        }

        private static void InsertMailLocked(SqlSugarClient db, Mailmessage mail, IReadOnlyList<MailReward> rewards)
        {
            mail.id = db.Insertable(mail).ExecuteReturnBigIdentity();
            if (mail.id <= 0) throw new InvalidOperationException("Mail insertion failed.");
            InsertAttachmentsLocked(db, mail.id, rewards);
        }

        private static void InsertAttachmentsLocked(SqlSugarClient db, long mailId, IReadOnlyList<MailReward> rewards)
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
            using var db = DBService.Instance.GetGameInstance();
            if (!IsUnreadRedDotEnabled()) return ReadSummary(db, playerId);
            MailResult result;
            bool redDotChanged;
            db.Ado.BeginTran();
            try
            {
                LockPlayer(db, playerId);
                result = ReadSummary(db, playerId);
                redDotChanged = ReconcileUnreadRedDots(db, playerId, ReadValid(db, playerId, result.ServerTime), result.ServerTime);
                db.Ado.CommitTran();
            }
            catch { db.Ado.RollbackTran(); throw; }
            if (redDotChanged) GM_RedDotMgr.Instance.PublishCommitted(playerId);
            return result;
        }

        private MailResult ReadSummary(SqlSugarClient db, long playerId)
        {
            long now = Now();
            var result = db.Ado.SqlQuery<MailResult>(
                "SELECT COUNT(*) AS Count, " +
                "COALESCE(SUM(CASE WHEN readTime=0 THEN 1 ELSE 0 END),0) AS UnreadCount " +
                "FROM mailmessage WHERE " + ValidWhere,
                new { pid = playerId, now }).Single();
            result.Status = MailStatus.Success;
            result.ServerTime = now;
            result.Capacity = Capacity;
            return result;
        }
        private MailResult RunTransaction(long playerId, MailAction action, long mailId)
        {
            using var db = DBService.Instance.GetGameInstance();
            try
            {
                db.Ado.BeginTran(); LockPlayer(db, playerId);
                var result = new MailResult { Status = MailStatus.Success, MailId = mailId };
                long now = Now();
                Cleanup(db, playerId, now, result, action == MailAction.List);
                var mails = ReadValid(db, playerId, now);
                var target = mails.FirstOrDefault(m => m.id == mailId);
                if (action is MailAction.Read or MailAction.Claim or MailAction.Delete && target == null)
                {
                    var removed = db.Queryable<Mailmessage>().First(m => m.id == mailId && m.toPlayerId == playerId);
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
                bool redDotChanged = action == MailAction.List && IsUnreadRedDotEnabled()
                    ? ReconcileUnreadRedDots(db, playerId, result.Items.Select(item => item.Mail), result.ServerTime)
                    : SyncChangedRedDots(db, playerId, result);
                db.Ado.CommitTran();
                if (redDotChanged || result.AddedIds.Count > 0 && IsUnreadRedDotEnabled())
                    GM_RedDotMgr.Instance.PublishCommitted(playerId);
                return result;
            }
            catch { db.Ado.RollbackTran(); throw; }
        }

        private static bool IsUnreadRedDotEnabled() =>
            GM_RedDotMgr.Instance.Catalog?.IsEnabled(UnreadRedDotNodeId) == true;

        private static bool SyncChangedRedDots(SqlSugarClient db, long playerId, MailResult mailbox)
        {
            if (!IsUnreadRedDotEnabled()) return false;

            var changedIds = mailbox.AddedIds.Concat(mailbox.ChangedIds).ToHashSet();
            int affected = 0;
            foreach (var item in mailbox.Items)
                if (changedIds.Contains(item.Mail.id))
                    affected += WriteUnreadRedDot(db, playerId, item.Mail, mailbox.ServerTime);

            if (mailbox.DeletedIds.Count > 0)
            {
                var removedIds = mailbox.DeletedIds.ToArray();
                var existing = db.Queryable<Playerreddot>()
                    .Where(r => r.playerId == playerId && r.nodeId == UnreadRedDotNodeId && removedIds.Contains(r.instanceId))
                    .Select(r => r.instanceId).ToList();
                foreach (long id in existing)
                    affected += DeleteUnreadRedDot(db, playerId, id);
            }
            return affected > 0;
        }

        private static bool ReconcileUnreadRedDots(SqlSugarClient db, long playerId, IEnumerable<Mailmessage> mails, long now)
        {
            // Summary and list repair older mailboxes. Read without locking missing keys in the red-dot index.
            var existing = db.Queryable<Playerreddot>()
                .Where(r => r.playerId == playerId && r.nodeId == UnreadRedDotNodeId && r.instanceId > 0)
                .ToList().ToDictionary(r => r.instanceId, r => r.isActive != 0);
            int affected = 0;
            foreach (var mail in mails)
                if (!existing.Remove(mail.id, out bool active) || active != HasUnreadRedDot(mail))
                    affected += WriteUnreadRedDot(db, playerId, mail, now);
            foreach (long id in existing.Keys)
                affected += DeleteUnreadRedDot(db, playerId, id);
            return affected > 0;
        }

        private static bool HasUnreadRedDot(Mailmessage mail) =>
            mail.mailType == 1 ? mail.claimTime == 0 : mail.readTime == 0;

        private static int WriteUnreadRedDot(SqlSugarClient db, long playerId, Mailmessage mail, long now) =>
            db.Ado.ExecuteCommand(
                "INSERT INTO playerreddot(playerId,nodeId,instanceId,isActive,seenVersion,updateTime) " +
                "VALUES(@pid,@nid,@id,@active,0,@now) ON DUPLICATE KEY UPDATE " +
                "updateTime=IF(isActive<>@active,@now,updateTime),isActive=@active",
                new { pid = playerId, nid = UnreadRedDotNodeId, id = mail.id, active = HasUnreadRedDot(mail), now });

        private static int DeleteUnreadRedDot(SqlSugarClient db, long playerId, long mailId) =>
            db.Ado.ExecuteCommand("DELETE FROM playerreddot WHERE playerId=@pid AND nodeId=@nid AND instanceId=@id",
                new { pid = playerId, nid = UnreadRedDotNodeId, id = mailId });

        private void ClaimRewards(SqlSugarClient db, long playerId, Mailmessage[] mails, long now, MailResult result)
        {
            var ids = mails.Select(mail => mail.id).ToArray();
            var attachments = db.Queryable<Mailattachment>().Where(a => ids.Contains(a.mailId))
                .OrderBy(a => a.sortOrder).ToList().ToLookup(a => a.mailId);
            var additions = new Dictionary<int, long>();
            var overflowMails = new List<(Mailmessage Mail, Dictionary<int, long> Rewards)>();
            var ordinaryMails = new List<Mailmessage>();
            foreach (var mail in mails)
            {
                bool isOverflow = mail.sourceType == RewardOverflowSourceType;
                var rewards = isOverflow ? new Dictionary<int, long>() : additions;
                if (!attachments.Contains(mail.id)) { result.Status = MailStatus.InvalidReward; return; }
                foreach (var attachment in attachments[mail.id])
                {
                    if (attachment.quantity <= 0 || ExcelUtils.GetConfigData<Item>(attachment.itemId.ToString()) == null)
                    { result.Status = MailStatus.InvalidReward; return; }
                    rewards[attachment.itemId] = checked(rewards.GetValueOrDefault(attachment.itemId) + attachment.quantity);
                }
                if (isOverflow) overflowMails.Add((mail, rewards));
                else ordinaryMails.Add(mail);
            }

            bool claimed = false;
            foreach (var (mail, rewards) in overflowMails)
            {
                ItemGrantResult grant = Grant(rewards);
                if (grant.Overflow.Count == 0)
                {
                    MarkClaimed(mail);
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
                    if (mail.readTime == 0) MarkRead(db, mail, now, result);
                    else result.ChangedIds.Add(mail.id);
                    claimed = true;
                }
            }

            if (ordinaryMails.Count > 0)
            {
                ItemGrantResult grant = Grant(additions);
                if (grant.Overflow.Count > 0)
                    result.AddedIds.AddRange(InsertOverflowLocked(db, playerId, grant.Overflow));
                foreach (var mail in ordinaryMails) MarkClaimed(mail);
                claimed = true;
            }
            if (!claimed)
            {
                result.Status = MailStatus.NotAllowed;
                result.Error = "道具已达到持有上限，请腾出背包空间后再领取。";
            }

            ItemGrantResult Grant(IReadOnlyDictionary<int, long> rewards)
            {
                var grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rewards, deliverOverflowByMail: false);
                foreach (var pair in grant.Quantities) result.ItemQuantities[pair.Key] = pair.Value;
                result.GrantedBaseExperience |= grant.Rewards.ContainsKey(10004);
                return grant;
            }

            void MarkClaimed(Mailmessage mail)
            {
                RequireOne(db.Ado.ExecuteCommand("UPDATE mailmessage SET claimTime=@now,readTime=IF(readTime=0,@now,readTime) " +
                    "WHERE id=@id AND toPlayerId=@pid AND claimTime=0 AND deleteTime=0 AND (expireTime=0 OR expireTime>@now)",
                    new { now, id = mail.id, pid = playerId }));
                result.ChangedIds.Add(mail.id);
            }
        }

        private static void LockPlayer(SqlSugarClient db, long playerId)
        {
            if (db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@pid FOR UPDATE", new { pid = playerId }).Count != 1)
                throw new InvalidOperationException("Player does not exist.");
        }
        // Mailbox writes already hold the owning player row lock for the whole transaction.
        private static Mailmessage[] ReadValid(SqlSugarClient db, long playerId, long now) => MailRules.Sort(
            db.Ado.SqlQuery<Mailmessage>("SELECT * FROM mailmessage WHERE " + ValidWhere,
                new { pid = playerId, now }));
        private void FillSnapshot(SqlSugarClient db, long playerId, MailResult result)
        {
            long now = Now();
            var mails = ReadValid(db, playerId, now);
            long[] ids = mails.Select(m => m.id).ToArray();
            var rewards = (ids.Length == 0 ? new List<Mailattachment>() : db.Queryable<Mailattachment>()
                .Where(a => ids.Contains(a.mailId)).OrderBy(a => a.sortOrder).ToList()).ToLookup(a => a.mailId);
            result.Items = mails.Select(m => new MailData { Mail = m,
                Attachments = rewards[m.id].ToArray() }).ToArray();
            result.Count = mails.Length; result.UnreadCount = mails.Count(m => m.readTime == 0);
            result.ServerTime = now; result.Capacity = Capacity;
        }
        private static void MarkRead(SqlSugarClient db, Mailmessage mail, long now, MailResult result)
        {
            if (mail.readTime > 0) return;
            RequireOne(db.Ado.ExecuteCommand("UPDATE mailmessage SET readTime=@now WHERE id=@id AND toPlayerId=@pid AND readTime=0",
                new { now, id = mail.id, pid = mail.toPlayerId }));
            mail.readTime = now; result.ChangedIds.Add(mail.id);
        }
        private static void DeleteMail(SqlSugarClient db, Mailmessage mail, long now, int reason, MailResult result)
        {
            RequireOne(db.Ado.ExecuteCommand("UPDATE mailmessage SET deleteTime=@now,deleteReason=@reason " +
                "WHERE id=@id AND toPlayerId=@pid AND deleteTime=0", new { now, reason, id = mail.id, pid = mail.toPlayerId }));
            result.DeletedIds.Add(mail.id);
        }
        private void Cleanup(SqlSugarClient db, long playerId, long now, MailResult result, bool capacity)
        {
            foreach (var mail in db.Queryable<Mailmessage>().Where(m => m.toPlayerId == playerId && m.deleteTime == 0 &&
                m.expireTime > 0 && m.expireTime <= now).ToList()) DeleteMail(db, mail, now, 2, result);
            if (capacity)
                foreach (var mail in ReadValid(db, playerId, now)
                    .Where(mail => mail.sourceType != RewardOverflowSourceType || mail.claimTime > 0).Skip(Capacity))
                    DeleteMail(db, mail, now, 3, result);
        }
        private static bool SameSend(SqlSugarClient db, Mailmessage m, MailSendCommand c)
        {
            var rewards = db.Queryable<Mailattachment>().Where(a => a.mailId == m.id).OrderBy(a => a.sortOrder).ToList();
            return m.fromPlayerId == c.SenderId && m.mailType == c.MailType && m.title == c.Title && m.msgBody == c.Body &&
                m.expireTime - m.sendTime == c.LifetimeSeconds && rewards.Count == c.Rewards.Count &&
                rewards.Select((a, i) => a.itemId == c.Rewards[i].ItemId && a.quantity == c.Rewards[i].Quantity).All(v => v);
        }
        private void Synchronize(long playerId, MailResult result)
        {
            // Cache synchronization cannot undo a committed transaction.
            try
            {
                GM_ItemMgr.Instance.SyncCommittedQuantities(playerId, result.ItemQuantities, result.GrantedBaseExperience);
                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity == null) return;
                var c = entity.uMail;
                if (c == null || !ReferenceEquals(c.Session, entity.uPlayer.s))
                    entity.uMail = c = new MailComponent { Session = entity.uPlayer.s };
                bool changed = result.AddedIds.Count + result.ChangedIds.Count + result.DeletedIds.Count > 0 ||
                    c.Count != result.Count || c.UnreadCount != result.UnreadCount;
                if (changed) c.Version++;
                c.Count = result.Count; c.UnreadCount = result.UnreadCount; result.MailboxVersion = c.Version;
            }
            catch (Exception ex) { logger.Error(ex, "Mail committed; cache synchronization failed."); }
        }
        public void ExpireDue()
        {
            if (Interlocked.Exchange(ref scanning, 1) != 0) return;
            try
            {
                using var db = DBService.Instance.GetGameInstance();
                var players = db.Ado.SqlQuery<long>("SELECT DISTINCT m.toPlayerId FROM mailmessage m INNER JOIN player p ON p.id=m.toPlayerId " +
                    "WHERE m.deleteTime=0 AND m.expireTime>0 AND m.expireTime<=@now LIMIT 100", new { now = Now() });
                foreach (long id in players) Execute(id, MailAction.Cleanup);
            }
            catch (Exception ex) { logger.Error(ex, "Mail expiry scan failed."); }
            finally { Volatile.Write(ref scanning, 0); }
        }
        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private static void RequireOne(int affected)
        { if (affected != 1) throw new InvalidOperationException("Concurrent mail update."); }
    }
}
