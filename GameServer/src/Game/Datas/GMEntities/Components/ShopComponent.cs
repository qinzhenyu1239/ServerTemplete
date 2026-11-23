using Game.Core.GM_Shop;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using System.Collections.Generic;

public struct ShopComponent
{
    public bool isLoaded;
    public Dictionary<int, Player_shop_product_state> productStates;

    public static void Init(GM_PlayerEntity entity) => Invalidate(entity);
    public static void Reset(GM_PlayerEntity entity) => Invalidate(entity);

    public static void Invalidate(GM_PlayerEntity entity)
    {
        entity.uShop.isLoaded = false;
        entity.uShop.productStates = new Dictionary<int, Player_shop_product_state>();
    }

    public static void EnsureLoaded(GM_PlayerEntity entity)
    {
        if (!entity.uShop.isLoaded) GM_ShopMgr.Instance.ReloadShopComponent(entity);
    }
}
