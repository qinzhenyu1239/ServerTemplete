using System.Collections.Generic;

namespace Game.Core.GM_Config;

internal sealed record ConfigCommand(string Operation = "", string Source = "", string Token = "",
    string Package = null, string Name = "");
internal sealed record ConfigChange(string Id, string Field, string Before, string After);
internal sealed record ConfigPreview(string Name, int Added, int Modified, int Removed, List<ConfigChange> Changes);
internal sealed record Publication(string Operation, string Token, long Version, string BackupPath,
    string[] Names, string Status, string SharedVersion = null);
