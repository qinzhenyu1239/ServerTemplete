using System.Configuration;

namespace Framework.Core.RateLimiting
{
    internal static class RateLimitSettings
    {
        internal static bool Enabled { get; } =
            !bool.TryParse(ConfigurationManager.AppSettings["RateLimitingEnabled"], out bool enabled) || enabled;
    }
}
