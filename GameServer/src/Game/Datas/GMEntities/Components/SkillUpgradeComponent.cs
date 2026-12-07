using System.Collections.Generic;

namespace Game.Datas.GMEntities;

public sealed class SkillUpgradeComponent
{
    internal Dictionary<int, int> Levels { get; }

    internal SkillUpgradeComponent(Dictionary<int, int> levels) => Levels = levels;
}
