using Game.Core.GM_BaseProgress;

namespace Game.Entries.Modules;

internal sealed class BaseProgressModule
{
    internal static BaseProgressModule Instance { get; } = new();
    private BaseProgressModule() { }

    internal void Init() => GM_BaseProgressMgr.Instance.Init();
}
