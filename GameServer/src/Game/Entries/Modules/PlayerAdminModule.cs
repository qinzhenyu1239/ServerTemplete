using System;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Framework.Core.Net;
using Game.Core.GM_PlayerAdmin;
using Game.Core.GM_ServerAdmin;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

internal sealed class PlayerAdminModule
{
    public static PlayerAdminModule Instance { get; } = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly GM_PlayerAdminMgr manager = new();

    public Task<string> SearchPlayer(ReqAdminSearchPlayer r) =>
        r == null || r.mode is not (1 or 2 or 4) ? Invalid() : Query(nameof(SearchPlayer), r.serverId, r.mode, r.keyword, r.page,
            r.timestamp, r.nonce, r.signature, () => manager.SearchPlayer(r.mode, r.keyword, r.page));

    public Task<string> GetPlayerBasicInfo(ReqAdminGetPlayerBasicInfo r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerBasicInfo), r.serverId, r.playerId, "", 1,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerBasicInfo(r.playerId));

    public Task<string> GetPlayerSkills(ReqAdminGetPlayerSkills r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerSkills), r.serverId, r.playerId, "", r.page,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerSkills(r.playerId, r.page));

    public Task<string> GetPlayerTraps(ReqAdminGetPlayerTraps r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerTraps), r.serverId, r.playerId, "", r.page,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerTraps(r.playerId, r.page));

    public Task<string> GetPlayerEquipment(ReqAdminGetPlayerEquipment r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerEquipment), r.serverId, r.playerId, "", 1,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerEquipment(r.playerId));

    public Task<string> GetPlayerTower(ReqAdminGetPlayerTower r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerTower), r.serverId, r.playerId, "", r.page,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerTower(r.playerId, r.page));

    public Task<string> GetPlayerTowerTransitions(ReqAdminGetPlayerTowerTransitions r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerTowerTransitions), r.serverId, r.playerId, "", r.page,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerTowerTransitions(r.playerId, r.page));

    public Task<string> GetPlayerTalents(ReqAdminGetPlayerTalents r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerTalents), r.serverId, r.playerId, "", r.page,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerTalents(r.playerId, r.page));

    public Task<string> GetPlayerAtlas(ReqAdminGetPlayerAtlas r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerAtlas), r.serverId, r.playerId, r.filter.ToString(System.Globalization.CultureInfo.InvariantCulture), r.page,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerAtlas(r.playerId, r.filter, r.page));

    public Task<string> GetPlayerResources(ReqAdminGetPlayerResources r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerResources), r.serverId, r.playerId, r.filters, r.page,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerResources(r.playerId, ResourceFilter.Parse(r.filters, false), r.page));

    public Task<string> GetPlayerIncome(ReqAdminGetPlayerIncome r) =>
        r == null ? Invalid() : Query(nameof(GetPlayerIncome), r.serverId, r.playerId, r.filters, r.page,
            r.timestamp, r.nonce, r.signature, () => manager.GetPlayerIncome(r.playerId, ResourceFilter.Parse(r.filters, true), r.page));

    private static Task<string> Invalid() => Task.FromResult(Error("invalid"));
    private static string Error(string error) => JsonSerializer.Serialize(new { error });

    private static async Task<string> Query(string action, int serverId, long id, string argument, int page,
        long timestamp, string nonce, string signature, Func<object> read)
    {
        if (id <= 0 || page is < 1 or > 1000000 || argument == null || argument.Length > (action is nameof(GetPlayerResources) or nameof(GetPlayerIncome) ? 1024 : 128))
            return Error("invalid");
        var payload = FormattableString.Invariant($"{serverId}\n{id}\n{Convert.ToBase64String(Encoding.UTF8.GetBytes(argument))}\n{page}");
        if (!HttpAdminAuth.Instance.Verify(action, payload, timestamp, nonce, signature))
            return Error("unauthorized");
        if (GM_ServerAdminMgr.Instance.Current?.ServerId != serverId) return Error("wrongServer");
        if (action == nameof(SearchPlayer) && (string.IsNullOrWhiteSpace(argument) ||
            (id <= 2 && (!long.TryParse(argument, out long number) || number <= 0))) ||
            action == nameof(GetPlayerAtlas) && argument is not ("0" or "1" or "2"))
            return Error("invalid");
        try
        {
            var data = await Task.Run(read);
            return data == null ? Error("notFound") : JsonSerializer.Serialize(new { serverId, data }, Json);
        }
        catch (InvalidResourceFilterException) { return Error("invalid"); }
        catch (Exception ex)
        {
            NLog.LogManager.GetCurrentClassLogger().Error(ex, "Player query failed {Action}", action);
            return Error("unavailable");
        }
    }
}
