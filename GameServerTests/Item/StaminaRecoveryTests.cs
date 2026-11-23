using Game.Core.GM_Item;
using Game.Datas.Excels;
using Game.Entries.Modules;

namespace GameServerTests.Inventory;

public sealed class StaminaRecoveryTests
{
    private static readonly StaminaRecoveryConfiguration Configuration = new()
    {
        ItemId = 10027,
        NaturalCap = 60,
        InventoryLimit = 9999,
        RecoverySeconds = 720,
        DailyResetTime = TimeSpan.FromHours(4),
        DailyGrant = 30,
        BusinessUtcOffset = TimeSpan.FromHours(8)
    };

    [Fact]
    public void ServerConfigurationMatchesMigratedClientRules()
    {
        StaminaRecoveryConfiguration configuration =
            ItemModule.BuildStaminaConfiguration(new[]
            {
                new PhysicalPower
                {
                    ID = 1,
                    Vit_Max = 60,
                    Vit_Limit = 9999,
                    RecoverSec = 720,
                    AdvertisingID = 1,
                    Refresh_Time = "4:00",
                    ItemID = 10027,
                    Description = "寻常体力",
                    DailyGrant = 30
                }
            });

        Assert.Equal(10027, configuration.ItemId);
        Assert.Equal(60, configuration.NaturalCap);
        Assert.Equal(9999, configuration.InventoryLimit);
        Assert.Equal(720, configuration.RecoverySeconds);
        Assert.Equal(TimeSpan.FromHours(4), configuration.DailyResetTime);
        Assert.Equal(30, configuration.DailyGrant);
        Assert.Equal(TimeSpan.FromHours(8), configuration.BusinessUtcOffset);
    }

    [Fact]
    public void ServerConfigurationUsesDailyGrantFromPhysicalPower()
    {
        StaminaRecoveryConfiguration configuration =
            ItemModule.BuildStaminaConfiguration(new[]
            {
                new PhysicalPower
                {
                    ID = 1,
                    Vit_Max = 60,
                    Vit_Limit = 9999,
                    RecoverSec = 720,
                    Refresh_Time = "4:00",
                    ItemID = 10027,
                    DailyGrant = 17
                }
            });

        Assert.Equal(17, configuration.DailyGrant);
    }

    [Fact]
    public void FirstSettlementGrantsOnceAndInitializesRecoveryCursor()
    {
        DateTime now = Utc(2026, 11, 19, 2);
        StaminaSettlementResult first = StaminaRecoveryCalculator.Settle(
            Configuration,
            new StaminaSettlementState { Quantity = 20 },
            now);

        Assert.Equal(50, first.Quantity);
        Assert.Equal(30, first.GrantedQuantity);
        Assert.Equal(new DateTime(2026, 11, 19), first.LastDailyGrantDate);
        Assert.Equal(now, first.SettledAtUtc);

        StaminaSettlementResult repeated = StaminaRecoveryCalculator.Settle(
            Configuration,
            new StaminaSettlementState
            {
                Quantity = first.Quantity,
                LastDailyGrantDate = first.LastDailyGrantDate,
                SettledAtUtc = first.SettledAtUtc
            },
            now.AddMinutes(1));

        Assert.Equal(50, repeated.Quantity);
        Assert.Equal(0, repeated.GrantedQuantity);
    }

    [Fact]
    public void RecoveryUsesWholeIntervalsAndPreservesPartialProgress()
    {
        DateTime start = Utc(2026, 11, 19, 5);
        StaminaSettlementResult result = StaminaRecoveryCalculator.Settle(
            Configuration,
            new StaminaSettlementState
            {
                Quantity = 10,
                LastDailyGrantDate = new DateTime(2026, 11, 19),
                SettledAtUtc = start
            },
            start.AddSeconds(720 * 3 + 100));

        Assert.Equal(13, result.Quantity);
        Assert.Equal(3, result.RecoveredQuantity);
        Assert.Equal(start.AddSeconds(720 * 3), result.SettledAtUtc);
    }

    [Fact]
    public void RecoveryStopsAtNaturalCapAndDiscardsBankedTime()
    {
        DateTime start = Utc(2026, 11, 19, 5);
        DateTime now = start.AddDays(1);
        StaminaSettlementResult result = StaminaRecoveryCalculator.Settle(
            Configuration,
            new StaminaSettlementState
            {
                Quantity = 59,
                LastDailyGrantDate = new DateTime(2026, 11, 20),
                SettledAtUtc = start
            },
            now);

        Assert.Equal(60, result.Quantity);
        Assert.Equal(now, result.SettledAtUtc);
    }

    [Fact]
    public void CrossingFourAmChinaTimeRefillsToNaturalCap()
    {
        DateTime beforeReset = Utc(2026, 11, 18, 19, 59);
        DateTime afterReset = Utc(2026, 11, 18, 20, 1);
        StaminaSettlementResult result = StaminaRecoveryCalculator.Settle(
            Configuration,
            new StaminaSettlementState
            {
                Quantity = 12,
                LastDailyGrantDate = new DateTime(2026, 11, 19),
                SettledAtUtc = beforeReset
            },
            afterReset);

        Assert.True(result.DailyResetApplied);
        Assert.Equal(60, result.Quantity);
        Assert.Equal(afterReset, result.SettledAtUtc);
    }

    [Fact]
    public void DailyDecisionUsesChinaCalendarDateAndDoesNotReopenAfterSpending()
    {
        DateTime now = Utc(2026, 11, 18, 16, 1);
        StaminaSettlementResult capped = StaminaRecoveryCalculator.Settle(
            Configuration,
            new StaminaSettlementState { Quantity = 60, SettledAtUtc = now },
            now);
        Assert.Equal(new DateTime(2026, 11, 19), capped.LastDailyGrantDate);
        Assert.Equal(0, capped.GrantedQuantity);

        StaminaSettlementResult spent = StaminaRecoveryCalculator.Settle(
            Configuration,
            new StaminaSettlementState
            {
                Quantity = 50,
                LastDailyGrantDate = capped.LastDailyGrantDate,
                SettledAtUtc = capped.SettledAtUtc
            },
            now.AddMinutes(1));
        Assert.Equal(50, spent.Quantity);
        Assert.Equal(0, spent.GrantedQuantity);
    }

    private static DateTime Utc(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);
}
