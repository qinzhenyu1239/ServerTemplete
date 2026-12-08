using System.Collections.Generic;
using System.IO;
using Framework.Core.Serializer;
using Game.Core.GM_GuideProgress;
using Game.Datas.Messages;

namespace GameServerTests;

public sealed class GuideProgressTests
{
    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(27, true)]
    [InlineData(28, false)]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public void ValidatesCurrentGuideStepsAndSkipMarker(int step, bool expected) =>
        Assert.Equal(expected, GM_GuideProgressMgr.IsValidStep(step));

    [Fact]
    public void RoundTripsWriteAndAuthenticationProgress()
    {
        const string operation = "0123456789abcdef0123456789abcdef";
        var request = RoundTrip(new ReqSaveGuideProgress { operationId = operation, lastCompletedStep = 11 });
        Assert.Equal(operation, request.operationId);
        Assert.Equal(11, request.lastCompletedStep);

        var response = RoundTrip(new ResSaveGuideProgress
        {
            status = 1, operationId = operation, lastCompletedStep = 27
        });
        Assert.Equal(operation, response.operationId);
        Assert.Equal(27, response.lastCompletedStep);

        Assert.Equal(32, RoundTrip(new ResGameAuthenticate
        {
            status = 1, lastCompletedGuideStep = 32
        }).lastCompletedGuideStep);
        using var previousAuthResponse = new MemoryStream(new byte[] { 8, 1 });
        Assert.True(GoogleProtocolCodec.TryDeserialize(
            typeof(ResGameAuthenticate), previousAuthResponse, out var oldResponse, out var error), error);
        Assert.Equal(-1, Assert.IsType<ResGameAuthenticate>(oldResponse).lastCompletedGuideStep);
    }

    private static T RoundTrip<T>(T value) where T : Message
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(value, stream, out var error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out var decoded, out error), error);
        return Assert.IsType<T>(decoded);
    }
}
