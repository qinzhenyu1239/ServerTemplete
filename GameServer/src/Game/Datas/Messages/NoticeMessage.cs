using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages;

[WireMessage]
public sealed class NoticeBlock
{
    [WireField(1)] public string type;
    [WireField(2)] public string text;
    [WireField(3)] public string key;
}

[WireMessage]
public sealed class NoticeItem
{
    [WireField(1)] public long id;
    [WireField(2)] public long publishNo;
    [WireField(3)] public int type;
    [WireField(4)] public string tabTitle;
    [WireField(5)] public string iconKey;
    [WireField(6)] public string title;
    [WireField(7)] public List<NoticeBlock> blocks = new();
    [WireField(8)] public int sortOrder;
    [WireField(9)] public string scopeLabel;
    [WireField(10)] public long startMs;
    [WireField(11)] public long endMs;
    [WireField(12)] public bool popupOnEnter;
    [WireField(13)] public bool popupOnline;
    [WireField(14)] public long activatedAtMs;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eNoticeListReq)]
public sealed class ReqNoticeList : Message
{
    [WireField(1)] public long version;
    [WireField(2)] public string cursor;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eNoticeListRes)]
public sealed class ResNoticeList : Message
{
    [WireField(1)] public int code;
    [WireField(2)] public long version;
    [WireField(3)] public long serverTimeMs;
    [WireField(4)] public List<NoticeItem> items = new();
    [WireField(5)] public string nextCursor;
}

// Only sent to connections which requested the list. Request ID is zero.
[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eNoticeChangedRes)]
public sealed class ResNoticeChanged : Message
{
    [WireField(1)] public long version;
}
