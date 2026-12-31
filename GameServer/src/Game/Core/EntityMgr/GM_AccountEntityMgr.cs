using Game.Core.GM_Config;
using Framework.Core.Concurrency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.GM_Auth;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using Game.Utils;
using SqlSugar;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Core.EntityMgr
{
    internal readonly record struct PlayerBinding(Player Player, CreatedInventory Created = null);
    internal sealed record CreatedInventory(long PlayerId, List<Player_item> Items, IReadOnlyList<GemInstanceSnapshot> Gems,
        bool TasksChanged = false);

    /// <summary>
    /// Owns account-stage entities and replaces the former BaseCacheSerivce
    /// account/player/login-bonus caches with one coherent object graph.
    /// </summary>
    public sealed partial class GM_AccountEntityMgr
    {
        public static GM_AccountEntityMgr Instance { get; } = new GM_AccountEntityMgr();

        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private ConcurrentDictionary<long, GM_AccountEntity> accounts;
        private ConcurrentDictionary<string, long> accountIdsByUsername;
        private ConcurrentDictionary<string, long> accountIdsByGuestKey;
        private ConcurrentDictionary<long, long> accountIdsByPlayerId;
        private readonly object creationLocksSync = new();
        private readonly Dictionary<string, CreationLock> creationLocks =
            new(StringComparer.Ordinal);

        private sealed class CreationLock
        {
            public readonly SemaphoreSlim Semaphore = new(1, 1);
            public int ReferenceCount;
        }

        private GM_AccountEntityMgr() => Init();

        public void Init()
        {
            accounts = new ConcurrentDictionary<long, GM_AccountEntity>();
            accountIdsByUsername = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            accountIdsByGuestKey = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
            accountIdsByPlayerId = new ConcurrentDictionary<long, long>();
        }

        public GM_AccountEntity Get(long accountId)
        {
            if (accountId <= 0) return null;
            if (accounts.TryGetValue(accountId, out GM_AccountEntity entity) &&
                entity.uAccount.accountInfo != null)
            {
                return entity;
            }

            Account account = LoadAccountById(accountId);
            return account == null ? null : AttachAccount(account);
        }

        public Account GetAccountById(long accountId) => Get(accountId)?.uAccount.accountInfo;

        public Account GetAccountByUsername(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;
            if (accountIdsByUsername.TryGetValue(username, out long accountId))
            {
                return GetAccountById(accountId);
            }

            Account account = LoadAccountByUsername(username);
            return account == null ? null : AttachAccount(account).uAccount.accountInfo;
        }

        public async Task<Account> GetAccountByUsernameAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;
            if (accountIdsByUsername.TryGetValue(username, out long accountId))
            {
                return GetAccountById(accountId);
            }

            Account account = await LoadAccountByUsernameAsync(username);
            return account == null ? null : AttachAccount(account).uAccount.accountInfo;
        }

        public async Task<Account> GetOrCreateAccountAsync(string username, string password, int channel)
        {
            Account account = await GetAccountByUsernameAsync(username);
            if (account != null) return account;

            string lockKey = "account:" + username.ToUpperInvariant();
            CreationLock creationLock = RetainCreationLock(lockKey);
            await creationLock.Semaphore.WaitAsync();
            try
            {
                account = await GetAccountByUsernameAsync(username);
                if (account != null) return account;

                account = await CreateAccountAsync(new AccountRegistrationCommand
                {
                    Username = username,
                    Password = password,
                    Channel = channel
                });
                if (account != null) return account;

                // A database unique key remains the final cross-process guard. If another
                // login-server instance won the insert race, attach the committed row.
                return await GetAccountByUsernameAsync(username);
            }
            finally
            {
                creationLock.Semaphore.Release();
                ReleaseCreationLock(lockKey, creationLock);
            }
        }

        public Account GetAccountByGuestKey(string guestKey)
        {
            if (string.IsNullOrWhiteSpace(guestKey)) return null;
            if (accountIdsByGuestKey.TryGetValue(guestKey, out long accountId))
            {
                return GetAccountById(accountId);
            }

            Account account = LoadAccountByGuestKey(guestKey);
            return account == null ? null : AttachAccount(account).uAccount.accountInfo;
        }

        public Account GetOrCreateGuest(string guestKey, int channel)
        {
            Account existing = GetAccountByGuestKey(guestKey);
            if (existing != null) return existing;

            string lockKey = "guest:" + guestKey;
            CreationLock creationLock = RetainCreationLock(lockKey);
            creationLock.Semaphore.Wait();
            try
            {
                existing = GetAccountByGuestKey(guestKey);
                if (existing != null) return existing;

                Account account = BuildGuestAccount(guestKey, channel);
                if (InsertAccount(account) != 1) return null;
                return AttachAccount(account).uAccount.accountInfo;
            }
            catch (Exception exception)
            {
                logger.Error(exception, $"Create guest account failed: guestKey[{guestKey}]");
                return null;
            }
            finally
            {
                creationLock.Semaphore.Release();
                ReleaseCreationLock(lockKey, creationLock);
            }
        }

        private CreationLock RetainCreationLock(string key)
        {
            lock (creationLocksSync)
            {
                if (!creationLocks.TryGetValue(key, out CreationLock creationLock))
                {
                    creationLock = new CreationLock();
                    creationLocks.Add(key, creationLock);
                }

                creationLock.ReferenceCount++;
                return creationLock;
            }
        }

        private void ReleaseCreationLock(string key, CreationLock creationLock)
        {
            lock (creationLocksSync)
            {
                creationLock.ReferenceCount--;
                if (creationLock.ReferenceCount == 0 &&
                    creationLocks.TryGetValue(key, out CreationLock current) &&
                    ReferenceEquals(current, creationLock))
                {
                    creationLocks.Remove(key);
                    creationLock.Semaphore.Dispose();
                }
            }
        }

        public Account CreateAccount(AccountRegistrationCommand command)
        {
            try
            {
                Account account = BuildAccount(command);
                if (InsertAccount(account) != 1) return null;
                return AttachAccount(account).uAccount.accountInfo;
            }
            catch (Exception exception)
            {
                logger.Error(exception, $"Create account failed: username[{command?.Username}]");
                return null;
            }
        }

        public async Task<Account> CreateAccountAsync(AccountRegistrationCommand command)
        {
            try
            {
                Account account = BuildAccount(command);
                if (await InsertAccountAsync(account) != 1) return null;
                return AttachAccount(account).uAccount.accountInfo;
            }
            catch (Exception exception)
            {
                logger.Error(exception, $"Create account failed: username[{command?.Username}]");
                return null;
            }
        }

        public Account UpgradeGuestAccount(GuestAccountUpgradeCommand command)
        {
            Account account = GetAccountById(command.AccountId);
            if (account == null || account.is_guest != 1) return null;

            GM_AccountEntity entity = accounts[command.AccountId];
            lock (entity.syncRoot)
            {
                string oldGuestKey = account.guest_key;
                string passwordHash = UtilsHelper.Md5(command.Password);
                try
                {
                    if (UpdateGuestAccountInDatabase(
                            command.AccountId,
                            command.Username,
                            passwordHash,
                            command.Nickname) != 1)
                    {
                        return null;
                    }
                }
                catch (Exception exception)
                {
                    logger.Error(exception, $"Upgrade guest account failed: accountId[{command.AccountId}]");
                    return null;
                }

                account.is_guest = 0;
                account.guest_key = string.Empty;
                account.uname = command.Username;
                account.upwd = passwordHash;
                account.unick = command.Nickname;
                if (!string.IsNullOrEmpty(oldGuestKey)) accountIdsByGuestKey.TryRemove(oldGuestKey, out _);
                accountIdsByUsername[command.Username] = command.AccountId;
                return account;
            }
        }

        public bool VerifyPassword(Account account, string password)
        {
            return account != null && !string.IsNullOrEmpty(password) &&
                   string.Equals(account.upwd, UtilsHelper.Md5(password), StringComparison.Ordinal);
        }

        public Player GetPlayerById(long playerId)
        {
            if (playerId <= 0) return null;
            if (accountIdsByPlayerId.TryGetValue(playerId, out long accountId) &&
                accounts.TryGetValue(accountId, out GM_AccountEntity entity) &&
                entity.uPlayer.playerInfo?.id == playerId)
            {
                return entity.uPlayer.playerInfo;
            }

            Player player = LoadPlayerById(playerId);
            return player == null ? null : AttachPlayer(player);
        }

        /// <summary>
        /// Cache-first batch player lookup. Only cache misses touch the database,
        /// and loaded rows are attached back to the shared player cache.
        /// </summary>
        public Dictionary<long, Player> GetPlayersByIds(IEnumerable<long> playerIds) =>
            GetPlayersByIds(playerIds, static player => player);

        // Call outside any player lock. Snapshot one player at a time, releasing the lock before batch I/O.
        internal Dictionary<long, T> GetPlayersByIds<T>(IEnumerable<long> playerIds, Func<Player, T> select)
        {
            var ids = (playerIds ?? Enumerable.Empty<long>())
                .Where(id => id > 0)
                .Distinct()
                .ToArray();
            var result = new Dictionary<long, T>(ids.Length);
            var misses = new List<long>();

            foreach (long playerId in ids)
            {
                if (!TryRead(playerId, null)) misses.Add(playerId);
            }

            if (misses.Count == 0) return result;
            Player[] loaded;
            using (var dbLease = DBService.Instance.RentGame())
                loaded = dbLease.Client.Queryable<Player>().Where(player => misses.Contains(player.id)).ToArray();
            foreach (Player player in loaded)
            {
                // A login or upgrade may have populated the cache while the batch was in flight.
                TryRead(player.id, player);
            }
            return result;

            bool TryRead(long id, Player loadedPlayer)
            {
                using var lease = PlayerOperationLock.Acquire(id);
                using var guard = lease.Enter();
                var online = GM_EntityMgr.Instance.Get(id);
                Player player = online?.uPlayer.playerInfo;
                if (player?.id != id && accountIdsByPlayerId.TryGetValue(id, out long accountId) &&
                    accounts.TryGetValue(accountId, out var account))
                    player = account.uPlayer.playerInfo;
                if (player?.id != id)
                {
                    if (loadedPlayer == null) return false;
                    player = AttachPlayer(loadedPlayer);
                }
                if (online != null && online.uPlayer.playerInfo == null) online.uPlayer.playerInfo = player;
                result[id] = select(player);
                return true;
            }
        }

        public Player GetPlayerByAccountId(long accountId, int job)
        {
            if (accountId <= 0) return null;
            GM_AccountEntity entity = GetOrAddEntity(accountId);
            if (entity.uPlayer.playerInfo != null) return entity.uPlayer.playerInfo;

            Player player = LoadPlayerByAccountId(accountId);
            return player == null ? null : AttachPlayer(player);
        }

        public Player GetOrCreatePlayer(long accountId, PlayerCreationCommand command) =>
            PreparePlayer(accountId, command).Player;

        internal PlayerBinding PreparePlayer(long accountId, PlayerCreationCommand command)
        {
            if (accountId <= 0 || command == null) return default;
            var entity = GetOrAddEntity(accountId);
            lock (entity.syncRoot)
            {
                if (entity.uPlayer.playerInfo != null) return new(entity.uPlayer.playerInfo);
                Player player = LoadPlayerByAccountId(accountId);
                if (player != null) return new(AttachPlayer(player));

                CreatedInventory created;
                player = BuildPlayer(accountId, command);
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                bool transactionStarted = false;
                try
                {
                    var config = GM_ConfigMgr.Instance.Current;
                    var initialItems = config.InitialInventory ?? LoadInitialPlayerItems();
                    var grants = initialItems.Where(item => item.Definition.type != 7)
                        .ToDictionary(item => item.Definition.id, item => item.Quantity);
                    db.Ado.BeginTran();
                    transactionStarted = true;
                    if (db.Insertable(player).ExecuteCommand() != 1)
                        throw new InvalidOperationException("Insert player failed.");

                    var (initialGems, tasksChanged) = GM_GemMgr.Instance.GrantRandomGemsLocked(db, player.id,
                        initialItems.Where(item => item.Definition.type == 7)
                            .Select(item => (item.Definition, item.Quantity)));

                    var recovery = new GM_ItemMgr.ItemRecoveryBatch();
                    var recoveryUtc = config.Stamina.Count == 0 ? default :
                        db.Ado.SqlQuery<DateTime>("SELECT UTC_TIMESTAMP(6)").Single();
                    var rows = GM_ItemMgr.BuildInitialBalances(player.id, grants, config.Stamina.Values, recoveryUtc, recovery);
                    foreach (var batch in rows.Chunk(1000))
                    {
                        var parameters = new List<SugarParameter> { new SugarParameter("@playerId", player.id) };
                        var values = new string[batch.Length];
                        for (int index = 0; index < batch.Length; index++)
                        {
                            var row = batch[index];
                            string settledAt = "NULL";
                            if (row.stamina_settled_at.HasValue)
                            {
                                settledAt = $"@settled{index}";
                                parameters.Add(new SugarParameter(settledAt, row.stamina_settled_at.Value));
                            }
                            values[index] = $"(@playerId,@item{index},@quantity{index},{settledAt})";
                            parameters.Add(new SugarParameter($"@item{index}", row.item_id));
                            parameters.Add(new SugarParameter($"@quantity{index}", checked((long)row.quantity)));
                        }
                        int insertedItems = db.Ado.ExecuteCommand(
                            "INSERT INTO player_item (player_id, item_id, quantity, stamina_settled_at) " +
                            "VALUES " + string.Join(",", values), parameters.ToArray());
                        if (insertedItems != batch.Length)
                            throw new InvalidOperationException("Failed to insert all initial player items.");
                    }

                    recovery.Save(db, player.id);
                    // Initial balances already include any first daily refill.
                    if (GM_TaskMgr.Instance.TracksTaskType(21))
                    {
                        var stamina = rows.FirstOrDefault(row => row.item_id == GM_ItemMgr.StaminaItemId);
                        if (stamina?.quantity > 0)
                            tasksChanged |= GM_TaskMgr.Instance.ApplyTaskProgressForPlayerLocked(db, player,
                                recoveryUtc == default ? DateTime.UtcNow : recoveryUtc,
                                new TaskProgressEvent(21, checked((long)stamina.quantity))).Count > 0;
                    }
                    created = new(player.id, rows, initialGems, tasksChanged);
                    var snapshot = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        Items = grants,
                        GemInstances = initialGems
                    });
                    if (db.Ado.ExecuteCommand(
                        "INSERT INTO player_initial_items_snapshot (player_id, initial_items_json, create_time) " +
                        "VALUES (@id, @snapshot, @createTime)",
                        new { id = player.id, snapshot, player.createTime }) != 1)
                        throw new InvalidOperationException("Failed to record the initial inventory.");

                    db.Ado.CommitTran();
                    transactionStarted = false;
                }
                catch (Exception exception)
                {
                    if (transactionStarted)
                    {
                        try { db.Ado.RollbackTran(); }
                        catch (Exception rollbackException)
                        {
                            logger.Error(rollbackException,
                                $"Rollback player creation failed: accountId[{accountId}]");
                        }
                    }
                    logger.Error(exception, $"Create player failed: accountId[{accountId}]");
                    return default;
                }
                return new(AttachPlayer(player), created);
            }
        }

        public bool UpdatePlayer(Player player)
        {
            if (player == null) return false;
            int affectedRows = UpdatePlayerInDatabase(player);
            if (affectedRows != 1) return false;
            AttachPlayer(player);
            return true;
        }

        public Loginbonues GetLoginBonues(long playerId, bool createIfMissing = false)
        {
            Player player = GetPlayerById(playerId);
            if (player == null) return null;
            GM_AccountEntity entity = GetOrAddEntity(player.accountId);
            lock (entity.syncRoot)
            {
                if (entity.uLoginBonues.isLoaded &&
                    (entity.uLoginBonues.loginBonues != null || !createIfMissing))
                {
                    return entity.uLoginBonues.loginBonues;
                }

                Loginbonues loginBonues = LoadLoginBonues(playerId);
                if (loginBonues == null && createIfMissing)
                {
                    loginBonues = new Loginbonues
                    {
                        uid = playerId,
                        bonues = 0,
                        status = 1,
                        bonues_time = (int)UtilsHelper.Timestamp(),
                        days = 0
                    };
                    if (InsertLoginBonues(loginBonues) != 1) return null;
                }

                entity.uLoginBonues.loginBonues = loginBonues;
                entity.uLoginBonues.isLoaded = true;
                return loginBonues;
            }
        }

        public bool UpdateLoginBonues(Loginbonues loginBonues)
        {
            if (loginBonues == null || UpdateLoginBonuesInDatabase(loginBonues) != 1)
            {
                return false;
            }

            Player player = GetPlayerById(loginBonues.uid);
            if (player != null)
            {
                GM_AccountEntity entity = GetOrAddEntity(player.accountId);
                entity.uLoginBonues.loginBonues = loginBonues;
                entity.uLoginBonues.isLoaded = true;
            }
            return true;
        }

        public long PlayerKey(long accountId, int job) => accountId << 3;

        private GM_AccountEntity AttachAccount(Account account)
        {
            long accountId = checked((long)account.uid);
            GM_AccountEntity entity = GetOrAddEntity(accountId);
            lock (entity.syncRoot)
            {
                entity.uAccount.accountId = accountId;
                entity.uAccount.accountInfo = account;
                if (!string.IsNullOrEmpty(account.uname)) accountIdsByUsername[account.uname] = accountId;
                if (!string.IsNullOrEmpty(account.guest_key)) accountIdsByGuestKey[account.guest_key] = accountId;
            }
            return entity;
        }

        internal Player ApplyCommittedProfile(Player player, string name, int? avatarId)
        {
            GM_AccountEntity account = GetOrAddEntity(player.accountId);
            lock (account.syncRoot)
            {
                var online = GM_EntityMgr.Instance.Get(player.id);
                // Keep the shared Player reference and unrelated cached gameplay state intact.
                Player target = online?.uPlayer.playerInfo ?? account.uPlayer.playerInfo;
                if (target == null || target.id != player.id || target.accountId != player.accountId) target = player;
                if (name != null) target.name = name;
                else target.avatarId = avatarId.Value;
                account.uPlayer.playerInfo = target;
                accountIdsByPlayerId[player.id] = player.accountId;
                if (online != null) online.uPlayer.playerInfo = target;
                return target;
            }
        }

        internal void ApplyCommittedBaseProgress(long playerId, int level, long experience)
        {
            Player online = GM_EntityMgr.Instance.Get(playerId)?.uPlayer.playerInfo;
            if (online != null)
            {
                online.baseLevel = level;
                online.base_exp = experience;
            }
            if (!accountIdsByPlayerId.TryGetValue(playerId, out long accountId) ||
                !accounts.TryGetValue(accountId, out var account)) return;
            lock (account.syncRoot)
            {
                var player = account.uPlayer.playerInfo;
                if (player?.id != playerId || ReferenceEquals(player, online)) return;
                player.baseLevel = level;
                player.base_exp = experience;
            }
        }

        internal void ApplyCommittedResonanceProgress(long playerId, int level, long experience)
        {
            Player online = GM_EntityMgr.Instance.Get(playerId)?.uPlayer.playerInfo;
            if (online != null)
            {
                online.resonanceLevel = level;
                online.resonance_exp = experience;
            }
            if (!accountIdsByPlayerId.TryGetValue(playerId, out long accountId) ||
                !accounts.TryGetValue(accountId, out var account)) return;
            lock (account.syncRoot)
            {
                var player = account.uPlayer.playerInfo;
                if (player?.id != playerId || ReferenceEquals(player, online)) return;
                player.resonanceLevel = level;
                player.resonance_exp = experience;
            }
        }

        private Player AttachPlayer(Player player)
        {
            GM_AccountEntity entity = GetOrAddEntity(player.accountId);
            lock (entity.syncRoot)
            {
                entity.uPlayer.playerInfo = player;
                accountIdsByPlayerId[player.id] = player.accountId;
            }
            return player;
        }

        private GM_AccountEntity GetOrAddEntity(long accountId) =>
            accounts.GetOrAdd(accountId, id => new GM_AccountEntity(id));

        private static Account BuildGuestAccount(string guestKey, int channel)
        {
            int face = GameUtils.Random(0, 6);
            return new Account
            {
                uid = checked((ulong)IdGenerator.GetNextId()),
                guest_key = guestKey,
                is_guest = 1,
                uchannel = channel,
                unick = "游客" + GameUtils.Random(1000, 10000),
                uface = face,
                usex = face < 3 ? 1 : 0,
                status = 0
            };
        }

        private static Account BuildAccount(AccountRegistrationCommand command)
        {
            int face = GameUtils.Random(0, 6);
            return new Account
            {
                uid = checked((ulong)IdGenerator.GetNextId()),
                guest_key = string.Empty,
                is_guest = 0,
                uchannel = command.Channel,
                unick = "用户" + GameUtils.Random(1000, 10000),
                uface = face,
                usex = face < 3 ? 1 : 0,
                status = 0,
                uname = command.Username,
                upwd = UtilsHelper.Md5(command.Password)
            };
        }

        private static Player BuildPlayer(long accountId, PlayerCreationCommand command) => new Player
        {
            id = IdGenerator.GetNextId(), accountId = accountId, name = command.Name,
            avatarId = 0, createTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), status = 0,
            baseLevel = 1, mainStage = 1, resonanceLevel = 0,
            last_completed_guide_step = -1
        };

        internal static IReadOnlyList<InitialPlayerItem> LoadInitialPlayerItems()
        {
            var configs =
                GM_ConfigMgr.Instance.GetAll<BaseInventory>();
            if (configs.Count == 0)
                throw new InvalidOperationException("BaseInventory config is empty.");

            var itemIds = new HashSet<int>();
            var result = new List<InitialPlayerItem>(configs.Count);
            foreach (BaseInventory config in configs)
            {
                if (config == null ||
                    !int.TryParse(config.ItemID?.Trim(), out int itemId) || itemId <= 0 ||
                    !long.TryParse(config.ItemCount?.Trim(), out long quantity) || quantity <= 0)
                {
                    throw new InvalidOperationException(
                        $"BaseInventory row {config?.ID ?? "<unknown>"} is invalid.");
                }
                if (!itemIds.Add(itemId))
                    throw new InvalidOperationException(
                        $"BaseInventory contains duplicate ItemID {itemId}.");

                Item definition = GM_ConfigMgr.Instance.Get<Item>(itemId.ToString()) as Item ??
                    throw new InvalidOperationException($"BaseInventory references unknown ItemID {itemId}.");
                result.Add(new InitialPlayerItem(definition, quantity));
            }
            return result.AsReadOnly();
        }

        internal sealed class InitialPlayerItem
        {
            public Item Definition { get; }
            public long Quantity { get; }

            public InitialPlayerItem(Item definition, long quantity)
            {
                Definition = definition;
                Quantity = quantity;
            }
        }

        private static Account LoadAccountById(long accountId)
        {
            ulong uid = checked((ulong)accountId);
            using var auth = DBService.Instance.GetAuthInstance();
            return auth.Queryable<Account>()
                .First(it => it.uid == uid);
        }

        private static Account LoadAccountByUsername(string username)
        {
            using var auth = DBService.Instance.GetAuthInstance();
            return auth.Queryable<Account>()
                .First(it => it.uname == username);
        }

        private static async Task<Account> LoadAccountByUsernameAsync(string username)
        {
            using var auth = DBService.Instance.GetAuthInstance();
            return await auth.Queryable<Account>()
                .FirstAsync(it => it.uname == username).ConfigureAwait(false);
        }

        private static Account LoadAccountByGuestKey(string guestKey)
        {
            using var auth = DBService.Instance.GetAuthInstance();
            return auth.Queryable<Account>()
                .First(it => it.guest_key == guestKey);
        }

        private static int InsertAccount(Account account)
        {
            using var auth = DBService.Instance.GetAuthInstance();
            return auth.Insertable(account).ExecuteCommand();
        }

        private static async Task<int> InsertAccountAsync(Account account)
        {
            using var auth = DBService.Instance.GetAuthInstance();
            return await auth.Insertable(account).ExecuteCommandAsync().ConfigureAwait(false);
        }

        private static int UpdateGuestAccountInDatabase(
            long accountId,
            string username,
            string passwordHash,
            string nickname)
        {
            ulong uid = checked((ulong)accountId);
            using var auth = DBService.Instance.GetAuthInstance();
            return auth.Updateable<Account>()
                .SetColumns(it => new Account
                {
                    is_guest = 0,
                    guest_key = string.Empty,
                    uname = username,
                    upwd = passwordHash,
                    unick = nickname
                })
                .Where(it => it.uid == uid && it.is_guest == 1)
                .ExecuteCommand();
        }

        private static Player LoadPlayerById(long playerId)
        {
            using var dbLease = DBService.Instance.RentGame();
            return dbLease.Client.Queryable<Player>()
                .First(it => it.id == playerId);
        }

        private static Player LoadPlayerByAccountId(long accountId)
        {
            using var dbLease = DBService.Instance.RentGame();
            return dbLease.Client.Queryable<Player>()
                .First(it => it.accountId == accountId);
        }

        private static int UpdatePlayerInDatabase(Player player)
        {
            using var dbLease = DBService.Instance.RentGame();
            return dbLease.Client.Updateable(player)
                .Where(it => it.id == player.id)
                .ExecuteCommand();
        }

        private static Loginbonues LoadLoginBonues(long playerId)
        {
            using var dbLease = DBService.Instance.RentGame();
            return dbLease.Client.Queryable<Loginbonues>()
                .First(it => it.uid == playerId);
        }

        private static int InsertLoginBonues(Loginbonues loginBonues)
        {
            using var dbLease = DBService.Instance.RentGame();
            return dbLease.Client.Insertable(loginBonues).ExecuteCommand();
        }

        private static int UpdateLoginBonuesInDatabase(Loginbonues loginBonues)
        {
            using var dbLease = DBService.Instance.RentGame();
            return dbLease.Client.Updateable(loginBonues)
                .Where(it => it.uid == loginBonues.uid)
                .ExecuteCommand();
        }

        internal List<Player> SearchForAdmin(int mode, string keyword, int offset, int limit)
        {
            // GameAdmin resolves account names through Login and sends mode 2 with the UID.
            long.TryParse(keyword, out long number);
            Expression<Func<Player, bool>> filter = mode switch
            {
                1 => x => x.id == number,
                2 => x => x.accountId == number,
                4 => x => x.name == keyword,
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
            using var dbLease = DBService.Instance.RentGame();
            return dbLease.Client.Queryable<Player>().Where(filter).OrderBy(x => x.id).Skip(offset).Take(limit).ToList();
        }

        internal Player ReadForAdmin(long id)
        {
            var player = GM_EntityMgr.Instance.Get(id)?.uPlayer.playerInfo;
            if (player?.id == id) return player;
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return db.Queryable<Player>().Where(p => p.id == id).First();
        }
    }
}
