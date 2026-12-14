using System;

namespace Game.Core.GM_Item
{
    public sealed class StaminaRecoveryConfiguration
    {
        public int ItemId { get; init; }
        public long NaturalCap { get; init; }
        public long InventoryLimit { get; init; }
        public int RecoverySeconds { get; init; }
        public TimeSpan DailyResetTime { get; init; }
        public TimeSpan BusinessUtcOffset { get; init; } = TimeSpan.FromHours(8);
    }

    public sealed class StaminaSettlementState
    {
        public long Quantity { get; init; }
        public DateTime? SettledAtUtc { get; init; }
    }

    public sealed class StaminaSettlementResult
    {
        public long Quantity { get; init; }
        public DateTime SettledAtUtc { get; init; }
        public long RecoveredQuantity { get; init; }
        public bool DailyResetApplied { get; init; }
    }

    public static class StaminaRecoveryCalculator
    {
        public static StaminaSettlementResult Settle(
            StaminaRecoveryConfiguration configuration,
            StaminaSettlementState state,
            DateTime nowUtc) => Settle(configuration, state, nowUtc, advanceFullCursor: true);

        internal static StaminaSettlementResult SettleForSnapshot(
            StaminaRecoveryConfiguration configuration,
            StaminaSettlementState state,
            DateTime nowUtc) => Settle(configuration, state, nowUtc, advanceFullCursor: false);

        private static StaminaSettlementResult Settle(
            StaminaRecoveryConfiguration configuration,
            StaminaSettlementState state,
            DateTime nowUtc,
            bool advanceFullCursor)
        {
            Validate(configuration, state);
            nowUtc = AsUtc(nowUtc);

            long quantity = state.Quantity;
            bool hadSettlementCursor = state.SettledAtUtc.HasValue;
            DateTime settledAt = hadSettlementCursor
                ? AsUtc(state.SettledAtUtc.Value)
                : nowUtc;
            if (settledAt > nowUtc) settledAt = nowUtc;

            DateTime businessNow = nowUtc + configuration.BusinessUtcOffset;
            DateTime businessDate = businessNow.Date;
            DateTime latestResetLocal = businessDate + configuration.DailyResetTime;
            if (businessNow.TimeOfDay < configuration.DailyResetTime)
                latestResetLocal = latestResetLocal.AddDays(-1);
            DateTime latestResetUtc = DateTime.SpecifyKind(
                latestResetLocal - configuration.BusinessUtcOffset,
                DateTimeKind.Utc);

            bool dailyResetApplied =
                !hadSettlementCursor && configuration.RecoverySeconds == 0 ||
                hadSettlementCursor && settledAt < latestResetUtc;
            if (dailyResetApplied)
            {
                quantity = Math.Max(quantity, configuration.NaturalCap);
                settledAt = nowUtc;
            }

            long recovered = 0;
            if (configuration.RecoverySeconds > 0 &&
                quantity < configuration.NaturalCap)
            {
                long intervals = (long)((nowUtc - settledAt).TotalSeconds /
                    configuration.RecoverySeconds);
                if (intervals > 0)
                {
                    recovered = Math.Min(
                        configuration.NaturalCap - quantity,
                        intervals);
                    quantity = checked(quantity + recovered);
                    settledAt = settledAt.AddSeconds(
                        checked(intervals * (long)configuration.RecoverySeconds));
                }
            }

            // A write path advances a full balance's cursor before consuming stock.
            if (advanceFullCursor && quantity >= configuration.NaturalCap)
                settledAt = nowUtc;

            return new StaminaSettlementResult
            {
                Quantity = quantity,
                SettledAtUtc = settledAt,
                RecoveredQuantity = recovered,
                DailyResetApplied = dailyResetApplied
            };
        }

        private static void Validate(
            StaminaRecoveryConfiguration configuration,
            StaminaSettlementState state)
        {
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (configuration.ItemId <= 0 || configuration.NaturalCap <= 0 ||
                configuration.InventoryLimit < configuration.NaturalCap ||
                configuration.RecoverySeconds < 0 ||
                configuration.DailyResetTime < TimeSpan.Zero ||
                configuration.DailyResetTime >= TimeSpan.FromDays(1) ||
                configuration.BusinessUtcOffset <= TimeSpan.FromHours(-24) ||
                configuration.BusinessUtcOffset >= TimeSpan.FromHours(24))
            {
                throw new ArgumentException("Invalid stamina recovery configuration.", nameof(configuration));
            }
            if (state.Quantity < 0 || state.Quantity > configuration.InventoryLimit)
                throw new ArgumentOutOfRangeException(nameof(state), "Invalid stamina quantity.");
        }

        private static DateTime AsUtc(DateTime value) => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }
}
