using Game.Core.GM_Config;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

internal static class ConfigModule
{
    internal static ResConfigVersion Version(long playerId, string clientVersion)
    {
        if (playerId <= 0) return new();
        var version = GM_ConfigMgr.Instance.Live.SharedVersion;
        return new() { version = version, matched = version != null && version == clientVersion };
    }
}
