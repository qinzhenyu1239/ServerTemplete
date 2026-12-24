using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Game.Core.Db;
using Game.Core.GM_MailMessage;
using Game.Core.GM_ServerAdmin;
using Game.Datas.DBEntities;
using SqlSugar;

namespace Game.Core.GM_MailAdmin;

internal sealed class GM_MailAdminMgr
{
    public static GM_MailAdminMgr Instance { get; } = new();
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private static int ZoneId => GM_ServerAdminMgr.Instance.Current?.ServerId ?? 0;

    public bool VerifyAdmin(int server, string payload, long timestamp, string nonce, string signature) =>
        server > 0 && server == ZoneId && HttpAdminAuth.Instance.Verify("MailAdmin",
            FormattableString.Invariant($"{server}\n{payload}"), timestamp, nonce, signature);

    internal IReadOnlyList<MailReport> List(MailDraft c)
    {
        using var dbLease = DBService.Instance.RentGame();
        var db = dbLease.Client;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string status = c.Filter switch
        {
            "scheduled" => " AND revokedAt=0 AND sendTime>@now",
            "active" => " AND revokedAt=0 AND sendTime<=@now AND expireTime>@now",
            "expired" => " AND revokedAt=0 AND expireTime<=@now",
            "revoked" => " AND revokedAt>0",
            _ => ""
        };
        var rows = db.Ado.SqlQuery<MailReport>(@"SELECT m.id Id,targetType Target,toPlayerId PlayerId,
            title Title,msgBody Body,sendTime SendTime,expireTime ExpireTime,revokedAt RevokedAt,
            operatorName Actor,revokedBy RevokedBy,
            (SELECT COUNT(*) FROM mailrecord WHERE mailId=m.id AND readTime>0) AS `Reads`,
            (SELECT COUNT(*) FROM mailrecord WHERE mailId=m.id AND claimTime>0) AS Claims
            FROM mailmessage m WHERE sourceType=100005 AND serverId=@zone AND (@target=0 OR targetType=@target)
            AND sendTime>=@start AND (@end=0 OR sendTime<@end)" + status + " ORDER BY id DESC LIMIT @offset,20",
            new { zone = ZoneId, target = c.Target, start = c.From, end = c.Until, now, offset = (c.Page - 1) * 20 });
        if (rows.Count == 0) return rows;
        var ids = rows.Select(x => x.Id).ToArray();
        var items = db.Queryable<Mailattachment>().Where(x => ids.Contains(x.mailId)).OrderBy(x => x.sortOrder)
            .ToList().ToLookup(x => x.mailId);
        foreach (var row in rows)
            row.Rewards = items[row.Id].Select(x => new MailPrize(x.itemId, x.quantity)).ToArray();
        return rows;
    }

    internal MailAdminResult Revoke(MailDraft c)
    {
        using var dbLease = DBService.Instance.RentGame();
        var db = dbLease.Client;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int changed = db.Ado.ExecuteCommand(@"UPDATE mailmessage SET revokedAt=@now,revokedBy=@actor
            WHERE id=@id AND sourceType=100005 AND serverId=@zone AND revokedAt=0 AND expireTime>@now",
            new { now, actor = c.Actor, id = c.MailId, zone = ZoneId });
        if (changed != 1 && db.Ado.SqlQuery<long>(@"SELECT id FROM mailmessage WHERE id=@id AND
            serverId=@zone AND sourceType=100005 AND revokedAt>0", new { id = c.MailId, zone = ZoneId }).Count == 0)
            return new(Error: "邮件不存在或已过期");
        RefreshCommittedMail(db, c.MailId);
        return new(c.MailId);
    }

    internal MailAdminResult Send(MailDraft c)
    {
        if (c.Action != "send" || !MailAdminRules.ValidDraft(c)) return new(Error: "无效邮件");
        using var dbLease = DBService.Instance.RentGame();
        var db = dbLease.Client;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long send = c.SendTime == 0 ? now : c.SendTime;
        string hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(c)));
        var args = new { pid = c.PlayerId, operation = c.Operation, key = "gm:" + ZoneId + ":" + c.Operation, hash,
            target = c.Target, zone = ZoneId, cutoff = c.ExistingOnly && c.Target != 1 ? send : 0,
            send, expiry = send + c.Days * 86400L, title = c.Title, body = c.Body,
            kind = c.Rewards.Length == 0 ? 0 : 1, actor = c.Actor };
        db.Ado.BeginTran(IsolationLevel.ReadCommitted);
        try
        {
            var previous = db.Ado.SqlQuery<PurgedMailSource>(@"SELECT id mailId, requestHash payloadHash FROM mailmessage
                WHERE serverId=@zone AND operationId=@operation FOR UPDATE", args).SingleOrDefault()
                ?? db.Ado.SqlQuery<PurgedMailSource>(@"SELECT mailId,payloadHash FROM mail_purged_source
                WHERE toPlayerId=0 AND sourceType=100005 AND sourceKey=@key",args).SingleOrDefault();
            if (previous != null)
            {
                db.Ado.CommitTran();
                if (previous.payloadHash != hash) return new(Error: "操作编号冲突");
                return new(previous.mailId);
            }
            if (args.expiry <= now)
            {
                db.Ado.RollbackTran();
                return new(Error: "邮件已经过期");
            }
            if (c.Target == 1 && db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@pid FOR UPDATE",args).Count == 0)
            {
                db.Ado.RollbackTran();
                return new(Error: "该区服不存在此角色");
            }
            db.Ado.ExecuteCommand(@"INSERT INTO mailmessage(toPlayerId,sourceType,sourceKey,requestHash,operationId,
                targetType,serverId,registerBefore,sendTime,expireTime,title,msgBody,mailType,operatorName)
                VALUES(@pid,100005,@key,@hash,@operation,@target,@zone,@cutoff,@send,@expiry,@title,@body,@kind,@actor)
                ON DUPLICATE KEY UPDATE id=id", args);
            long id = db.Ado.SqlQuery<long>(@"SELECT id FROM mailmessage WHERE toPlayerId=@pid AND sourceType=100005
                AND sourceKey=@key AND requestHash=@hash FOR UPDATE", args).SingleOrDefault();
            if (id == 0)
            {
                db.Ado.RollbackTran();
                return new(Error: "操作编号冲突或邮件已经过期");
            }
            if (c.Rewards.Length > 0 && !db.Queryable<Mailattachment>().Any(x => x.mailId == id))
                GM_MailMsgMgr.InsertAttachmentsLocked(db, id, c.Rewards.Select(x => new MailReward { ItemId=x.ItemId, Quantity=x.Quantity }).ToArray());
            db.Ado.CommitTran();
            RefreshCommittedMail(db, id);
            return new(id);
        }
        catch { db.Ado.RollbackTran(); throw; }
    }

    internal (Dictionary<long, Mailmessage> Mail, ILookup<long, Mailattachment> Items, HashSet<long> Purged)
        ReadForAdmin(long playerId, long[] ids)
    {
        using var dbLease = DBService.Instance.RentGame();
        var db = dbLease.Client;
        var mail = ids.Length == 0 ? new Dictionary<long, Mailmessage>() : db.Queryable<Mailmessage>()
            .Where(m => m.toPlayerId == playerId && ids.Contains(m.id)).ToList().ToDictionary(m => m.id);
        var owned = mail.Keys.ToArray();
        var items = owned.Length == 0 ? new List<Mailattachment>() : db.Queryable<Mailattachment>()
            .Where(a => owned.Contains(a.mailId)).OrderBy(a => a.sortOrder).ToList();
        var purged = new HashSet<long>();
        if (owned.Length < ids.Length)
        {
            var missing = ids.Except(owned).ToHashSet();
            var records = db.Ado.SqlQuery<long>(
                "SELECT mailId FROM mail_purged_source WHERE toPlayerId=@playerId", new { playerId });
            purged.UnionWith(records.Where(missing.Contains));
        }
        return (mail, items.ToLookup(a => a.mailId), purged);
    }

    internal IReadOnlyList<MailClaimReceipt> ReadClaimHistory(SqlSugarClient db, long id, long beginSeconds, long endSeconds) =>
        db.Ado.SqlQuery<MailClaimReceipt>(@"SELECT CAST(id AS CHAR) RecordId, title Detail, claim_snapshot_json Snapshot
            FROM mailmessage WHERE targetType=1 AND toPlayerId=@id AND sendTime<@endSeconds
            AND (claimTime>=@beginSeconds OR claimTime=0) AND (claim_snapshot_json IS NOT NULL OR claimTime>0)
            UNION ALL
            SELECT CAST(m.id AS CHAR), m.title, r.claim_snapshot_json
            FROM mailrecord r JOIN mailmessage m ON m.id=r.mailId
            WHERE r.playerId=@id AND m.targetType IN (2,3) AND m.sendTime<@endSeconds
            AND (r.claimTime>=@beginSeconds OR r.claimTime=0) AND (r.claim_snapshot_json IS NOT NULL OR r.claimTime>0)",
            new { id, beginSeconds, endSeconds });

    private static void RefreshCommittedMail(SqlSugarClient db, long id)
    {
        try
        {
            GM_MailMsgMgr.Instance.ReloadSchedule(db, id);
        }
        catch (Exception ex)
        {
            // The write already committed. Do not report a failed transaction or roll it back.
            GM_MailMsgMgr.Instance.InvalidateSnapshots();
            Logger.Error(ex, "Failed to update the in-memory schedule for committed mail {0}.", id);
        }
    }

    // Retire at most one expired campaign and a bounded slice of its state per pass.
    // The operation receipt remains replayable after both the mail and its rewards are gone.
    internal void PurgeAdminMail(SqlSugarClient db, DateTime now)
    {
        long cutoff = new DateTimeOffset(now.AddDays(-EconomicOperationPersistence.StandardRetentionDays)).ToUnixTimeSeconds();
        db.Ado.BeginTran(IsolationLevel.ReadCommitted);
        try
        {
            var mail = db.Ado.SqlQuery<Mailmessage>(@"SELECT id,sourceKey,requestHash FROM mailmessage
                WHERE serverId=@zone AND sourceType=100005 AND (expireTime<=@cutoff OR (revokedAt>0 AND revokedAt<=@cutoff))
                ORDER BY id LIMIT 1 FOR UPDATE", new { zone = ZoneId, cutoff }).SingleOrDefault();
            if (mail != null && db.Ado.ExecuteCommand("DELETE FROM mailrecord WHERE mailId=@id LIMIT 1000",
                new { mail.id }) < 1000)
            {
                RequireOne(db.Ado.ExecuteCommand(@"INSERT INTO mail_purged_source(toPlayerId,sourceType,sourceKey,mailId,payloadHash)
                    VALUES(0,100005,@sourceKey,@id,@requestHash)", new { mail.id, mail.sourceKey, mail.requestHash }));
                db.Ado.ExecuteCommand("DELETE FROM mailattachment WHERE mailId=@id", new { mail.id });
                RequireOne(db.Ado.ExecuteCommand("DELETE FROM mailmessage WHERE id=@id", new { mail.id }));
            }
            db.Ado.CommitTran();
        }
        catch { db.Ado.RollbackTran(); throw; }
    }

    private static void RequireOne(int affected)
    {
        if (affected != 1) throw new InvalidOperationException("Concurrent admin mail cleanup.");
    }
}
