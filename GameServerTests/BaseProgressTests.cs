using Framework.Core.Serializer;
using Game.Core.GM_BaseProgress;
using Game.Datas.Messages;

namespace GameServerTests;

public sealed class BaseProgressTests
{
    [Fact]
    public void ExperienceUsesRoleLvThresholdsAndCapsAtMaxLevel()
    {
        var progression = GM_BaseProgressMgr.Instance;
        progression.Init();
        Assert.Equal(new BaseProgress(2, 0, 70, 30), progression.Calculate(1, 29, 1));
        Assert.Equal(new BaseProgress(3, 1, 200, 30), progression.Calculate(1, 0, 101));
        Assert.Equal(new BaseProgress(30, 0, 0, 30), progression.Calculate(29, 49999, 50000));
        Assert.Equal(new BaseProgress(30, 0, 0, 30), progression.Calculate(30, 0, long.MaxValue));
    }

    [Fact]
    public void ExistingProfileProtocolCarriesBaseProgress()
    {
        var source = new ResGetPlayerBasicInfo { baseLevel = 5, baseExp = 12, baseExpToNextLevel = 700, baseMaxLevel = 30 };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(source, stream, out var error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResGetPlayerBasicInfo), stream, out var decoded, out error), error);
        var profile = Assert.IsType<ResGetPlayerBasicInfo>(decoded);
        Assert.Equal(source.baseLevel, profile.baseLevel);
        Assert.Equal(source.baseExp, profile.baseExp);
        Assert.Equal(source.baseExpToNextLevel, profile.baseExpToNextLevel);
        Assert.Equal(source.baseMaxLevel, profile.baseMaxLevel);
    }
}
