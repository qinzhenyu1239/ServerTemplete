using System;
using System.Collections.Generic;
using System.Configuration;
using System.Security.Cryptography;
using System.Text;

namespace Framework.Core.Net
{
    internal sealed class HttpAdminAuth
    {
        private const int WindowSeconds = 60;
        private readonly byte[] key;
        private readonly TimeProvider clock;
        private readonly Dictionary<string, long> nonces = new(StringComparer.Ordinal);

        // All admin routes in this process share one replay window.
        public static HttpAdminAuth Instance { get; } =
            new(ConfigurationManager.AppSettings["GameAdminHttpSecret"], TimeProvider.System);

        internal HttpAdminAuth(string secret, TimeProvider clock)
        {
            this.clock = clock;
            key = Encoding.UTF8.GetBytes(secret ?? "");
            if (key.Length < 32)
                NLog.LogManager.GetCurrentClassLogger().Warn("Server management disabled: configure GameAdminHttpSecret (32+ bytes).");
        }

        public bool Verify(string action, string payload, long timestamp, string nonce, string signature)
        {
            long now = clock.GetUtcNow().ToUnixTimeSeconds();
            if (key.Length < 32 || timestamp < now - WindowSeconds || timestamp > now + WindowSeconds ||
                !Guid.TryParseExact(nonce, "N", out _) || signature == null) return false;

            string signed = FormattableString.Invariant($"{action}\n{payload}\n{timestamp}\n{nonce}");
            Span<byte> received = stackalloc byte[32];
            if (!Convert.TryFromBase64String(signature, received, out int count) || count != received.Length ||
                !CryptographicOperations.FixedTimeEquals(received, HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(signed))))
                return false;

            lock (nonces)
            {
                foreach (var entry in nonces)
                    if (entry.Value < now) nonces.Remove(entry.Key);
                return nonces.TryAdd(nonce, timestamp + WindowSeconds);
            }
        }
    }
}
