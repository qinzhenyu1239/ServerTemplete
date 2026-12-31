using System.Text.Json;
using Framework.Core.Serializer;
using Game;
using Game.Core.GM_Config;
using Game.Core.GM_SignIn;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace GameServerTests.SignIn;

public sealed class SignInConfigurationTests
{
    [Theory]
    [InlineData(2025, 1, 1)]
    [InlineData(2025, 2, 2)]
    [InlineData(2024, 2, 3)]
    [InlineData(2025, 3, 4)]
    [InlineData(2025, 12, 13)]
    public void TemplateMonth_MapsCalendarMonthAndLeapFebruary(
        int year, int month, int expected) =>
        Assert.Equal(expected, GM_SignInMgr.GetTemplateMonth(year, month));

    [Theory]
    [InlineData("2026-11-26T15:59:59Z", 2026, 11, 26)]
    [InlineData("2026-11-26T16:00:00Z", 2026, 11, 27)]
    [InlineData("2026-12-31T16:00:00Z", 2027, 1, 1)]
    public void BusinessDate_UsesUtcPlusEight(
        string utc, int year, int month, int day)
    {
        DateTime actual = GM_SignInMgr.ToBusinessDate(
            DateTime.Parse(utc).ToUniversalTime());

        Assert.Equal(new DateTime(year, month, day), actual);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10092)]
    public void MakeUpResponse_RoundTripsMissingItemId(int missingItemId)
    {
        var response = new ResMakeUpSignIn { missingItemId = missingItemId };
        Assert.Equal(missingItemId, RoundTrip(response).missingItemId);
    }

    [Fact]
    public void GoogleCodec_RoundTripsAuthenticationAndSignInState()
    {
        var authentication = new ResGameAuthenticate
        {
            status = (int)Respones.OK,
            accountId = 42,
            autoSignedNow = true,
            signInBusinessDate = "2026-11-27"
        };
        ResGameAuthenticate decodedAuthentication = RoundTrip(authentication);
        Assert.True(decodedAuthentication.autoSignedNow);
        Assert.Equal("2026-11-27", decodedAuthentication.signInBusinessDate);

        var response = new ResGetSignInState
        {
            status = (int)Respones.OK,
            state = new SignInStateMessage
            {
                businessDate = "2026-11-27",
                year = 2026,
                month = 11,
                signedDays = new List<int> { 1, 27 },
                lifetimeTotalDays = 7,
                milestones = new List<SignInMilestoneMessage>
                {
                    new()
                    {
                        configId = 1,
                        totalDays = 7,
                        claimStatus = 0,
                        unlockedAtUnix = 1_795_728_000
                    }
                }
            }
        };

        ResGetSignInState decoded = RoundTrip(response);
        Assert.Equal(new[] { 1, 27 }, decoded.state.signedDays);
        Assert.Equal(7, decoded.state.lifetimeTotalDays);
        Assert.Equal(0, Assert.Single(decoded.state.milestones).claimStatus);
    }

    [Fact]
    public void DeployedSignInCsvs_AreValid()
    {
        SignInModule.Instance.Init();
    }

    [Fact]
    public void TotalSignIn_AcceptsCustomDaysAndMilestoneCount()
    {
        var snapshot = BuildSignInConfig(3, 10, 30, 365);

        Assert.Equal(new[] { 3, 10, 30, 365 }, snapshot.SignMilestones.Values
            .OrderBy(milestone => milestone.ConfigId).Select(milestone => milestone.TotalDays));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(30)]
    public void TotalSignIn_RejectsNonPositiveOrDuplicateDays(int day)
    {
        Assert.Throws<InvalidOperationException>(() => BuildSignInConfig(30, day));
    }

    private static ConfigSnapshot BuildSignInConfig(params int[] days)
    {
        var package = SharedPackage.FromDisk();
        var rows = days.Select((day, index) => new
        {
            ID = (index + 1).ToString(), TotalDay = day.ToString(),
            Reward = "10092,10", PermanentId = "1", BgImage = "test"
        }).ToDictionary(row => row.ID);
        var files = new Dictionary<string, byte[]>(package.Files)
        {
            ["totalsignin.json"] = JsonSerializer.SerializeToUtf8Bytes(rows)
        };
        return GM_ConfigMgr.Instance.Build(SignInModule.Instance.Init, null, publish: false, beforeCommit: null,
            package: ConfigPublicationTests.Repackage(package, files));
    }

    private static T RoundTrip<T>(T value) where T : Message
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(value, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out Message decoded, out error), error);
        return Assert.IsType<T>(decoded);
    }
}
