using Framework.Core.Net;
using Framework.Core.Concurrency;
using Game.Core.GM_MailMessage;
using Game.Datas.GMEntities;
using Game.LogicServer;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace Game.Core.EntityMgr 
{
    public class GM_EntityMgr  {
        public static GM_EntityMgr Instance = new GM_EntityMgr();

        // 线程安全;
        private ConcurrentDictionary<long, GM_PlayerEntity> players = new();

        public void Init() {
            this.players = new ConcurrentDictionary<long, GM_PlayerEntity>();
        }

        public bool BindPlayerSession(IdSession session, long accountId, long playerId, int job) =>
            BindPlayerSession(session, accountId, playerId, job, null);

        internal bool BindPlayerSession(IdSession session, long accountId, long playerId, int job, CreatedInventory created) {
            if (session == null || accountId <= 0 || playerId <= 0 ||
                session.accountId != accountId) {
                return false;
            }

            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                if (!CanBind()) return false;
                var prepared = PrepareBinding(session, playerId, created);
                if (prepared.Player.uPlayer.playerInfo.accountId != accountId) return false;
                // No SQL or waiting for a player lock while holding the global session gate.
                lock (SessionMgr.Instance.BindingSync)
                {
                    if (!CanBind()) return false;
                    PublishBinding(playerId, prepared.Player, prepared.Existing);
                    session.playerId = playerId;
                    session.accountIdAndJob = GM_AccountEntityMgr.Instance.PlayerKey(accountId, job);
                    return true;
                }
            }

            bool CanBind() => !Game.Core.GM_ServerAdmin.GM_ServerAdminMgr.Instance.Maintenance &&
                session.accountId == accountId && SessionMgr.Instance.IsCurrentConnection(session) &&
                (session.client == null || session.client.Active);
        }

        public int? ExitCurrentSession(IdSession session, Func<int> exit)
        {
            lock (SessionMgr.Instance.BindingSync)
            {
                GM_PlayerEntity player = Get(session.playerId);
                if (player == null || !ReferenceEquals(player.uPlayer.s, session)) return null;
                return exit();
            }
        }

        public void ClearDisconnectedSession(IdSession session)
        {
            lock (SessionMgr.Instance.BindingSync)
            {
                GM_PlayerEntity player = Get(session.playerId);
                if (player != null && ReferenceEquals(player.uPlayer.s, session)) player.uPlayer.s = null;
            }
        }

        public int AddPlayer(IdSession s, long playerId) => AddPlayer(s, playerId, null);

        internal int AddPlayer(IdSession s, long playerId, CreatedInventory created)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                var prepared = PrepareBinding(s, playerId, created);
                lock (SessionMgr.Instance.BindingSync)
                {
                    var player = PublishBinding(playerId, prepared.Player, prepared.Existing);
                    return player.uRoomGame.playInRoomState == (int)PlayerInRoomState.Playing ? 1 : 0;
                }
            }
        }

        private (GM_PlayerEntity Player, GM_PlayerEntity Existing) PrepareBinding(
            IdSession session, long playerId, CreatedInventory created)
        {
            players.TryGetValue(playerId, out var existing);
            var player = new GM_PlayerEntity();
            player.uPlayer.playerInfo = GM_AccountEntityMgr.Instance.GetPlayerById(playerId);
            player.uPlayer.s = session;
            if (existing != null)
            {
                GM_Item.GM_ItemMgr.Instance.LoadBindingInventory(player);
                CharacterComponent.Reload(player);
                // The legacy backpack reloads lazily under the same player lock.
                return (player, existing);
            }

            foreach (var field in typeof(GM_PlayerEntity).GetFields())
            {
                if (field.FieldType == typeof(PlayerComponent) || field.FieldType == typeof(ItemComponent)) continue;
                if (created?.PlayerId == playerId && field.FieldType == typeof(CharacterComponent))
                    continue;
                var init = field.FieldType.GetMethod("Init", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                init?.Invoke(null, new object[] { player });
            }
            if (created?.PlayerId == playerId) InitializeCreatedPlayer(player, created);
            else GM_Item.GM_ItemMgr.Instance.LoadBindingInventory(player);
            return (player, null);
        }

        private GM_PlayerEntity PublishBinding(long playerId, GM_PlayerEntity prepared, GM_PlayerEntity existing)
        {
            if (existing == null)
            {
                if (!players.TryAdd(playerId, prepared))
                    throw new InvalidOperationException("Player was published outside its operation lock.");
                return prepared;
            }
            ResetForRebind(existing, prepared);
            return existing;
        }

        internal static void ResetForRebind(GM_PlayerEntity player, GM_PlayerEntity prepared)
        {
            // Preserve live world state and the inventory/gem delta baselines for reconnect.
            player.uItem = prepared.uItem;
            player.uCharacter = prepared.uCharacter;
            player.uBackpack = default;
            ChapterComponent.Reset(player);
            player.uAFK = default;
            EquipmentComponent.Reset(player);
            FormationComponent.Reset(player);
            GachaComponent.Reset(player);
            GemComponent.Reset(player);
            player.uGem.bindingRows = prepared.uGem.bindingRows;
            MailComponent.Reset(player);
            ShopComponent.Reset(player);
            SignInComponent.Reset(player);
            TowerComponent.Reset(player);
            player.uSkillUpgrade = null;
            player.uMonsterAtlas = null;
            player.uElementalReactionIds = null;
            player.uTask = null;
            player.uTrapLayout = null;
            player.uPlayer = prepared.uPlayer;
        }

        internal static void InitializeCreatedPlayer(GM_PlayerEntity player, CreatedInventory created)
        {
            try
            {
                GM_Item.GM_ItemMgr.Instance.PopulateItems(player, created.Items);
                player.uGem.instances = created.Gems.ToDictionary(gem => gem.InstanceUid);
                player.uGem.slots = new();
                player.uGem.isLoaded = true;
                player.uCharacter = new() { characterIds = new(), characterStars = new() };
                player.uShop = new() { isLoaded = true, productStates = new() };
                player.uTask = created.TasksChanged ? null : new() { KnownEmpty = true };
                player.uMonsterAtlas = Array.Empty<GM_MonsterAtlas.MonsterAtlasEntry>();
                player.uElementalReactionIds = Array.Empty<int>();
                player.uTrapLayout = new(0, Array.Empty<GM_Trap.TrapPlacement>(), Array.Empty<int>());
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Warn(ex, "Reloading committed components for {0}", created.PlayerId);
                GemComponent.Invalidate(player);
                ItemComponent.Reload(player);
                CharacterComponent.Reload(player);
            }
        }

        public void RemovePlayer(long playerId) {
            GM_PlayerEntity player = null;
            this.players.TryRemove(playerId, out player);

            FieldInfo[] fileds = (typeof(GM_PlayerEntity)).GetFields();
            foreach (var f in fileds)
            {
                if (f.FieldType == typeof(PlayerComponent))
                {
                    continue;
                }

                MethodInfo m = f.FieldType.GetMethod("Exit", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (m != null)
                {
                    m.Invoke(null, new object[] { player });
                }
            }
        }

        public GM_PlayerEntity Get(long playerId) =>
            players.TryGetValue(playerId, out var entity) ? entity : null;
    }
}
