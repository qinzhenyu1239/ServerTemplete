using System.Reflection;
using Framework.Core.Serializer;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_BaseProgress;
using Game.Core.GM_PlayerProfile;
using Game.Core.GM_Shop;
using Game.Core.GM_Tower;
using Game.Datas.DBEntities;
using Game.Datas.Messages;
using Game.Datas.Excels;
using Game.Entries.Modules;
using GameServerTests.Gacha;

public sealed class ShopConfigurationTests
{
    private static readonly HashSet<int> ItemIds = new() { 1001, 1002, 1003 };

    [Fact]
    public void ShopListReadsSectionCurrencyAndOnlyChecksTowerForVisibleGates()
    {
        const long playerId = 936901;
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var connection = typeof(DBService).GetField("connGameDataStr", privateInstance)!;
        var configuration = typeof(GM_TowerMgr).GetProperty("configuration", privateInstance)!;
        object previousConnection = connection.GetValue(DBService.Instance);
        object previousTower = configuration.GetValue(GM_TowerMgr.Instance);
        DateTime now = DateTime.UtcNow;
        var season = new TowerSeasonDefinition
        {
            SeasonId = 2, OpenLevel = 5, StartUtc = now.AddDays(-1), EndUtc = now.AddDays(1)
        };
        GM_EntityMgr.Instance.Init();
        var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId,
            new Dictionary<int, long> { [1001] = 11, [1002] = 22, [1003] = 33 });
        online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 5 };
        online.uShop.isLoaded = true;
        online.uShop.productStates = new Dictionary<int, Player_shop_product_state>();
        online.uTower.isLoaded = true;
        online.uTower.seasonId = 1;
        var oldProgress = new TowerProgressSnapshot { SeasonId = 1, HighestFloor = 99 };
        online.uTower.progress = oldProgress;
        var regular = new ShopProductDefinition
        {
            ProductId = 2, ShopType = 1, Sort = 2, ShowCurrencyItemId = 1002, CostItemId = 1003,
            OpenUtc = now.AddHours(-2), PayType = 3, RefreshType = 1
        };
        var first = new ShopProductDefinition
        {
            ProductId = 3, ShopType = 1, Sort = 1, ShowCurrencyItemId = 1001,
            OpenUtc = now.AddHours(-2), PayType = 1, RefreshType = 1
        };
        ShopProductDefinition Gate(int seasonId) => new()
        {
            ProductId = 4, ShopType = ShopPurchaseRules.TowerShopType, TowerSeasonId = seasonId,
            TaskType = 1, TaskValue = 7, PayType = 1, RefreshType = 1, OpenUtc = now.AddHours(-2)
        };

        try
        {
            GM_BaseProgressMgr.Instance.Init();
            connection.SetValue(DBService.Instance, null);
            configuration.SetValue(GM_TowerMgr.Instance, new TowerConfiguration { Seasons = new[] { season } });
            ShopSnapshotResult list = GM_ShopMgr.Instance.GetSnapshot(playerId, new[] { regular, first, Gate(1) });
            Assert.Equal(ShopStatus.Success, list.Status);
            Assert.Equal(new[] { first.ProductId, regular.ProductId }, list.Products.Select(p => p.Definition.ProductId));
            Assert.Equal(1001, list.DisplayCurrencyByShopType[1]);
            Assert.Equal(11, Assert.Single(list.ItemBalances).Value);
            Assert.Same(oldProgress, online.uTower.progress);

            var expired = new ShopProductDefinition
            {
                ProductId = 5, ShopType = 1, Sort = 0, ShowCurrencyItemId = 1002,
                OpenUtc = now.AddHours(-2), CloseUtc = now.AddHours(-1)
            };
            var catalog = new ShopCatalog(new[] { Gate(1), regular, expired, first });
            Assert.Equal(new[] { 5, 3, 2, 4 }, catalog.Select(0).Select(p => p.ProductId));
            Assert.Empty(catalog.Select(2));
            foreach (int type in new[] { 0, 1 })
            {
                var snapshot = GM_ShopMgr.Instance.GetSnapshot(playerId, catalog, type);
                Assert.Equal(ShopStatus.Success, snapshot.Status);
                var full = Assert.Single(ShopModule.MapSections(snapshot, false));
                var compact = Assert.Single(ShopModule.MapSections(snapshot, true));
                Assert.Equal(1001, full.showCurrencyItemId);
                Assert.Equal(11, compact.currencyQuantity);
                Assert.Equal(new[] { 3, 2 }, full.products.Select(p => p.productId));
                Assert.Equal(new[] { 3, 2 }, compact.states.Select(p => p.productId));
                Assert.Empty(compact.products);
                Assert.Empty(full.states);
            }

            online.uTower.seasonId = season.SeasonId;
            online.uTower.progress = new TowerProgressSnapshot { SeasonId = season.SeasonId, HighestFloor = 7 };
            var profile = GM_PlayerProfileMgr.Instance.GetBasicInfo(playerId);
            Assert.Equal(7, profile.Info.TowerHighestFloor);
            Assert.Equal(season.SeasonId, profile.Info.TowerSeasonId);
            Assert.Equal(ShopAvailability.Available,
                Assert.Single(GM_ShopMgr.Instance.GetSnapshot(playerId, new[] { Gate(2) }).Products).Availability);

            online.uPlayer.playerInfo.baseLevel = 4;
            Assert.Equal(0, GM_PlayerProfileMgr.Instance.GetBasicInfo(playerId).Info.TowerHighestFloor);
            Assert.Equal(ShopAvailability.Locked,
                Assert.Single(GM_ShopMgr.Instance.GetSnapshot(playerId, new[] { Gate(2) }).Products).Availability);
        }
        finally
        {
            configuration.SetValue(GM_TowerMgr.Instance, previousTower);
            connection.SetValue(DBService.Instance, previousConnection);
            GM_EntityMgr.Instance.RemovePlayer(playerId);
        }
    }

    [Theory]
    [InlineData(1, "2026-11-22T16:00:00Z", "2026-11-23T16:00:00Z")]
    [InlineData(2, "2026-11-22T16:00:00Z", "2026-11-29T16:00:00Z")]
    public void BeijingRefresh_UsesMidnightBoundary(int refreshType, string expectedStart, string expectedNext)
    {
        ShopProductDefinition product = Product(refreshType, DateTime.Parse("2026-01-01T00:00:00Z"));

        ShopPeriod period = ShopPeriodCalculator.GetPeriod(product, DateTime.Parse("2026-11-23T07:30:00Z"));

        Assert.Equal(DateTime.Parse(expectedStart).ToUniversalTime(), period.StartUtc);
        Assert.Equal(DateTime.Parse(expectedNext).ToUniversalTime(), period.NextUtc);
    }

    [Fact]
    public void CustomRefresh_IsAnchoredAtOpenTime()
    {
        ShopProductDefinition product = Product(3, DateTime.Parse("2026-11-01T02:30:00Z"), 3);

        ShopPeriod period = ShopPeriodCalculator.GetPeriod(product, DateTime.Parse("2026-11-08T02:29:59Z"));

        Assert.Equal(DateTime.Parse("2026-11-07T02:30:00Z").ToUniversalTime(), period.StartUtc);
        Assert.Equal(DateTime.Parse("2026-11-10T02:30:00Z").ToUniversalTime(), period.NextUtc);
    }

    [Fact]
    public void ProductResponse_PreservesRefreshTypeThroughGoogleCodec()
    {
        ShopProductMessage product = ShopModule.MapProduct(new ShopProductSnapshot
        {
            Definition = Product(2, DateTime.Parse("2026-01-01T00:00:00Z")),
            NextRefreshUtc = DateTime.Parse("2026-11-29T16:00:00Z")
        });
        Assert.Equal(2, product.refreshType);

        var response = new ResGetShopList
        {
            shops = new List<ShopSectionMessage>
            {
                new() { shopType = 1, products = new List<ShopProductMessage> { product } }
            }
        };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(response, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(
            typeof(ResGetShopList), stream, out var decoded, out error), error);
        Assert.Equal(2, Assert.Single(Assert.Single(
            Assert.IsType<ResGetShopList>(decoded).shops).products).refreshType);
    }

    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(3, 10001, 10000)]
    [InlineData(3, 10000, 9999)]
    [InlineData(3, 1, 1)]
    public void Price_IsFreeOrRoundedUp(int payType, long numerator, long expected)
    {
        Shop row = ValidRow();
        row.PayType = payType;
        row.original_cost_quantity = numerator;
        row.discount_basis_points = 9999;
        row.cost_item_id = payType == 1 ? 0 : 1001;

        ShopProductDefinition product = ShopModule.BuildDefinition(row, ItemIds);

        Assert.Equal(expected, product.ActualCost);
    }

    [Fact]
    public void BuildDefinition_RejectsUnsupportedUnlockType()
    {
        Shop row = ValidRow();
        row.Task_Type = 2;

        Assert.Throws<InvalidOperationException>(() => ShopModule.BuildDefinition(row, ItemIds));
    }

    [Fact]
    public void BuildDefinition_RejectsUnknownRewardItem()
    {
        Shop row = ValidRow();
        row.Item = "9999,1";

        Assert.Throws<InvalidOperationException>(() => ShopModule.BuildDefinition(row, ItemIds));
    }

    [Fact]
    public void BuildDefinition_RejectsInconsistentRefreshInterval()
    {
        Shop row = ValidRow();
        row.RefreshTime = 2;

        Assert.Throws<InvalidOperationException>(() => ShopModule.BuildDefinition(row, ItemIds));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(99, true)]
    [InlineData(100, false)]
    public void PurchaseCount_UsesBatchBoundaries(int purchaseCount, bool expected) =>
        Assert.Equal(expected, ShopModule.IsValidPurchaseCount(purchaseCount));

    [Fact]
    public void BuildDefinition_RejectsRewardThatCannotBePurchasedInMaximumBatch()
    {
        Shop row = ValidRow();
        row.Item = $"1002,{long.MaxValue / ShopPurchaseRules.MaxPurchaseCount + 1}";

        Assert.Throws<InvalidOperationException>(() => ShopModule.BuildDefinition(row, ItemIds));
    }

    [Fact]
    public void DeployedShopCsv_IsValid()
    {
        ShopModule.Instance.Init();
    }

    [Theory]
    [InlineData("2026-11-30T20:59:59Z", true, false)]
    [InlineData("2026-11-30T21:00:00Z", false, true)]
    [InlineData("2026-12-31T21:00:00Z", false, false)]
    public void TowerProducts_FollowTheActiveSeason(string utc, bool seasonOne, bool seasonTwo)
    {
        var configuration = new TowerConfiguration
        {
            Seasons = new[]
            {
                new TowerSeasonDefinition { SeasonId = 1, StartUtc = DateTime.UnixEpoch, EndUtc = ParseUtc("2026-11-30T21:00:00Z") },
                new TowerSeasonDefinition { SeasonId = 2, StartUtc = ParseUtc("2026-11-30T21:00:00Z"), EndUtc = ParseUtc("2026-12-31T21:00:00Z") }
            }
        };
        int? activeSeason = configuration.GetCurrentSeason(ParseUtc(utc))?.SeasonId;
        Shop row = ValidRow();
        row.ShopType = 3;
        row.Season = "1";
        Assert.Equal(seasonOne, ShopModule.BuildDefinition(row, ItemIds).IsInSeason(activeSeason));

        row.Season = "2";
        Assert.Equal(seasonTwo, ShopModule.BuildDefinition(row, ItemIds).IsInSeason(activeSeason));

        row.Season = "";
        Assert.False(ShopModule.BuildDefinition(row, ItemIds).IsInSeason(activeSeason));
        Assert.True(ShopModule.BuildDefinition(ValidRow(), ItemIds).IsInSeason(activeSeason));
    }

    private static DateTime ParseUtc(string value) => DateTimeOffset.Parse(value).UtcDateTime;

    private static ShopProductDefinition Product(int refreshType, DateTime openUtc, int refreshDays = 1) => new()
    {
        ProductId = 1,
        RefreshType = refreshType,
        RefreshDays = refreshDays,
        OpenUtc = openUtc.ToUniversalTime()
    };

    private static Shop ValidRow() => new()
    {
        ID = 1,
        ShopType = 1,
        PayType = 1,
        Task_Type = 0,
        SecondShop = 1,
        RefreshTime = 1,
        discount_basis_points = 10000,
        original_cost_quantity = 0,
        is_limit = 1,
        limit_count = 1,
        lifetime_limit_count = 10,
        open_time = "2026-01-01 00:00:00",
        close_time = "2027-01-01 00:00:00",
        show_currency_id = 1001,
        cost_item_id = 0,
        Item = "1002,1"
    };
}
