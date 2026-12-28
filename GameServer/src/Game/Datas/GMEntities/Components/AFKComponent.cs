using Game.Core.GM_AFK;

namespace Game.Datas.GMEntities;

public struct AFKComponent
{
    // Only committed state is cached. The elapsed time is computed for each view.
    internal AFKState State;
}
