using Framework.Core.Concurrency;
using Game.Core.Db;
using Game.Datas.DBEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Game.Core.GM_MailMessage
{
    public sealed partial class GM_MailMsgMgr
    {
        private const int DeletedMailRetentionDays = 30;
        private const int DeletedMailBatchSize = 100;

        private sealed class PurgedMailSource
        {
            public long mailId { get; set; }
            public string payloadHash { get; set; }
        }

        internal int PurgeDeletedMail(DateTime now)
        {
            long cutoff = new DateTimeOffset(now.AddDays(-DeletedMailRetentionDays)).ToUnixTimeSeconds();
            using var db = DBService.Instance.GetGameInstance();
            var candidates = db.Ado.SqlQuery<Mailmessage>(
                "SELECT id,toPlayerId FROM mailmessage WHERE deleteTime>0 AND deleteTime<=@cutoff " +
                "ORDER BY deleteTime LIMIT " + DeletedMailBatchSize, new { cutoff });
            int deleted = 0;
            foreach (var recipient in candidates.GroupBy(mail => mail.toPlayerId))
            {
                using var lease = PlayerOperationLock.Acquire(recipient.Key);
                lock (lease.SyncRoot)
                {
                    try
                    {
                        db.Ado.BeginTran(IsolationLevel.ReadCommitted);
                        db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@pid FOR UPDATE", new { pid = recipient.Key });
                        long[] ids = recipient.Select(mail => mail.id).ToArray();
                        var mails = db.Queryable<Mailmessage>()
                            .Where(mail => ids.Contains(mail.id) && mail.deleteTime > 0 && mail.deleteTime <= cutoff)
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
    }
}
