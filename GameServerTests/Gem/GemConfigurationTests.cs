using Game.Core.GM_Gem;
using Game.Datas.Excels;
using Game.Entries.Modules;

namespace GameServerTests.Gem;

[Collection("Gem manager")]
public sealed class GemConfigurationTests
{
    [Fact]
    public void DeployedGemConfiguration_LoadsSuccessfully()
    {
        string previousDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = AppContext.BaseDirectory;
            GemModule.Instance.Init();
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
        }
    }

    [Fact]
    public void Configure_RejectsDuplicateAffixIds()
    {
        Item[] items = { GemItem(3001, 1, 1) };
        GemID[] affixes =
        {
            Affix(1, 1, 1, "1,10,0"),
            Affix(1, 1, 1, "5,1,0")
        };

        Assert.Throws<GemConfigurationException>(() =>
            GM_GemMgr.Instance.Configure(items, affixes));
    }

    [Fact]
    public void Configure_RejectsGemTemplateWithoutAffixPool()
    {
        Assert.Throws<GemConfigurationException>(() =>
            GM_GemMgr.Instance.Configure(
                new[] { GemItem(3001, 1, 1) },
                new[] { Affix(1, 2, 1, "1,10,0") }));
    }

    private static Item GemItem(int id, int equipType, int rarity) => new()
    {
        id = id,
        type = 7,
        EquipTypeNum = equipType,
        rarity = rarity
    };

    private static GemID Affix(int id, int equipType, int rarity, string rateValue) => new()
    {
        ID = id,
        Desc = equipType.ToString(),
        Rarity = rarity,
        Type = rateValue.Split(',')[0],
        RateValue = rateValue
    };
}

[CollectionDefinition("Gem manager", DisableParallelization = true)]
public sealed class GemManagerCollection;
