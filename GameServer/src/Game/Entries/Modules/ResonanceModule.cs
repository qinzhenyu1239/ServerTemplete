using Game.Core.GM_Config;
using Game.Core.GM_Resonance;
using Game.Datas.Excels;

namespace Game.Entries.Modules;

internal sealed class ResonanceModule
{
    internal static ResonanceModule Instance { get; } = new();
    private ResonanceModule() { }

    internal void Init() => GM_ConfigMgr.Instance.Writable.ResonanceThresholds =
        GM_ResonanceMgr.LoadThresholds(GM_ConfigMgr.Instance.GetAll<ResonanceLv>());
}
