using System;

namespace Game.Core.GM_Shop
{
    public readonly struct ShopPeriod
    {
        public ShopPeriod(DateTime startUtc, DateTime nextUtc) { StartUtc = startUtc; NextUtc = nextUtc; }
        public DateTime StartUtc { get; }
        public DateTime NextUtc { get; }
    }

    public static class ShopPeriodCalculator
    {
        public static readonly TimeZoneInfo ChinaTimeZone = ResolveChinaTimeZone();

        public static ShopPeriod GetPeriod(ShopProductDefinition product, DateTime nowUtc)
        {
            nowUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
            if (product.RefreshType == 3)
            {
                TimeSpan interval = TimeSpan.FromDays(product.RefreshDays);
                long index = Math.Max(0L, (long)Math.Floor((nowUtc - product.OpenUtc).TotalSeconds / interval.TotalSeconds));
                DateTime start = product.OpenUtc.AddTicks(checked(interval.Ticks * index));
                return new ShopPeriod(start, start.Add(interval));
            }

            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, ChinaTimeZone);
            DateTime startLocal = local.Date;
            if (product.RefreshType == 2)
            {
                int days = ((int)local.DayOfWeek + 6) % 7;
                startLocal = startLocal.AddDays(-days);
            }
            DateTime nextLocal = startLocal.AddDays(product.RefreshType == 1 ? 1 : 7);
            return new ShopPeriod(
                TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified), ChinaTimeZone),
                TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(nextLocal, DateTimeKind.Unspecified), ChinaTimeZone));
        }

        private static TimeZoneInfo ResolveChinaTimeZone()
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("China Standard Time"); }
            catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai"); }
        }
    }
}
