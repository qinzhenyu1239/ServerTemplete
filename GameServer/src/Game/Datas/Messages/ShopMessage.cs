using Framework.Core.Serializer;
using Framework.Core.Utils;
using Game;
using ProtoBuf;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class ShopRewardMessage
    {
        [ProtoMember(1)] public int itemId;
        [ProtoMember(2)] public long quantity;
    }

    [ProtoContract]
    public sealed class ShopItemBalanceMessage
    {
        [ProtoMember(1)] public int itemId;
        [ProtoMember(2)] public long quantity;
    }

    [ProtoContract]
    public sealed class ShopProductMessage
    {
        [ProtoMember(1)] public int productId;
        [ProtoMember(2)] public int shopType;
        [ProtoMember(3)] public string productName;
        [ProtoMember(4)] public string productPicture;
        [ProtoMember(5)] public string productDesc;
        [ProtoMember(6)] public int payType;
        [ProtoMember(7)] public int costItemId;
        [ProtoMember(8)] public long originalCost;
        [ProtoMember(9)] public long actualCost;
        [ProtoMember(10)] public int discountBasisPoints;
        [ProtoMember(11)] public int availability;
        [ProtoMember(12)] public string availabilityText;
        [ProtoMember(13)] public int periodLimit;
        [ProtoMember(14)] public long periodPurchased;
        [ProtoMember(15)] public int lifetimeLimit;
        [ProtoMember(16)] public long lifetimePurchased;
        [ProtoMember(17)] public long remainingCount;
        [ProtoMember(18)] public long availableAtUnix;
        [ProtoMember(19)] public long nextRefreshUnix;
        [ProtoMember(20)] public List<ShopRewardMessage> rewards = new();
        [ProtoMember(21)] public int refreshType;
    }

    [ProtoContract]
    public sealed class ShopSectionMessage
    {
        [ProtoMember(1)] public int shopType;
        [ProtoMember(2)] public int showCurrencyItemId;
        [ProtoMember(3)] public long currencyQuantity;
        [ProtoMember(4)] public List<ShopProductMessage> products = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetShopListReq)]
    public sealed class ReqGetShopList : Message
    {
        [ProtoMember(1)] public int shopType;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetShopListRes)]
    public sealed class ResGetShopList : Message
    {
        [ProtoMember(1, IsRequired = true)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public long serverTimeUnix;
        [ProtoMember(4)] public List<ShopSectionMessage> shops = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePurchaseShopProductReq)]
    public sealed class ReqPurchaseShopProduct : Message
    {
        [ProtoMember(1, IsRequired = true)] public int productId;
        [ProtoMember(2, IsRequired = true)] public int purchaseCount;
        [ProtoMember(3)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePurchaseShopProductRes)]
    public sealed class ResPurchaseShopProduct : Message
    {
        [ProtoMember(1, IsRequired = true)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public long purchaseId;
        [ProtoMember(5)] public ShopProductMessage product;
        [ProtoMember(6)] public List<ShopRewardMessage> rewards = new();
        [ProtoMember(7)] public List<ShopItemBalanceMessage> itemBalances = new();
    }
}
