using Game.Core.GM_Config;
using System.Linq;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_Trap;
using Game.Datas.Excels;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

public sealed class TrapModule
{
    public static TrapModule Instance { get; } = new();
    private readonly BusinessRequestRateLimiter saveLayoutLimiter = new();
    private readonly BusinessRequestRateLimiter unlockCellLimiter = new();
    private readonly BusinessRequestRateLimiter changeLimiter = new();

    public void Init()
    {
        var traps = GM_ConfigMgr.Instance.GetAll<Trap>();
        GM_TrapMgr.Instance.Configure(new TrapConfiguration(traps));
        GM_TrapLayoutMgr.Instance.Configure(new TrapLayoutConfiguration(GM_ConfigMgr.Instance.GetAll<TrapGrid>(),
            GM_ConfigMgr.Instance.GetAll<LevelRole>(), traps, id => GM_ConfigMgr.Instance.Get<Item>(id) != null));
    }

    public ResGetTrapLayout GetLayout(IdSession session, long playerId)
    {
        var result = IsCurrentSession(session, playerId) ? GM_TrapLayoutMgr.Instance.Get(playerId) : new(TrapLayoutStatus.Unauthorized);
        return new() { status = (int)result.Status, layout = MapLayout(result.Layout) };
    }

    public ResSaveTrapLayout SaveLayout(IdSession session, ReqSaveTrapLayout request, long playerId)
    {
        if (!IsCurrentSession(session, playerId)) return new() { status = (int)TrapLayoutStatus.Unauthorized };
        if (request == null) return new() { status = (int)TrapLayoutStatus.Invalid };
        if (!saveLayoutLimiter.TryAcquire(session, playerId))
            return new() { status = (int)Respones.RequestRateLimited };
        var rows = request.placements;
        var placements = rows != null && rows.Count <= TrapLayoutConfiguration.CellLimit &&
            rows.All(row => row?.cellIds != null && row.cellIds.Count <= TrapLayoutConfiguration.CellLimit)
            ? rows.Select(row => new TrapPlacement(row.trapId, row.cellIds.ToArray())).ToArray() : null;
        var result = GM_TrapLayoutMgr.Instance.Save(playerId, request.expectedVersion, placements);
        return new() { status = (int)result.Status, layout = MapLayout(result.Layout) };
    }

    public ResUnlockTrapCell UnlockCell(IdSession session, ReqUnlockTrapCell request, long playerId)
    {
        var response = new ResUnlockTrapCell { operationId = request?.operationId, cellId = request?.cellId ?? 0 };
        if (!IsCurrentSession(session, playerId)) response.status = (int)TrapLayoutStatus.Unauthorized;
        else if (request == null || request.cellId <= 0) response.status = (int)TrapLayoutStatus.Invalid;
        else if (!unlockCellLimiter.TryAcquire(session, playerId)) response.status = (int)Respones.RequestRateLimited;
        else
        {
            var result = GM_TrapLayoutMgr.Instance.UnlockCell(playerId, request.cellId, request.operationId);
            response.status = (int)result.Status;
            response.changed = result.Changed;
            if (result.Status == TrapLayoutStatus.Success)
                response.inventory = ItemModule.OptionalUpdate(playerId, request.inventoryVersion);
            if (response.inventory == null && result.Items != null)
                response.items.AddRange(result.Items.Select(Map));
        }
        return response;
    }

    private static TrapLayoutMessage MapLayout(TrapLayoutSnapshot layout) => layout == null ? null : new()
    {
        version = layout.Version, openCells = layout.OpenCells, powerLimit = layout.PowerLimit,
        unlockedCellIds = layout.UnlockedCellIds.ToList(),
        placements = layout.Placements.Select(row => new TrapPlacementMessage { trapId = row.TrapId, cellIds = row.CellIds.ToList() }).ToList()
    };

    public ResGetTraps Get(IdSession session, long playerId, bool compact = false)
    {
        if (!IsCurrentSession(session, playerId)) return new() { status = (int)TrapStatus.Unauthorized };
        var result = GM_TrapMgr.Instance.Query(playerId);
        return MapTraps(result, compact);
    }

    internal static ResGetTraps MapTraps(TrapQueryResult result, bool compact)
    {
        var response = new ResGetTraps { status = (int)result.Status };
        if (result.Traps == null) return response;
        if (compact)
            response.states.AddRange(result.Traps.GroupBy(row => (row.Level, row.ChapterMet))
                .Select(group => new TrapProgressState
                {
                    level = group.Key.Level, chapterMet = group.Key.ChapterMet,
                    trapIds = group.Select(row => row.TrapId).ToList()
                }));
        else response.traps.AddRange(result.Traps.Select(Map));
        return response;
    }

    public ResChangeTrap Change(IdSession session, ReqChangeTrap request, long playerId)
    {
        var response = new ResChangeTrap { operationId = request?.operationId };
        if (!IsCurrentSession(session, playerId)) { response.status = (int)TrapStatus.Unauthorized; return response; }
        if (request == null || request.operationType is not ((int)TrapOperation.Unlock or (int)TrapOperation.Upgrade))
        {
            response.status = (int)TrapStatus.Invalid;
            return response;
        }

        if (!changeLimiter.TryAcquire(session, playerId))
            return new() { status = (int)Respones.RequestRateLimited, operationId = request.operationId };
        var result = GM_TrapMgr.Instance.Change(new TrapCommand(playerId, request.trapId, request.expectedLevel,
            (TrapOperation)request.operationType, request.operationId));
        response.status = (int)result.Status;
        if (result.Trap != null) response.trap = Map(result.Trap);
        response.missingItemId = result.MissingItemId;
        if (result.Status == TrapStatus.Success)
            response.inventory = ItemModule.OptionalUpdate(playerId, request.inventoryVersion);
        if (response.inventory == null && result.Items != null) response.items.AddRange(result.Items.Select(Map));
        return response;
    }

    private static bool IsCurrentSession(IdSession session, long playerId) => playerId > 0 && session?.playerId == playerId &&
        ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);

    private static TrapStateMessage Map(TrapState row) => new()
    {
        trapId = row.TrapId, level = row.Level, maxLevel = row.MaxLevel, chapterType = row.ChapterType,
        stageId = row.StageId, chapterMet = row.ChapterMet, costs = row.Costs.Select(Map).ToList()
    };

    private static TrapItemMessage Map(TrapItem row) => new() { itemId = row.ItemId, quantity = row.Quantity };
}
