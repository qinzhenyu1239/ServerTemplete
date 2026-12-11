using System.Reflection;
using System.Text.RegularExpressions;
using DotNetty.Transport.Channels.Embedded;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_MailMessage;
using Game.Core.GM_RedDot;
using Game.Core.Maintenance;
using Game.Datas.GMEntities;
using Game.Datas.Excels;
using Game.Datas.Messages;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Mail;
public sealed class MailMySqlTests
{
    [DatabaseFact, Trait("Category","Database")]
    public async Task SoftDeletedMailIsPurgedAfterThirtyDaysAndSourceRemainsIdempotent() => await Run(async e =>
    {
        var mailbox = GM_MailMsgMgr.Instance;
        ((Item)e.ItemConfigs["1"]).ItemMAX = 3;
        var original = e.Send("season-reward", reward: true, source: "season-1");
        var claim = mailbox.Execute(e.PlayerId, MailAction.Claim, original.MailId);
        long overflowId = Assert.Single(claim.AddedIds);
        Assert.Equal(MailStatus.Success, mailbox.Execute(e.PlayerId, MailAction.Delete, original.MailId).Status);
        DateTime now = DateTime.UtcNow;
        long cutoff = new DateTimeOffset(now.AddDays(-30)).ToUnixTimeSeconds();
        await e.Sql($"UPDATE mailmessage SET deleteTime={cutoff + 1} WHERE id={original.MailId};" +
            $"UPDATE mailmessage SET sendTime={cutoff - 1} WHERE id={overflowId}");
        Assert.Equal(0, mailbox.PurgeDeletedMail(now));
        Assert.Equal(1, await e.Scalar($"SELECT COUNT(*) FROM mailattachment WHERE mailId={original.MailId}"));

        await e.Sql($"UPDATE mailmessage SET deleteTime={cutoff} WHERE id={original.MailId}");
        Assert.Equal(1, mailbox.PurgeDeletedMail(now));
        Assert.Equal(0, mailbox.PurgeDeletedMail(now));
        Assert.Equal(0, await e.Scalar($"SELECT COUNT(*) FROM mailmessage WHERE id={original.MailId}"));
        Assert.Equal(0, await e.Scalar($"SELECT COUNT(*) FROM mailattachment WHERE mailId={original.MailId}"));
        Assert.Equal(1, await e.Scalar($"SELECT COUNT(*) FROM mailattachment WHERE mailId={overflowId}"));

        var repeated = e.Send("season-reward", reward: true, source: "season-1");
        Assert.Equal(MailStatus.Success, repeated.Status);
        Assert.Equal(original.MailId, repeated.MailId);
        Assert.Equal(MailStatus.SourceConflict, e.Send("different", reward: true, source: "season-1").Status);
        Assert.Single(mailbox.Execute(e.PlayerId, MailAction.List).Items);
    });

    [DatabaseFact, Trait("Category","Database")]
    public async Task OverflowMailSurvivesCleanupAndCanBeClaimedInParts() => await Run(async e =>
    {
        ((Item)e.ItemConfigs["1"]).ItemMAX = 3;
        var original = e.Send("original", reward: true, source: "overflow-test");
        GM_MailMsgMgr mailbox = GM_MailMsgMgr.Instance;

        await e.Sql("CREATE TRIGGER reject_overflow BEFORE INSERT ON mailattachment FOR EACH ROW " +
            "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='reject overflow attachment'");
        Assert.Equal(MailStatus.Failed, mailbox.Execute(e.PlayerId, MailAction.Claim, original.MailId).Status);
        Assert.Equal(0, await e.Scalar($"SELECT COUNT(*) FROM player_item WHERE player_id={e.PlayerId}"));
        Assert.Equal(0, await e.Scalar($"SELECT claimTime FROM mailmessage WHERE id={original.MailId}"));
        await e.Sql("DROP TRIGGER reject_overflow");

        var claim = mailbox.Execute(e.PlayerId, MailAction.Claim, original.MailId);
        Assert.Equal(MailStatus.Success, claim.Status);
        Assert.Equal(3, claim.ItemQuantities[1]);
        long overflowId = Assert.Single(claim.AddedIds);
        Assert.Equal(2, Assert.Single(claim.Items.Single(item => item.Mail.id == overflowId).Attachments).quantity);
        Assert.Equal(original.MailId, e.Send("original", reward: true, source: "overflow-test").MailId);
        Assert.Empty(mailbox.Execute(e.PlayerId, MailAction.Claim, original.MailId).AddedIds);
        Assert.Equal(MailStatus.NotAllowed, mailbox.Execute(e.PlayerId, MailAction.ClaimAll).Status);

        mailbox.Configure(1);
        e.Send("newer");
        Assert.Contains(mailbox.Execute(e.PlayerId, MailAction.List).Items, item => item.Mail.id == overflowId);
        Assert.Equal(1, await e.Scalar($"SELECT isActive FROM playerreddot WHERE instanceId={overflowId}"));
        await e.Sql($"UPDATE player_item SET quantity=2 WHERE player_id={e.PlayerId} AND item_id=1");
        var partial = mailbox.Execute(e.PlayerId, MailAction.Claim, overflowId);
        Assert.Equal(MailStatus.Success, partial.Status);
        Assert.Empty(partial.AddedIds);
        Assert.Equal(3, partial.ItemQuantities[1]);
        var pending = partial.Items.Single(item => item.Mail.id == overflowId);
        Assert.Equal(0, pending.Mail.claimTime);
        Assert.Equal(1, Assert.Single(pending.Attachments).quantity);
        Assert.Equal(MailStatus.NotAllowed, mailbox.Execute(e.PlayerId, MailAction.Delete, overflowId).Status);
        await e.Sql($"UPDATE player_item SET quantity=2 WHERE player_id={e.PlayerId} AND item_id=1");
        Assert.Equal(MailStatus.Success, mailbox.Execute(e.PlayerId, MailAction.Claim, overflowId).Status);
        Assert.True(await e.Scalar($"SELECT claimTime FROM mailmessage WHERE id={overflowId}") > 0);
        Assert.Equal(0, await e.Scalar($"SELECT isActive FROM playerreddot WHERE instanceId={overflowId}"));
    }, enableRedDot: true);

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task ClaimAllMarksOrdinaryUnreadMailAcrossPagesEvenWithoutRewards() => await Run(async e=>
    {
        for (int i = 0; i < 13; i++) e.Send("ordinary-page-" + i);
        var expired = e.Send("excluded-expired");
        var deleted = e.Send("excluded-deleted");
        var foreign = e.Send("excluded-other-player");
        await e.Sql($"UPDATE mailmessage SET expireTime=UNIX_TIMESTAMP()-1 WHERE id={expired.MailId};" +
            $"UPDATE mailmessage SET deleteTime=UNIX_TIMESTAMP(),deleteReason=1 WHERE id={deleted.MailId};" +
            $"UPDATE mailmessage SET toPlayerId={e.PlayerId+1} WHERE id={foreign.MailId}");

        var response = MailModule.Instance.HandlerClaimAllMail(e.Session, new ReqMailClaimAll(), e.PlayerId);

        Assert.Equal((int)Game.Respones.MailNoRewards, response.status);
        Assert.Equal(13, response.count);
        Assert.Equal(0, response.unreadCount);
        Assert.Equal(10, response.items.Count);
        Assert.True(response.hasMore);
        Assert.All(response.items, mail => Assert.True(mail.readTime > 0));
        Assert.Empty(response.itemQuantities);
        Assert.Equal(13, await e.Scalar($"SELECT COUNT(*) FROM mailmessage WHERE toPlayerId={e.PlayerId} " +
            "AND title LIKE 'ordinary-page-%' AND readTime>0"));
        Assert.Equal(0, await e.Scalar($"SELECT readTime FROM mailmessage WHERE id={expired.MailId}"));
        Assert.Equal(0, await e.Scalar($"SELECT readTime FROM mailmessage WHERE id={deleted.MailId}"));
        Assert.Equal(0, await e.Scalar($"SELECT readTime FROM mailmessage WHERE id={foreign.MailId}"));

        var page = MailModule.Instance.HandlerGetMailList(e.Session, new ReqMailList { offset = 10, pageSize = 50 }, e.PlayerId);
        Assert.Equal(3, page.items.Count);
        Assert.All(page.items, mail => Assert.True(mail.readTime > 0));
        Assert.Equal(0, page.unreadCount);
        Assert.Equal(0, await e.Scalar($"SELECT COUNT(*) FROM player_item WHERE player_id={e.PlayerId}"));
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task ClaimAllMarksOrdinaryAndPreviouslyClaimedUnreadMailWithoutRegranting() => await Run(async e=>
    {
        var ordinary = e.Send("ordinary-unread");
        var reward = e.Send("reward-unread", true);
        var claimed = e.Send("previously-claimed", true);
        Assert.Equal(MailStatus.Success, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Claim, claimed.MailId).Status);
        // Legacy data can contain claimed rewards whose read flag was not populated.
        await e.Sql($"UPDATE mailmessage SET readTime=0 WHERE id={claimed.MailId}");

        var response = MailModule.Instance.HandlerClaimAllMail(e.Session, new ReqMailClaimAll(), e.PlayerId);

        Assert.Equal((int)Game.Respones.OK, response.status);
        Assert.Equal(0, response.unreadCount);
        Assert.Equal(3, response.items.Count);
        Assert.All(response.items, mail => Assert.True(mail.readTime > 0));
        Assert.Equal(0, await e.Scalar($"SELECT claimTime FROM mailmessage WHERE id={ordinary.MailId}"));
        Assert.True(await e.Scalar($"SELECT claimTime FROM mailmessage WHERE id={reward.MailId}") > 0);
        Assert.Equal(10, await e.Scalar($"SELECT quantity FROM player_item WHERE player_id={e.PlayerId} AND item_id=1"));
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task MailChangesReturnStateThroughResponsesWithoutPushing() => await Run(async e=>
    {
        var channel = Assert.IsType<EmbeddedChannel>(e.Session.client);
        void NoPush()
        {
            channel.RunPendingTasks();
            Assert.Null(channel.ReadOutbound<object>());
        }

        var initial = MailModule.Instance.HandlerGetMailSummary(e.Session, new ReqMailSummary(), e.PlayerId);
        var sent = e.Send("manual-refresh-reward", true);
        Assert.Equal(MailStatus.Success, sent.Status);
        NoPush();

        var summary = MailModule.Instance.HandlerGetMailSummary(e.Session, new ReqMailSummary(), e.PlayerId);
        Assert.Equal(1, summary.count);
        Assert.Equal(1, summary.unreadCount);
        Assert.True(summary.mailboxVersion > initial.mailboxVersion);
        NoPush();

        var read = MailModule.Instance.HandlerReadMail(e.Session, new ReqMailRead { mailId = sent.MailId }, e.PlayerId);
        Assert.Equal(0, read.unreadCount);
        Assert.True(read.mailboxVersion > summary.mailboxVersion);
        Assert.Equal(5, Assert.Single(read.detail.attachments).quantity);
        NoPush();

        var claim = MailModule.Instance.HandlerClaimMail(e.Session, new ReqMailClaim { mailId = sent.MailId }, e.PlayerId);
        Assert.Equal((int)Game.Respones.OK, claim.status);
        Assert.True(claim.mailboxVersion > read.mailboxVersion);
        Assert.Equal(5, Assert.Single(claim.itemQuantities).quantity);
        NoPush();

        var repeated = MailModule.Instance.HandlerClaimMail(e.Session, new ReqMailClaim { mailId = sent.MailId }, e.PlayerId);
        Assert.Equal(claim.mailboxVersion, repeated.mailboxVersion);
        Assert.Equal(5, await e.Scalar($"SELECT quantity FROM player_item WHERE player_id={e.PlayerId} AND item_id=1"));
        NoPush();

        var deleted = MailModule.Instance.HandlerDeleteMail(e.Session, new ReqMailDelete { mailId = sent.MailId }, e.PlayerId);
        Assert.Equal(0, deleted.count);
        Assert.True(deleted.mailboxVersion > claim.mailboxVersion);
        NoPush();

        var expired = e.Send("manual-refresh-expired", true);
        await e.Sql($"UPDATE mailmessage SET expireTime=UNIX_TIMESTAMP()-1 WHERE id={expired.MailId}");
        GM_MailMsgMgr.Instance.ExpireDue();
        Assert.Equal(2, await e.Scalar($"SELECT deleteReason FROM mailmessage WHERE id={expired.MailId}"));
        Assert.Equal(0, MailModule.Instance.HandlerGetMailSummary(e.Session, new ReqMailSummary(), e.PlayerId).count);
        NoPush();
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task NewPlayerTestMailsIncludeClaimableRewardsAndDoNotDuplicateOnRetry() => await Run(async e=>
    {
        e.ItemConfigs["10001"] = new Item { id = 10001 };
        e.ItemConfigs["10002"] = new Item { id = 10002 };
        Assert.Equal(10, Game.Debug.MailDebugTool.SendNewPlayerMails(e.PlayerId));
        Assert.Equal(10, await e.Scalar($"SELECT COUNT(*) FROM mailmessage WHERE toPlayerId={e.PlayerId}"));
        Assert.Equal(10, await e.Scalar($"SELECT COUNT(*) FROM mailmessage WHERE toPlayerId={e.PlayerId} " +
            "AND readTime=0 AND claimTime=0 AND deleteTime=0 AND expireTime-sendTime=86400"));
        Assert.Equal(7, await e.Scalar($"SELECT COUNT(*) FROM mailmessage WHERE toPlayerId={e.PlayerId} AND mailType=0"));
        Assert.Equal(3, await e.Scalar($"SELECT COUNT(*) FROM mailmessage WHERE toPlayerId={e.PlayerId} AND mailType=1"));
        Assert.Equal(4, await e.Scalar("SELECT COUNT(*) FROM mailattachment"));
        Assert.Equal(16, await e.Scalar("SELECT SUM(quantity) FROM mailattachment WHERE itemId=10001"));
        Assert.Equal(20, await e.Scalar("SELECT SUM(quantity) FROM mailattachment WHERE itemId=10002"));
        Assert.Equal(0, await e.Scalar($"SELECT COUNT(*) FROM mailmessage WHERE toPlayerId={e.PlayerId+1}"));
        Assert.Equal(0, await e.Scalar($"SELECT COUNT(*) FROM player_item WHERE player_id={e.PlayerId}"));

        Assert.Equal(10, Game.Debug.MailDebugTool.SendNewPlayerMails(e.PlayerId));
        Assert.Equal(10, await e.Scalar($"SELECT COUNT(*) FROM mailmessage WHERE toPlayerId={e.PlayerId}"));
        Assert.Equal(4, await e.Scalar("SELECT COUNT(*) FROM mailattachment"));
        Assert.Equal(10, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Summary).UnreadCount);

        long singleMailId = await e.Scalar($"SELECT id FROM mailmessage WHERE toPlayerId={e.PlayerId} " +
            "AND sourceKey='debug:new-player-reward-mail:v1:8'");
        var detail = GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Read, singleMailId);
        var attachment = Assert.Single(detail.Items.Single(item => item.Mail.id == singleMailId).Attachments);
        Assert.Equal(10001, attachment.itemId);
        Assert.Equal(1, attachment.quantity);
        Assert.Equal(MailStatus.Success, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Claim, singleMailId).Status);
        Assert.Equal(MailStatus.Success, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Claim, singleMailId).Status);
        Assert.Equal(1, await e.Scalar($"SELECT quantity FROM player_item WHERE player_id={e.PlayerId} AND item_id=10001"));

        Assert.Equal(MailStatus.Success, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.ClaimAll).Status);
        Assert.Equal(MailStatus.NoRewards, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.ClaimAll).Status);
        Assert.Equal(16, await e.Scalar($"SELECT quantity FROM player_item WHERE player_id={e.PlayerId} AND item_id=10001"));
        Assert.Equal(20, await e.Scalar($"SELECT quantity FROM player_item WHERE player_id={e.PlayerId} AND item_id=10002"));
        Assert.Equal(3, await e.Scalar($"SELECT COUNT(*) FROM mailmessage WHERE toPlayerId={e.PlayerId} AND claimTime>0"));
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task ExpiryWorkerCleansExpiredMailWithoutManualScan() => await Run(async e=>
    {
        var expired = e.Send("worker-expired", true);
        var valid = e.Send("worker-valid");
        await e.Sql($"UPDATE mailmessage SET expireTime=UNIX_TIMESTAMP()-1 WHERE id={expired.MailId}");
        MailCleanupService.Instance.Start();
        try
        {
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (await e.Scalar($"SELECT deleteTime FROM mailmessage WHERE id={expired.MailId}") == 0 &&
                deadline.Elapsed < TimeSpan.FromSeconds(10))
                await System.Threading.Tasks.Task.Delay(100);
        }
        finally { MailCleanupService.Instance.Stop(); }
        Assert.Equal(2, await e.Scalar($"SELECT deleteReason FROM mailmessage WHERE id={expired.MailId}"));
        Assert.Equal(0, await e.Scalar($"SELECT deleteTime FROM mailmessage WHERE id={valid.MailId}"));
        Assert.Equal(0, await e.Scalar($"SELECT claimTime FROM mailmessage WHERE id={expired.MailId}"));
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task SummaryCountsOnlyValidMailWithoutLoadingAttachments() => await Run(async e=>
    {
        var empty=GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Summary);
        Assert.Equal(MailStatus.Success,empty.Status);
        Assert.Equal(0,empty.Count);
        Assert.Equal(0,empty.UnreadCount);

        var unread=e.Send("legacy-unread",true);
        var read=e.Send("read-unclaimed",true);
        var expired=e.Send("expired");
        var deleted=e.Send("deleted");
        var foreign=e.Send("other-player");
        GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Read,read.MailId);
        await e.Sql($"UPDATE mailmessage SET expireTime=0 WHERE id={unread.MailId};"+
            $"UPDATE mailmessage SET expireTime=UNIX_TIMESTAMP() WHERE id={expired.MailId};"+
            $"UPDATE mailmessage SET deleteTime=UNIX_TIMESTAMP(),deleteReason=1 WHERE id={deleted.MailId};"+
            $"UPDATE mailmessage SET toPlayerId={e.PlayerId+1} WHERE id={foreign.MailId}");
        // This fixture owns an isolated temporary database. Summary must not access the attachment table.
        await e.Sql("DROP TABLE mailattachment");

        var summary=GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Summary);
        Assert.Equal(MailStatus.Success,summary.Status);
        Assert.Equal(2,summary.Count);
        Assert.Equal(1,summary.UnreadCount);
        Assert.Equal(20,summary.Capacity);
        Assert.True(summary.ServerTime>0);
        Assert.Empty(summary.Items);
        Assert.Equal(0,await e.Scalar($"SELECT readTime FROM mailmessage WHERE id={unread.MailId}"));
        Assert.Equal(0,await e.Scalar($"SELECT deleteTime FROM mailmessage WHERE id={expired.MailId}"));
        Assert.Equal(0,await e.Scalar($"SELECT claimTime FROM mailmessage WHERE id={read.MailId}"));

        var response=MailModule.Instance.HandlerGetMailSummary(e.Session,new ReqMailSummary(),e.PlayerId);
        Assert.Equal((int)Game.Respones.OK,response.status);
        Assert.Equal(2,response.count);
        Assert.Equal(1,response.unreadCount);
        Assert.Empty(response.items);
        Assert.Null(response.detail);
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task ModuleValidationRejectsInvalidRequestsAndStaleSessions() => await Run(async e=>
    {
        var module=MailModule.Instance;
        Assert.All(new[]
        {
            module.HandlerGetMailSummary(e.Session,null,e.PlayerId).status,
            module.HandlerGetMailList(e.Session,new ReqMailList{offset=-1},e.PlayerId).status,
            module.HandlerGetMailList(e.Session,new ReqMailList{pageSize=51},e.PlayerId).status,
            module.HandlerGetMailList(e.Session,new ReqMailList{offset=int.MaxValue},e.PlayerId).status,
            module.HandlerReadMail(e.Session,new ReqMailRead{mailId=0},e.PlayerId).status,
            module.HandlerClaimMail(e.Session,null,e.PlayerId).status,
            module.HandlerClaimAllMail(e.Session,null,e.PlayerId).status,
            module.HandlerDeleteMail(e.Session,new ReqMailDelete{mailId=-1},e.PlayerId).status,
            module.HandlerDeleteReadMail(e.Session,null,e.PlayerId).status,
            module.HandlerReqPullingMailMsg(e.Session,null,e.PlayerId).status,
            module.HandlerReqUpdateMailMsg(e.Session,new ReqUpdateMailMsg{mailMsgId=1,status=0},e.PlayerId).status
        },status=>Assert.Equal((int)Game.Respones.InvalidParams,status));
        var stale=new IdSession{playerId=e.PlayerId};
        Assert.Equal((int)Game.Respones.AccountIsNotLogin,module.HandlerGetMailList(stale,new ReqMailList(),e.PlayerId).status);
        Assert.Equal((int)Game.Respones.AccountIsNotLogin,module.HandlerReqUpdateMailMsg(stale,null,e.PlayerId).status);
        Assert.Equal(0,await e.Scalar("SELECT COUNT(*) FROM mailmessage"));
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task MigrationIsRepeatableAndKeepsOldMailContentAndStatus() => await Run(async e=>
    {
        Assert.Equal(3,await e.Scalar("SELECT COUNT(*) FROM mailmessage WHERE title='历史邮件' AND expireTime=0"));
        Assert.Equal(0,await e.Scalar("SELECT readTime FROM mailmessage WHERE id=1"));
        Assert.Equal(123,await e.Scalar("SELECT readTime FROM mailmessage WHERE id=2"));
        Assert.True(await e.Scalar("SELECT deleteTime FROM mailmessage WHERE id=3")>0);
        Assert.Equal(2,GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Summary).Count);
        Assert.Equal(0,await e.Scalar("SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='playerreddot'"));
    },legacy:true);

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task SendDedupeOrderingOwnershipAndConcurrentClaim() => await Run(async e=>
    {
        var first=e.Send("reward",true,"event-1",new[]{new MailReward{ItemId=1,Quantity=3},new MailReward{ItemId=1,Quantity=2},new MailReward{ItemId=2,Quantity=7}});
        var duplicate=e.Send("reward",true,"event-1",new[]{new MailReward{ItemId=1,Quantity=3},new MailReward{ItemId=1,Quantity=2},new MailReward{ItemId=2,Quantity=7}});
        Assert.Equal(first.MailId,duplicate.MailId);Assert.Equal(1,await e.Scalar("SELECT COUNT(*) FROM mailmessage"));
        Assert.Equal(MailStatus.SourceConflict,e.Send("different",true,"event-1").Status);
        Assert.Equal(MailStatus.NotFound,GM_MailMsgMgr.Instance.Execute(e.PlayerId+1,MailAction.Read,first.MailId).Status);
        Assert.Equal(MailStatus.NotAllowed,GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Delete,first.MailId).Status);
        var detail=MailModule.Instance.HandlerReadMail(e.Session,new ReqMailRead{mailId=first.MailId},e.PlayerId);
        Assert.Equal(1,detail.status);Assert.Equal(new[]{1,1,2},detail.detail.attachments.Select(a=>a.itemId));
        Assert.Equal(0,detail.unreadCount);
        var claims=await System.Threading.Tasks.Task.WhenAll(Enumerable.Range(0,8).Select(_=>System.Threading.Tasks.Task.Run(()=>GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Claim,first.MailId))));
        Assert.All(claims,r=>Assert.Equal(MailStatus.Success,r.Status));
        Assert.Equal(5,await e.Scalar("SELECT quantity FROM player_item WHERE item_id=1"));
        Assert.Equal(7,await e.Scalar("SELECT quantity FROM player_item WHERE item_id=2"));
        Assert.Equal(5,e.Entity.uItem.quantities[1]);
        Assert.Equal(MailStatus.Success,GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Delete,first.MailId).Status);
        Assert.Equal(5,await e.Scalar("SELECT quantity FROM player_item WHERE item_id=1"));
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task ClaimAllValidationFailureMarksAllReadButGrantsNothing() => await Run(async e=>
    {
        e.Send("ordinary");e.Send("valid",true);e.Send("invalid",true,null,new[]{new MailReward{ItemId=2,Quantity=9}});
        e.ItemConfigs.Remove("2");
        var failed=GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.ClaimAll);
        Assert.Equal(MailStatus.InvalidReward,failed.Status);Assert.Equal(0,failed.UnreadCount);
        Assert.Equal(0,await e.Scalar("SELECT COUNT(*) FROM player_item WHERE quantity>0"));
        Assert.Equal(0,await e.Scalar("SELECT COUNT(*) FROM mailmessage WHERE claimTime>0"));
        var deletion=GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.DeleteRead);
        Assert.Equal(2,deletion.Count);
        e.ItemConfigs.Add("2",new Item { id=2 });
        var claimed=GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.ClaimAll);
        Assert.Equal(MailStatus.Success,claimed.Status);Assert.Equal(2,await e.Scalar("SELECT COUNT(*) FROM mailmessage WHERE claimTime>0"));
        Assert.Equal(MailStatus.NoRewards,GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.ClaimAll).Status);
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task OverflowAndDatabaseFailureNeverPartiallyGrantOrUpdateComponents() => await Run(async e=>
    {
        e.Send("one",true);e.Send("two",true,null,new[]{new MailReward{ItemId=2,Quantity=9}});
        await e.Sql($"INSERT INTO player_item(player_id,item_id,quantity) VALUES({e.PlayerId},1,{long.MaxValue})");
        var overflow=GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.ClaimAll);
        Assert.Equal(MailStatus.InvalidReward,overflow.Status);
        Assert.Equal(2,await e.Scalar("SELECT COUNT(*) FROM mailmessage WHERE readTime=0"));
        Assert.Equal(0,await e.Scalar("SELECT COUNT(*) FROM mailmessage WHERE claimTime>0"));
        await e.Sql("UPDATE player_item SET quantity=0");
        e.Send("db-failure-unread");
        await e.Sql("CREATE TRIGGER reject_mail_claim BEFORE UPDATE ON mailmessage FOR EACH ROW BEGIN " +
            "IF NEW.claimTime>OLD.claimTime THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback claim'; END IF; END");
        var failure=GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.ClaimAll);
        Assert.Equal(MailStatus.Failed,failure.Status);
        Assert.Equal(3,await e.Scalar("SELECT COUNT(*) FROM mailmessage WHERE readTime=0"));
        Assert.Equal(0,await e.Scalar("SELECT SUM(quantity) FROM player_item"));
        Assert.Empty(e.Entity.uItem.quantities);
        await e.Sql("DROP TRIGGER reject_mail_claim");
        Assert.Equal(MailStatus.Success,GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.ClaimAll).Status);
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task ExpiryAndCapacityCleanUnreadUnclaimedMailAndReadsStayIdempotent() => await Run(async e=>
    {
        GM_MailMsgMgr.Instance.Configure(2);
        var a=e.Send("old",true);var b=e.Send("new");var c=e.Send("newest");
        Assert.Equal(3,await e.Scalar($"SELECT deleteReason FROM mailmessage WHERE id={a.MailId}"));
        var list=GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.List);
        Assert.Equal(new[]{c.MailId,b.MailId},list.Items.Select(d=>d.Mail.id));
        GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Read,b.MailId);
        long read=await e.Scalar($"SELECT readTime FROM mailmessage WHERE id={b.MailId}");
        GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Read,b.MailId);
        Assert.Equal(read,await e.Scalar($"SELECT readTime FROM mailmessage WHERE id={b.MailId}"));
        await e.Sql($"UPDATE mailmessage SET expireTime=UNIX_TIMESTAMP()-1 WHERE id={c.MailId}");
        Assert.Equal(0,GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Summary).UnreadCount);
        GM_MailMsgMgr.Instance.ExpireDue();
        Assert.Equal(2,await e.Scalar($"SELECT deleteReason FROM mailmessage WHERE id={c.MailId}"));
        Assert.Equal(MailStatus.NotFound,GM_MailMsgMgr.Instance.Execute(e.PlayerId,MailAction.Claim,a.MailId).Status);
        var legacy=MailModule.Instance.HandlerReqPullingMailMsg(e.Session,new ReqPullingMailMsg(),e.PlayerId);
        Assert.Equal(1,legacy.status);Assert.Equal(b.MailId,Assert.Single(legacy.mailMessages).msgId);
        Assert.Equal(-103,MailModule.Instance.HandlerReqUpdateMailMsg(e.Session,new ReqUpdateMailMsg{mailMsgId=b.MailId,status=0},e.PlayerId).status);
    });

    [DatabaseFact, Trait("Category","Database")]
    public async System.Threading.Tasks.Task ClaimReturnsOnlyAffectedAbsoluteTotalsAndPreservesUseState() => await Run(async e=>
    {
        e.ItemConfigs["2001"] = new Item { id = 2001, type = 6 };
        e.ItemConfigs["11001"] = new Item { id = 11001, type = 5 };
        e.ItemConfigs["11002"] = new Item { id = 11002, type = 5 };
        e.ItemConfigs["10001"] = new Item { id = 10001, type = 1 };
        await e.Sql($"INSERT INTO player_item(player_id,item_id,quantity,is_on_use) VALUES ({e.PlayerId},2001,2,1),({e.PlayerId},11001,1,1)");
        e.Entity.uPlayer.playerInfo = new Game.Datas.DBEntities.Player { id = e.PlayerId };
        Game.Datas.GMEntities.ItemComponent.Reload(e.Entity);
        var mail = e.Send("gear-and-skin", true, rewards: new[] {
            new MailReward { ItemId = 2001, Quantity = 1 }, new MailReward { ItemId = 11002, Quantity = 1 },
            new MailReward { ItemId = 10001, Quantity = 5 } });
        var response = MailModule.Instance.HandlerClaimMail(e.Session, new ReqMailClaim { mailId = mail.MailId }, e.PlayerId);
        Assert.Equal(1, response.status);
        Assert.Equal(3, response.itemQuantities.Count);
        var gear = response.itemQuantities.Single(x => x.itemId == 2001);
        Assert.Equal(3, gear.quantity);
        Assert.Equal(1, await e.Scalar($"SELECT is_on_use FROM player_item WHERE player_id={e.PlayerId} AND item_id=2001"));
        Assert.False(response.itemQuantities.Single(x => x.itemId == 11002).isOnUse);
        Assert.DoesNotContain(response.itemQuantities, x => x.itemId == 11001);
        Assert.Equal(1, await e.Scalar($"SELECT is_on_use FROM player_item WHERE player_id={e.PlayerId} AND item_id=11001"));
        var repeated = MailModule.Instance.HandlerClaimMail(e.Session, new ReqMailClaim { mailId = mail.MailId }, e.PlayerId);
        Assert.Equal(1, repeated.status); Assert.Empty(repeated.itemQuantities);
        Assert.Equal(3, await e.Scalar($"SELECT quantity FROM player_item WHERE player_id={e.PlayerId} AND item_id=2001"));
        var bulk = e.Send("bulk-gear", true, rewards: new[] { new MailReward { ItemId = 2001, Quantity = 2 } });
        var all = MailModule.Instance.HandlerClaimAllMail(e.Session, new ReqMailClaimAll(), e.PlayerId);
        Assert.Equal(5, Assert.Single(all.itemQuantities).quantity);
        Assert.Equal(1, await e.Scalar($"SELECT is_on_use FROM player_item WHERE player_id={e.PlayerId} AND item_id=2001"));
    });

    [DatabaseFact, Trait("Category","Database")]
    public async Task UnreadRedDotReconcilesExistingMailAndTracksCommittedMailboxChanges() => await Run(async e =>
    {
        const string summaryRows = "SELECT COUNT(*) FROM playerreddot WHERE nodeId=1001 AND instanceId=0";
        bool IsActive(long playerId) => Assert.Single(GM_RedDotMgr.Instance.Initialize(playerId).States).IsActive;
        await e.Sql("INSERT INTO mailmessage(toPlayerId,fromPlayerId,title,msgBody,sendTime,expireTime) " +
            "VALUES(910001,-1,'legacy unread','body',UNIX_TIMESTAMP(),UNIX_TIMESTAMP()+3600)");
        long existing = await e.Scalar("SELECT id FROM mailmessage WHERE title='legacy unread'");
        Assert.Equal(1, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Summary).UnreadCount);
        Assert.Equal(0, await e.Scalar(summaryRows));
        Assert.Equal(1, await e.Scalar($"SELECT isActive FROM playerreddot WHERE instanceId={existing}"));
        var initial = RedDotModule.Instance.Initialize(e.Session, new ReqRedDotInit(), e.PlayerId);
        Assert.True(Assert.Single(initial.states).isActive);
        Assert.Equal(1001, Assert.Single(initial.states).nodeId);

        await e.Sql("UPDATE playerreddot SET updateTime=1");
        GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Summary);
        Assert.Equal(1, await e.Scalar("SELECT COUNT(*) FROM playerreddot WHERE updateTime=1"));

        await e.Sql("CREATE TRIGGER reject_mail_red_dot BEFORE UPDATE ON playerreddot FOR EACH ROW " +
            "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='mail red dot rollback'");
        Assert.Equal(MailStatus.Failed, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Read, existing).Status);
        Assert.Equal(0, await e.Scalar($"SELECT readTime FROM mailmessage WHERE id={existing}"));
        Assert.True(IsActive(e.PlayerId));
        Assert.Equal(1, await e.Scalar($"SELECT isActive FROM playerreddot WHERE instanceId={existing}"));
        Assert.Equal(initial.stateVersion, e.Entity.uRedDot.StateVersion);
        await e.Sql("DROP TRIGGER reject_mail_red_dot");

        var reward = e.Send("red-dot-attachment", reward: true);
        Assert.Equal(MailStatus.Success, reward.Status);
        GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Read, existing);
        Assert.True(IsActive(e.PlayerId));
        var openedReward = GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Read, reward.MailId);
        Assert.Equal(MailStatus.Success, openedReward.Status);
        Assert.Equal(0, openedReward.UnreadCount);
        Assert.Equal(1, await e.Scalar($"SELECT isActive FROM playerreddot WHERE instanceId={reward.MailId}"));
        Assert.True(IsActive(e.PlayerId));
        Assert.Equal(initial.stateVersion, e.Entity.uRedDot.StateVersion);
        Assert.Equal(MailStatus.Success, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.ClaimAll).Status);
        Assert.False(IsActive(e.PlayerId));
        Assert.Equal(initial.stateVersion + 1, e.Entity.uRedDot.StateVersion);
        Assert.Equal(2, await e.Scalar("SELECT COUNT(*) FROM playerreddot WHERE instanceId<>0 AND isActive=0"));
        Assert.Equal(MailStatus.Success, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Delete, existing).Status);
        Assert.Equal(0, await e.Scalar($"SELECT COUNT(*) FROM playerreddot WHERE instanceId={existing}"));

        var expiring = e.Send("red-dot-expiring");
        Assert.True(IsActive(e.PlayerId));
        await e.Sql($"UPDATE mailmessage SET expireTime=UNIX_TIMESTAMP()-1 WHERE id={expiring.MailId}");
        GM_MailMsgMgr.Instance.ExpireDue();
        Assert.False(IsActive(e.PlayerId));
        Assert.Equal(0, await e.Scalar($"SELECT COUNT(*) FROM playerreddot WHERE instanceId={expiring.MailId}"));

        var delivery = GM_MailMsgMgr.Instance.Send(new MailSendCommand
        {
            PlayerId = 910002, Title = "offline", Body = "body", LifetimeSeconds = 3600
        });
        Assert.Equal(MailStatus.Success, delivery.Status);
        Assert.True(IsActive(910002));
        Assert.Equal(1, await e.Scalar($"SELECT isActive FROM playerreddot WHERE playerId=910002 AND instanceId={delivery.MailId}"));
        Assert.Equal(0, await e.Scalar(summaryRows));
        await e.Sql("INSERT INTO playerreddot(playerId,nodeId,instanceId,isActive) VALUES(910001,1001,0,1)");
        e.Entity.uRedDot = null;
        Assert.False(IsActive(e.PlayerId));
        Assert.Equal(0, await e.Scalar("SELECT COUNT(*) FROM playerreddot WHERE nodeId=1000"));
    }, enableRedDot: true);


    private static async System.Threading.Tasks.Task Run(Func<Environment,System.Threading.Tasks.Task> test,bool legacy=false,bool enableRedDot=false)
    {
        string name="codex_mail_"+Guid.NewGuid().ToString("N");
        var builder=new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()){Database=""};
        await using var admin=new MySqlConnection(builder.ConnectionString);await admin.OpenAsync();
        await Command(admin,$"CREATE DATABASE `{name}` CHARACTER SET utf8mb4");
        builder.Database=name;
        var field=typeof(DBService).GetField("connGameDataStr",BindingFlags.Instance|BindingFlags.NonPublic);
        var old=field.GetValue(DBService.Instance);var channel=new EmbeddedChannel();
        var configs=(Dictionary<string,Dictionary<string,object>>)typeof(ExcelUtils)
            .GetField("dataDic",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
        bool hadItems=configs.TryGetValue(nameof(Item),out var previousItems);
        bool playerAdded = false;
        var redDot = GM_RedDotMgr.Instance;
        var previousCatalog = redDot.Catalog;
        var notificationField = typeof(GM_RedDotMgr).GetField("createNotification", BindingFlags.Instance | BindingFlags.NonPublic);
        var previousNotification = (Func<RedDotSnapshot, Message>)notificationField.GetValue(redDot);
        try
        {
            await using var db=new MySqlConnection(builder.ConnectionString);await db.OpenAsync();
            var root=new DirectoryInfo(AppContext.BaseDirectory);
            while(root!=null && !File.Exists(Path.Combine(root.FullName,"sql/zombie_game.sql")))root=root.Parent;
            string master=await File.ReadAllTextAsync(Path.Combine(root.FullName,"sql/zombie_game.sql"));
            await Command(db,"CREATE TABLE player(id BIGINT PRIMARY KEY);"+
                "CREATE TABLE mailmessage(id BIGINT AUTO_INCREMENT PRIMARY KEY,fromPlayerId BIGINT NOT NULL DEFAULT -1,"+
                "toPlayerId BIGINT NOT NULL,msgBody VARCHAR(256) NOT NULL,status INT NOT NULL DEFAULT 0,"+
                "sendTime INT NOT NULL DEFAULT 0,userData BIGINT NOT NULL DEFAULT 0,readTime INT NOT NULL DEFAULT 0);");
            if(legacy)await Command(db,"INSERT INTO mailmessage(fromPlayerId,toPlayerId,msgBody,status,sendTime,readTime) VALUES"+
                "(-1,910001,'old-unread',0,100,-1),(-1,910001,'old-read',1,100,123),(-1,910001,'old-deleted',2,100,-1)");
            string migration=await File.ReadAllTextAsync(Path.Combine(root.FullName,"sql/migrations/20261026_001_mail.sql"));
            await Command(db,migration);await Command(db,migration);
            await Command(db,Regex.Match(master,@"CREATE TABLE IF NOT EXISTS `mail_purged_source`[\s\S]*?\) ENGINE=[^;]+;").Value);
            await Command(db,Regex.Match(master,@"CREATE TABLE IF NOT EXISTS `player_item`[\s\S]*?\) ENGINE=[^;]+;").Value);
            await Command(db,"INSERT INTO player(id) VALUES(910001),(910002)");
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var entity=GachaMySqlTestEnvironment.AddOnlinePlayer(910001,new Dictionary<int,long>());
            playerAdded = true;
            var session=new IdSession{playerId=910001,accountId=910001,client=channel};entity.uPlayer.s=session;
            var env=new Environment(db,entity,session);
            configs[nameof(Item)]=env.ItemConfigs;
            GM_MailMsgMgr.Instance.Configure(20);
            if (enableRedDot)
            {
                await Command(db, await File.ReadAllTextAsync(Path.Combine(root.FullName, "sql/migrations/20261023_001_reddot.sql")));
                await Command(db, await File.ReadAllTextAsync(Path.Combine(root.FullName, "sql/migrations/20261209_001_playerreddot_instance.sql")));
                redDot.Configure(new RedDotCatalog(new[]
                {
                    new RedDotConfig { id = 1000, name = "邮箱入口", enabled = true },
                    new RedDotConfig { id = 1001, name = "邮件未读", parentId = 1000, clearType = 1, enabled = true }
                }), snapshot => new ResRedDotChanged
                {
                    configVersion = snapshot.ConfigVersion,
                    stateVersion = snapshot.StateVersion,
                    states = snapshot.States.Select(state => new RedDotStateMessage
                        { nodeId = state.NodeId, isActive = state.IsActive }).ToList()
                });
            }
            await test(env);
        }
        finally
        {
            if (enableRedDot) redDot.Configure(previousCatalog, previousNotification);
            MailCleanupService.Instance.Stop();
            if (playerAdded) GM_EntityMgr.Instance.RemovePlayer(910001);
            field.SetValue(DBService.Instance,old);channel.FinishAndReleaseAll();
            if(hadItems)configs[nameof(Item)]=previousItems;else configs.Remove(nameof(Item));
            await Command(admin,$"DROP DATABASE `{name}`");
        }
    }
    private sealed class Environment
    {
        public readonly MySqlConnection Db;
        public readonly GM_PlayerEntity Entity;
        public readonly IdSession Session;
        public long PlayerId=>910001;
        public readonly Dictionary<string,object> ItemConfigs=new()
        { ["1"]=new Item{id=1},["2"]=new Item{id=2},["3"]=new Item{id=3} };
        public Environment(MySqlConnection db,GM_PlayerEntity entity,IdSession session){Db=db;Entity=entity;Session=session;}
        public MailResult Send(string title,bool reward=false,string source=null,MailReward[] rewards=null)=>GM_MailMsgMgr.Instance.Send(
            new MailSendCommand{PlayerId=PlayerId,Title=title,Body="body-"+title,LifetimeSeconds=3600,
                MailType=reward?1:0,SourceType=1,SourceKey=source,
                Rewards=rewards ?? (reward?new[]{new MailReward{ItemId=1,Quantity=5}}:Array.Empty<MailReward>())});
        public System.Threading.Tasks.Task Sql(string sql)=>Command(Db,sql);
        public async Task<long> Scalar(string sql){using var c=new MySqlCommand(sql,Db);return Convert.ToInt64(await c.ExecuteScalarAsync());}
    }
    private static async System.Threading.Tasks.Task Command(MySqlConnection db,string sql){using var c=new MySqlCommand(sql,db);await c.ExecuteNonQueryAsync();}
}
