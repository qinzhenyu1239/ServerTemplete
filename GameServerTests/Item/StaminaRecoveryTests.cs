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
        BusinessUtcOffset = TimeSpan.FromHours(8)
    };

    [Fact]
    public void ServerConfigurationMatchesMigratedClientRules()
    {
        IReadOnlyList<StaminaRecoveryConfiguration> configurations =
            ItemModule.BuildStaminaConfigurations(new[]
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
                    Description = "寻常体力"
                },
                new PhysicalPower
                {
                    ID = 2,
                    Vit_Max = 3,
                    Vit_Limit = 9999,
                    RecoverSec = 0,
                    AdvertisingID = 0,
                    Refresh_Time = "4:00",
                    ItemID = 10093,
                    Description = "扫荡券"
                }
            });

        StaminaRecoveryConfiguration stamina = configurations[0];
        Assert.Equal(10027, stamina.ItemId);
        Assert.Equal(60, stamina.NaturalCap);
        Assert.Equal(9999, stamina.InventoryLimit);
        Assert.Equal(720, stamina.RecoverySeconds);
        Assert.Equal(TimeSpan.FromHours(4), stamina.DailyResetTime);
        Assert.Equal(TimeSpan.FromHours(8), stamina.BusinessUtcOffset);

        StaminaRecoveryConfiguration sweepTicket = configurations[1];
        Assert.Equal(10093, sweepTicket.ItemId);
        Assert.Equal(3, sweepTicket.NaturalCap);
        Assert.Equal(9999, sweepTicket.InventoryLimit);
        Assert.Equal(0, sweepTicket.RecoverySeconds);
    }

    [Fact]
    public void FirstSettlementInitializesRecoveryCursorWithoutChangingQuantity()
    {
        DateTime now = Utc(2026, 11, 19, 2);
        StaminaSettlementResult first = StaminaRecoveryCalculator.Settle(
            Configuration,
            new StaminaSettlementState { Quantity = 20 },
            now);

        Assert.Equal(20, first.Quantity);
        Assert.Equal(now, first.SettledAtUtc);

        StaminaSettlementResult repeated = StaminaRecoveryCalculator.Settle(
            Configuration,
            new StaminaSettlementState
            {
                Quantity = first.Quantity,
                SettledAtUtc = first.SettledAtUtc
            },
            now.AddMinutes(1));

        Assert.Equal(20, repeated.Quantity);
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
                SettledAtUtc = beforeReset
            },
            afterReset);

        Assert.True(result.DailyResetApplied);
        Assert.Equal(60, result.Quantity);
        Assert.Equal(afterReset, result.SettledAtUtc);
    }

    [Fact]
    public void DailyOnlyResourceStartsFullAndDoesNotRecoverDuringTheDay()
    {
        var configuration = new StaminaRecoveryConfiguration
        {
            ItemId = 10093,
            NaturalCap = 3,
            InventoryLimit = 9999,
            RecoverySeconds = 0,
            DailyResetTime = TimeSpan.FromHours(4),
            BusinessUtcOffset = TimeSpan.FromHours(8)
        };
        DateTime firstLogin = Utc(2026, 11, 19, 5);
        StaminaSettlementResult initial = StaminaRecoveryCalculator.Settle(
            configuration,
            new StaminaSettlementState { Quantity = 0 },
            firstLogin);

        Assert.True(initial.DailyResetApplied);
        Assert.Equal(3, initial.Quantity);

        StaminaSettlementResult sameDay = StaminaRecoveryCalculator.Settle(
            configuration,
            new StaminaSettlementState
            {
                Quantity = 1,
                SettledAtUtc = initial.SettledAtUtc
            },
            firstLogin.AddHours(6));

        Assert.False(sameDay.DailyResetApplied);
        Assert.Equal(1, sameDay.Quantity);
        Assert.Equal(0, sameDay.RecoveredQuantity);
    }

    [Fact]
    public void DailyOnlyResourceRefillsToThreeWithoutDiscardingOverflow()
    {
        var configuration = new StaminaRecoveryConfiguration
        {
            ItemId = 10093,
            NaturalCap = 3,
            InventoryLimit = 9999,
            RecoverySeconds = 0,
            DailyResetTime = TimeSpan.FromHours(4),
            BusinessUtcOffset = TimeSpan.FromHours(8)
        };
        DateTime beforeReset = Utc(2026, 11, 18, 19, 59);
        DateTime afterReset = Utc(2026, 11, 18, 20, 1);

        StaminaSettlementResult belowCap = StaminaRecoveryCalculator.Settle(
            configuration,
            new StaminaSettlementState
            {
                Quantity = 1,
                SettledAtUtc = beforeReset
            },
            afterReset);
        StaminaSettlementResult aboveCap = StaminaRecoveryCalculator.Settle(
            configuration,
            new StaminaSettlementState
            {
                Quantity = 8,
                SettledAtUtc = beforeReset
            },
            afterReset);

        Assert.Equal(3, belowCap.Quantity);
        Assert.Equal(8, aboveCap.Quantity);
    }

    [Fact]
    public void FullSnapshotKeepsCursorUntilResetWhileSpendingStartsRecoveryAtDeduction()
    {
        DateTime fullSince = Utc(2026, 11, 19, 5);
        DateTime spendAt = fullSince.AddHours(2);
        var full = new StaminaSettlementState { Quantity = 60, SettledAtUtc = fullSince };

        StaminaSettlementResult read = StaminaRecoveryCalculator.SettleForSnapshot(Configuration, full, spendAt);
        Assert.Equal(fullSince, read.SettledAtUtc);

        StaminaSettlementResult spend = StaminaRecoveryCalculator.Settle(Configuration, full, spendAt);
        var spent = new StaminaSettlementState { Quantity = 59, SettledAtUtc = spend.SettledAtUtc };
        Assert.Equal(59, StaminaRecoveryCalculator.SettleForSnapshot(Configuration, spent, spendAt.AddSeconds(719)).Quantity);
        Assert.Equal(60, StaminaRecoveryCalculator.SettleForSnapshot(Configuration, spent, spendAt.AddSeconds(720)).Quantity);

        DateTime resetAt = Utc(2026, 11, 19, 20);
        StaminaSettlementResult reset = StaminaRecoveryCalculator.SettleForSnapshot(Configuration, full, resetAt);
        Assert.True(reset.DailyResetApplied);
        Assert.Equal(resetAt, reset.SettledAtUtc);
    }

    private static DateTime Utc(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);
}
