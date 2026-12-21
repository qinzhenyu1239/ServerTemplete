using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;
namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class MailAttachmentMessage
    {
        [WireField(1)] public int sortOrder;
        [WireField(2)] public int itemId;
        [WireField(3)] public long quantity;
    }
    [WireMessage]
    public sealed class MailEntryMessage
    {
        [WireField(1)] public long id;
        [WireField(2)] public int mailType;
        [WireField(3)] public string title;
        [WireField(4)] public string body;
        [WireField(5)] public long sendTime;
        [WireField(6)] public long expireTime;
        [WireField(7)] public long readTime;
        [WireField(8)] public long claimTime;
        [WireField(9)] public List<MailAttachmentMessage> attachments = new List<MailAttachmentMessage>();
    }
    // Server push only. Request ID is zero. Fetch the current summary or visible list.
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailChangedRes)]
    public sealed class ResMailChanged : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailSummaryReq)]
    public sealed class ReqMailSummary : Message {    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailSummaryRes)]
    public sealed class ResMailSummary : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long mailboxVersion;
        [WireField(4)] public long serverTime;
        [WireField(5)] public int count;
        [WireField(6)] public int unreadCount;
        [WireField(7)] public int capacity;
        [WireField(8)] public List<MailEntryMessage> items = new List<MailEntryMessage>();
        [WireField(9)] public MailEntryMessage detail;
        [WireField(10)] public List<PlayerItemMessage> itemQuantities = new List<PlayerItemMessage>();
        [WireField(11)] public long mailId;
        [WireField(12)] public bool hasMore;
        [WireField(13)] public int nextOffset;
        [WireField(14)] public bool hasUnreadRedDot;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailListReq)]
    public sealed class ReqMailList : Message {
        [WireField(1)] public int offset;
        [WireField(2)] public int pageSize = 50;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailListRes)]
    public sealed class ResMailList : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long mailboxVersion;
        [WireField(4)] public long serverTime;
        [WireField(5)] public int count;
        [WireField(6)] public int unreadCount;
        [WireField(7)] public int capacity;
        [WireField(8)] public List<MailEntryMessage> items = new List<MailEntryMessage>();
        [WireField(9)] public MailEntryMessage detail;
        [WireField(10)] public List<PlayerItemMessage> itemQuantities = new List<PlayerItemMessage>();
        [WireField(11)] public long mailId;
        [WireField(12)] public bool hasMore;
        [WireField(13)] public int nextOffset;
        [WireField(14)] public bool hasUnreadRedDot;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailReadReq)]
    public sealed class ReqMailRead : Message {
        [WireField(1)] public long mailId;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailReadRes)]
    public sealed class ResMailRead : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long mailboxVersion;
        [WireField(4)] public long serverTime;
        [WireField(5)] public int count;
        [WireField(6)] public int unreadCount;
        [WireField(7)] public int capacity;
        [WireField(8)] public List<MailEntryMessage> items = new List<MailEntryMessage>();
        [WireField(9)] public MailEntryMessage detail;
        [WireField(10)] public List<PlayerItemMessage> itemQuantities = new List<PlayerItemMessage>();
        [WireField(11)] public long mailId;
        [WireField(12)] public bool hasMore;
        [WireField(13)] public int nextOffset;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailClaimReq)]
    public sealed class ReqMailClaim : Message {
        [WireField(1)] public long mailId;
        [WireField(14)] public long inventoryVersion;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailClaimRes)]
    public sealed class ResMailClaim : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long mailboxVersion;
        [WireField(4)] public long serverTime;
        [WireField(5)] public int count;
        [WireField(6)] public int unreadCount;
        [WireField(7)] public int capacity;
        [WireField(8)] public List<MailEntryMessage> items = new List<MailEntryMessage>();
        [WireField(9)] public MailEntryMessage detail;
        [WireField(10)] public List<PlayerItemMessage> itemQuantities = new List<PlayerItemMessage>();
        [WireField(11)] public long mailId;
        [WireField(12)] public bool hasMore;
        [WireField(13)] public int nextOffset;
        [WireField(14)] public ResGetPlayerItems inventory;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailClaimAllReq)]
    public sealed class ReqMailClaimAll : Message {
        [WireField(14)] public long inventoryVersion;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailClaimAllRes)]
    public sealed class ResMailClaimAll : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long mailboxVersion;
        [WireField(4)] public long serverTime;
        [WireField(5)] public int count;
        [WireField(6)] public int unreadCount;
        [WireField(7)] public int capacity;
        [WireField(8)] public List<MailEntryMessage> items = new List<MailEntryMessage>();
        [WireField(9)] public MailEntryMessage detail;
        [WireField(10)] public List<PlayerItemMessage> itemQuantities = new List<PlayerItemMessage>();
        [WireField(11)] public long mailId;
        [WireField(12)] public bool hasMore;
        [WireField(13)] public int nextOffset;
        [WireField(14)] public ResGetPlayerItems inventory;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailDeleteReq)]
    public sealed class ReqMailDelete : Message {
        [WireField(1)] public long mailId;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailDeleteRes)]
    public sealed class ResMailDelete : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long mailboxVersion;
        [WireField(4)] public long serverTime;
        [WireField(5)] public int count;
        [WireField(6)] public int unreadCount;
        [WireField(7)] public int capacity;
        [WireField(8)] public List<MailEntryMessage> items = new List<MailEntryMessage>();
        [WireField(9)] public MailEntryMessage detail;
        [WireField(10)] public List<PlayerItemMessage> itemQuantities = new List<PlayerItemMessage>();
        [WireField(11)] public long mailId;
        [WireField(12)] public bool hasMore;
        [WireField(13)] public int nextOffset;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailDeleteReadReq)]
    public sealed class ReqMailDeleteRead : Message {    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMailDeleteReadRes)]
    public sealed class ResMailDeleteRead : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long mailboxVersion;
        [WireField(4)] public long serverTime;
        [WireField(5)] public int count;
        [WireField(6)] public int unreadCount;
        [WireField(7)] public int capacity;
        [WireField(8)] public List<MailEntryMessage> items = new List<MailEntryMessage>();
        [WireField(9)] public MailEntryMessage detail;
        [WireField(10)] public List<PlayerItemMessage> itemQuantities = new List<PlayerItemMessage>();
        [WireField(11)] public long mailId;
        [WireField(12)] public bool hasMore;
        [WireField(13)] public int nextOffset;
    }
}
