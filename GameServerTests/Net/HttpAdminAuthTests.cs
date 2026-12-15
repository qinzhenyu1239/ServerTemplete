using System.Security.Cryptography;
using System.Text;
using Framework.Core.Net;

namespace GameServerTests.Net;

public sealed class HttpAdminAuthTests
{
    private const string Secret = "test-only-secret-for-admin-auth-1234";
    private const string Nonce = "0123456789abcdef0123456789abcdef";
    private const long Now = 1900000000;
    private const string Get = "GetServerStatus";
    private const string Set = "SetServerStatus";
    private const string Change = "5\n2\n5Lu05oqk\n1900001000";

    private sealed class Clock : TimeProvider
    {
        public long Seconds = Now;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(Seconds);
    }

    private static string Sign(string action, string payload, long time, string nonce = Nonce) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret),
            Encoding.UTF8.GetBytes(FormattableString.Invariant($"{action}\n{payload}\n{time}\n{nonce}"))));

    [Fact]
    public void RejectsTamperingWithoutConsumingNonce()
    {
        var auth = new HttpAdminAuth(Secret, new Clock());
        var signature = Sign(Get, "5", Now);
        Assert.False(auth.Verify(Set, "5", Now, Nonce, signature));
        Assert.False(auth.Verify(Get, "6", Now, Nonce, signature));
        Assert.False(auth.Verify(Get, "5", Now, Nonce, "bad signature"));
        Assert.False(auth.Verify(Get, "5", Now, "bad nonce", Sign(Get, "5", Now, "bad nonce")));
        Assert.True(auth.Verify(Get, "5", Now, Nonce, signature));
        Assert.False(auth.Verify(Set, Change, Now, Nonce, Sign(Set, Change, Now)));
    }

    [Theory]
    [InlineData(-61, false)]
    [InlineData(-60, true)]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public void EnforcesTimestampWindow(int offset, bool accepted)
    {
        var auth = new HttpAdminAuth(Secret, new Clock());
        long time = Now + offset;
        Assert.Equal(accepted, auth.Verify(Get, "5", time, Nonce, Sign(Get, "5", time)));
    }

    [Fact]
    public void ConcurrentRequestsAcceptOnlyOneAndExpiredEntriesAreRemoved()
    {
        var clock = new Clock();
        var auth = new HttpAdminAuth(Secret, clock);
        var signature = Sign(Set, Change, Now);
        int count = 0;
        Parallel.For(0, 32, _ =>
        {
            if (auth.Verify(Set, Change, Now, Nonce, signature)) Interlocked.Increment(ref count);
        });
        Assert.Equal(1, count);
        clock.Seconds += 60;
        Assert.False(auth.Verify(Set, Change, Now, Nonce, signature));
        clock.Seconds++;
        Assert.True(auth.Verify(Set, Change, clock.Seconds, Nonce, Sign(Set, Change, clock.Seconds)));
    }
}
