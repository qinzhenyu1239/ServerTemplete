using Game.Datas.Excels;
using Game.Entries.Modules;

namespace GameServerTests.Equipment;

public sealed class EquipmentDecomposeConfigurationTests
{
    [Fact]
    public void BuildDecomposeDefinitions_ParsesAndMergesRewards()
    {
        var rows = new[]
        {
            new Item { id = 2001, type = 6, Decompose = "10010,1|10010,2|10011,4" },
            new Item { id = 10010, type = 2 },
            new Item { id = 10011, type = 2 }
        };

        var definitions = EquipmentModule.BuildDecomposeDefinitions(rows);

        Assert.Equal(3, definitions[2001].Rewards[10010]);
        Assert.Equal(4, definitions[2001].Rewards[10011]);
    }

    [Theory]
    [InlineData("10010")]
    [InlineData("10010,0")]
    [InlineData("99999,1")]
    public void BuildDecomposeDefinitions_RejectsMalformedOrUnknownRewards(string value)
    {
        var rows = new[]
        {
            new Item { id = 2001, type = 6, Decompose = value },
            new Item { id = 10010, type = 2 }
        };

        Assert.Throws<InvalidOperationException>(() =>
            EquipmentModule.BuildDecomposeDefinitions(rows));
    }
}
