using Framework.Core.Serializer;
using Framework.Core.Utils;
using Game;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class ShopProductState
    {
        [WireField(1)] public int productId;
        [WireField(2)] public long actualCost;
        [WireField(3)] public int discountBasisPoints;
        [WireField(4)] public int availability;
        [WireField(5)] public string availabilityText;
        [WireField(6)] public long periodPurchased;
        [WireField(7)] public long lifetimePurchased;
        [WireField(8)] public long? remainingCount; // Absent means unlimited. Zero means sold out.
        [WireField(9)] public long availableAtUnix;
        [WireField(10)] public long nextRefreshUnix;
    }

    [WireMessage]
    public sealed class ShopRewardMessage
    {
        [WireField(1)] public int itemId;
        [WireField(2)] public long quantity;
    }

    [WireMessage]
    public sealed class ShopItemBalanceMessage
    {
        [WireField(1)] public int itemId;
        [WireField(2)] public long quantity;
    }

    [WireMessage]
    public sealed class ShopProductMessage
    {
        [WireField(1)] public int productId;
        [WireField(2)] public int shopType;
        [WireField(3)] public string productName;
        [WireField(4)] public string productPicture;
        [WireField(5)] public string productDesc;
        [WireField(6)] public int payType;
        [WireField(7)] public int costItemId;
        [WireField(8)] public long originalCost;
        [WireField(9)] public long actualCost;
        [WireField(10)] public int discountBasisPoints;
        [WireField(11)] public int availability;
        [WireField(12)] public string availabilityText;
        [WireField(13)] public int periodLimit;
        [WireField(14)] public long periodPurchased;
        [WireField(15)] public int lifetimeLimit;
        [WireField(16)] public long lifetimePurchased;
        [WireField(17)] public long remainingCount;
        [WireField(18)] public long availableAtUnix;
        [WireField(19)] public long nextRefreshUnix;
        [WireField(20)] public List<ShopRewardMessage> rewards = new();
        [WireField(21)] public int refreshType;
    }

    [WireMessage]
    public sealed class ShopSectionMessage
    {
        [WireField(5)] public List<ShopProductState> states = new();
        [WireField(1)] public int shopType;
        [WireField(2)] public int showCurrencyItemId;
        [WireField(3)] public long currencyQuantity;
        [WireField(4)] public List<ShopProductMessage> products = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetShopListReq)]
    public sealed class ReqGetShopList : Message
    {
        [WireField(2)] public bool compact;
        [WireField(1)] public int shopType;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetShopListRes)]
    public sealed class ResGetShopList : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long serverTimeUnix;
        [WireField(4)] public List<ShopSectionMessage> shops = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePurchaseShopProductReq)]
    public sealed class ReqPurchaseShopProduct : Message
    {
        [WireField(1)] public int productId;
        [WireField(2)] public int purchaseCount;
        [WireField(3)] public string operationId;
        [WireField(10)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePurchaseShopProductRes)]
    public sealed class ResPurchaseShopProduct : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public long purchaseId;
        [WireField(5)] public ShopProductMessage product;
        [WireField(6)] public List<ShopRewardMessage> rewards = new();
        [WireField(7)] public List<ShopItemBalanceMessage> itemBalances = new();
        [WireField(10)] public ResGetPlayerItems inventory;
    }
}
