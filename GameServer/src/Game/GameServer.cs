using Game.Core.GM_Config;
using Game.Core.GM_Tower;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Framework.Core.task;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Auth;
using Game.Core.Maintenance;
using Game.Core.GM_MailMessage;
using Game.Core.GM_OnlineTime;
using Game.Core.GM_Backpack;
using Game.Core.GM_Bonues;
using Game.Core.GM_Trading;
using Game.Entries.Modules;
using Game.Entries.Controllers;
using Game.LogicServer;
using Game.Utils;
using NLog;
using NLog.Config;
using System.Configuration;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Game
{
    public class GameServer
    {
        private readonly Logger logger = LogManager.GetCurrentClassLogger();
        // Limit only known gameplay mutations. Authentication, reads and heartbeats
        // must remain eligible while database writers are busy.
        private static readonly string[] LightOperations =
        {
            nameof(HeartbeatController.DoHeartbeat), nameof(ConfigController.Version),
            nameof(PlayerController.DoGetPlayerBasicInfo)
        };

        // Frequent short handlers measured under load. They can still touch
        // storage, so keep them out of the heartbeat reservation.
        private static readonly string[] QuickQueries =
        {
            nameof(ItemController.DoGetPlayerItems), nameof(ChapterController.DoGetChapterProgress),
            nameof(EquipmentController.DoGetEquipmentSlots), nameof(SkillUpgradeController.DoGetSkillUpgrade),
            nameof(ShopController.DoGetShopList)
        };

        private static readonly string[] GameplayWrites =
        {
            nameof(AFKController.DoGetAFKInfo), nameof(AFKController.DoClaimAFKReward),
            nameof(ReturnController.DoClaimReturnReward),
            nameof(ChapterController.DoStartStageBattle), nameof(ChapterController.DoSettleStageBattle),
            nameof(ChapterController.DoSweepChapter), nameof(TowerController.DoStartTowerBattle),
            nameof(TowerController.DoSettleTowerBattle), nameof(GemController.DoSynthesizeGem),
            nameof(GemController.DoSetGemSlot), nameof(EquipmentController.DoUpgradeEquipment),
            nameof(EquipmentController.DoSetEquipment), nameof(EquipmentController.DoDecomposeEquipment),
            nameof(TrapController.DoChangeTrap), nameof(TrapController.DoSaveTrapLayout),
            nameof(TrapController.DoUnlockTrapCell),
            nameof(TaskController.DoUpdateTaskProgress), nameof(TaskController.DoClaimTaskReward),
            nameof(TaskController.DoClaimActivityReward), nameof(MailController.DoReadMail),
            nameof(MailController.DoClaimMail), nameof(MailController.DoClaimAllMail),
            nameof(MailController.DoDeleteMail), nameof(MailController.DoDeleteReadMail),
            nameof(SignInController.DoMakeUpSignIn), nameof(SignInController.DoClaimTotalSignIn),
            nameof(MonsterAtlasController.DoMarkMonsterAtlasViewed), nameof(ShopController.DoPurchaseShopProduct),
            nameof(SkillUpgradeController.DoUpgradeSkill), nameof(TalentController.DoSaveTalentState),
            nameof(PlayerController.DoUpdatePlayerBasicInfo), nameof(ItemController.DoUseItem),
            nameof(ItemController.DoSetBaseSkin), nameof(FormationController.DoSavePlayerFormation),
            nameof(GuideProgressController.Save)
        };
        public static GameServer Instance = new GameServer();

        private NettySocketServer server;
        private ServerRole role;

        private void StartNetSocketServer()
        {
            server = new NettySocketServer();
            bool isSsl = bool.Parse(ConfigurationManager.AppSettings["IsSsl"]);

            if (role == ServerRole.ServerZone)
            {
                int port = int.Parse(ConfigurationManager.AppSettings["HttpServerZonePort"]);
                server.StartHttpServer(port, isSsl).Wait();
                return;
            }

            if (role == ServerRole.Login)
            {
                int port = int.Parse(ConfigurationManager.AppSettings["LoginHttpPort"]);
                server.StartHttpServer(port, isSsl).Wait();
                return;
            }

            bool gatewayMode = role == ServerRole.Gateway ||
                               bool.Parse(ConfigurationManager.AppSettings["GatewayMode"]);
            bool isGateway = role == ServerRole.Gateway;
            bool isGameServer = role == ServerRole.Game;

            int tcpPort = int.Parse(ConfigurationManager.AppSettings["port"]);
            int wsPort = int.Parse(ConfigurationManager.AppSettings["wsPort"]);
            int httpPort = int.Parse(ConfigurationManager.AppSettings["httpPort"]);
            int gatewayConnectPort = int.Parse(ConfigurationManager.AppSettings["GwConnectPort"]);
            int gatewayTcpPort = int.Parse(ConfigurationManager.AppSettings["GatewayTcpPort"]);
            int gatewayWsPort = int.Parse(ConfigurationManager.AppSettings["GatewayWsPort"]);
            int gatewayHttpPort = int.Parse(ConfigurationManager.AppSettings["GatewayHttpPort"]);

            logger.Info($"\n[ServerRole = {role}, GatewayMode = {gatewayMode}]");
            if (!gatewayMode)
            {
                server.StartSterverAt(tcpPort, wsPort, isSsl).Wait();
                server.StartHttpServer(httpPort, isSsl, isGameServer ? 16 * 1024 * 1024 : 65536).Wait();
                return;
            }

            if (isGateway)
            {
                server.StartGatewayServerAt(gatewayTcpPort, gatewayWsPort, isSsl).Wait();
                server.StartHttpServer(gatewayHttpPort, isSsl).Wait();
            }
            if (isGameServer) server.StartGwToServerSocketAt(gatewayConnectPort).Wait();
            if (isGateway) GatewayMgr.Instance.GatewayConnectToGameServer().Wait();
        }

        private void FrameworkInit()
        {
            LogManager.Configuration = new XmlLoggingConfiguration("nlog.config");
            role = ServerRoleConfig.Current;
            MessageTask.BeginRequest = GM_ConfigMgr.Instance.Pin;

            if (role == ServerRole.ServerZone)
            {
                MessageFactory.Instance.InitMeesagePool();
                HttpRouteDispatcher.Instance.Init(["/PullingServerZone", .. NoticeModule.ZoneRoutes]);
                return;
            }

            MessageFactory.Instance.InitMeesagePool();
            if (role == ServerRole.Login)
            {
                HttpRouteDispatcher.Instance.Init(
                    "/ReqGuestLogin", "/ReqRegisterUser", "/ReqUserLogin", "/ReqUserLogout",
                    "/ReqChangePassword", "/ReqCancelAccount",
                    "/ReqGuestUpgrade", "/ReqIssueGameTicket", "/Internal/GetAccountBasicInfo");
                return;
            }

            MessageDispatcher.Instance.Init();
            HttpRouteDispatcher.Instance.Init();
            HttpRouteDispatcher.Instance.RemoveRoutes(NoticeModule.ZoneRoutes);
            if (role != ServerRole.Game) HttpRouteDispatcher.Instance.RemoveRoutes("/Internal/NoticeChanged");
            HttpRouteDispatcher.Instance.RemoveRoutes(
                "/GetAccountId", "/ReqGuestLogin", "/ReqRegisterUser",
                "/ReqChangePassword", "/ReqCancelAccount",
                "/ReqUserLogin", "/ReqUserLogout", "/ReqGuestUpgrade", "/ReqIssueGameTicket",
                "/Internal/GetAccountBasicInfo");
            if (role != ServerRole.Game)
                HttpRouteDispatcher.Instance.RemoveRoutes("/Internal/GetServerStatus", "/Internal/SetServerStatus",
                    "/Internal/GetConfigList", "/Internal/GetConfigData", "/Internal/ValidateConfig",
                    "/Internal/PublishConfig", "/Internal/RollbackConfig", "/Internal/GetConfigOperation",
                    "/Internal/MailAdmin", "/Internal/SearchPlayer",
                    "/Internal/GetPlayerBasicInfo",
                    "/Internal/GetPlayerSkills",
                    "/Internal/GetPlayerTraps",
                    "/Internal/GetPlayerEquipment",
                    "/Internal/GetPlayerTower",
                    "/Internal/GetPlayerTowerTransitions",
                    "/Internal/GetPlayerTalents",
                    "/Internal/GetPlayerAtlas",
                    "/Internal/GetPlayerResources",
                    "/Internal/GetPlayerIncome");
            SessionMgr.Instance.Init();

            bool gatewayMode = role == ServerRole.Gateway ||
                               bool.Parse(ConfigurationManager.AppSettings["GatewayMode"]);
            bool isGateway = role == ServerRole.Gateway;
            if (gatewayMode && isGateway) GatewayMgr.Instance.Init(GM_ConfigMgr.Instance.GetAll<Game.Datas.Excels.GatewayConfig>());
            int workerCount = int.TryParse(ConfigurationManager.AppSettings["TaskWorkerCount"], out int configuredWorkerCount)
                ? configuredWorkerCount
                : 160;
            int queueCapacity = int.TryParse(ConfigurationManager.AppSettings["TaskWorkerQueueCapacity"], out int configuredQueueCapacity)
                ? configuredQueueCapacity
                : 256;
            int shards = int.TryParse(ConfigurationManager.AppSettings["TaskSchedulerShardCount"], out int configuredShards)
                && configuredShards is >= 1 and <= 4096 ? configuredShards : 1;
            bool independent = bool.TryParse(ConfigurationManager.AppSettings["IndependentSchedulerEnabled"], out bool enabled) && enabled;
            int schedulerThreads = int.TryParse(ConfigurationManager.AppSettings["SchedulerThreadCount"], out int configuredThreads)
                && configuredThreads is >= 1 and <= 64 ? configuredThreads : 1;
            var writeSetting = ConfigurationManager.AppSettings["GameplayWriteConcurrencyLimit"] ?? "0";
            if (!int.TryParse(writeSetting, out int writeLimit) || writeLimit < 0 || writeLimit > workerCount)
                throw new ConfigurationErrorsException("GameplayWriteConcurrencyLimit must be between 0 and TaskWorkerCount.");
            if (role != ServerRole.Game) writeLimit = 0;
            if (writeLimit > 0 && !independent)
                throw new ConfigurationErrorsException("GameplayWriteConcurrencyLimit requires IndependentSchedulerEnabled.");
            var reserveSetting = ConfigurationManager.AppSettings["LightTaskReservedWorkers"] ?? "0";
            if (!int.TryParse(reserveSetting, out int reserved) || reserved < 0 || reserved >= workerCount)
                throw new ConfigurationErrorsException("LightTaskReservedWorkers must be nonnegative and below TaskWorkerCount.");
            if (role != ServerRole.Game) reserved = 0;
            if (reserved > 0 && !independent)
                throw new ConfigurationErrorsException("LightTaskReservedWorkers requires IndependentSchedulerEnabled.");
            TaskWorkerPool.Instance.BeginWorkerScope = DBService.Instance.ConfigureWorkers();
            TaskWorkerPool.Instance.Start(workerCount, queueCapacity, shards, independent ? schedulerThreads : 0,
                writeLimit, GameplayWrites, reserved, LightOperations, QuickQueries);
            NLog.LogManager.GetCurrentClassLogger().Info(independent
                ? $"Independent scheduler threads: {schedulerThreads}"
                : $"Task scheduler shards: {shards}");
        }

        internal static void ReloadConfiguration(System.Func<System.Type, string> readCsv = null) =>
            GM_ConfigMgr.Instance.Reload(BuildModuleConfigurations, readCsv);

        // Only rebuild in-memory configuration here. Startup side effects belong in GameLogicInit.
        internal static void BuildModuleConfigurations()
        {
            BaseProgressModule.Instance.Init();
            ResonanceModule.Instance.Init();
            ItemModule.Instance.Init();
            GemModule.Instance.Init();
            EquipmentModule.Instance.Init();
            ChapterModule.Instance.Init();
            AFKModule.Instance.Init();
            ReturnModule.Instance.Init();
            TowerModule.Instance.Init();
            TalentModule.Instance.Init();
            SkillUpgradeModule.Instance.Init();
            MonsterAtlasModule.Instance.Init();
            TrapModule.Instance.Init();
            ShopModule.Instance.Init();
            SignInModule.Instance.Init();
            TaskModule.Instance.Init();
            // Gacha and character star-up are disabled in this server role.
            ServerZoneModule.Instance.Init();
            ServerDirectConnModule.Instance.Init();
        }

        private void GameLogicInit()
        {
            if (role == ServerRole.ServerZone)
            {
                ServerZoneModule.Instance.Init();
                DBService.Instance.Init(role);
                return;
            }

            DBService.Instance.Init(role);
            MessageTask.BeginDatabaseTiming = DBService.Instance.Timings is { } timings ? timings.BeginRequest : null;
            RedisService.Instance.Init();
            GM_AccountEntityMgr.Instance.Init();
            if (role == ServerRole.Login)
            {
                AuthModule.Instance.Init();
                return;
            }

            if (role == ServerRole.Game)
                ServerAdminModule.Instance.Init(int.Parse(ConfigurationManager.AppSettings["ServerId"]));
            GM_ConfigMgr.Instance.Init();
            long version = GM_ConfigAdminMgr.Instance.Recover();
            GM_ConfigMgr.Instance.Reload(BuildModuleConfigurations, minimumVersion: version);
            if (GM_ConfigMgr.Instance.Current.AFK == null)
                logger.Warn($"公共配置 {GM_ConfigMgr.Instance.Current.SharedVersion} 尚无挂机配置，挂机未开放。请通过后台发布包含 AFK 解锁行和章节挂机奖励的完整配置包。");
            if (role == ServerRole.Game)
                GM_TowerMgr.Instance.WarmRankConnection();
            GM_TowerMgr.Instance.EnsureSeasonActivities();
            MailModule.Instance.Init();
            RuleProcesserFactory.Init();
            GM_EntityMgr.Instance.Init();
            GM_SkillMgr.Instance.Init();
            GM_BuffMgr.Instance.Init();
            GM_BonuesMgr.Instance.Init();
            GM_BackpackMgr.Instance.Init();
            GM_TradingMgr.Instance.Init();
            PlayerModule.Instance.Init();
            GM_AuthSessionMgr.Instance.Init();
            LogicWorkerPool.Instance.Start();
            LogicServerFactory.Instance.Init();
            if (role == ServerRole.Game)
            {
                GM_MailMsgMgr.Instance.Start();
                EconomicOperationCleanupService.Instance.Start();
                GM_OnlineTimeMgr.Instance.Start();
            }
        }

        public void Start()
        {
            var stopWatch = Stopwatch.StartNew();
            logger.Info($"服务器:[{ConfigurationManager.AppSettings["ServerName"]}] 开始启动...");
            if (!Framework.Core.RateLimiting.RateLimitSettings.Enabled)
                logger.Warn("Request rate limiting is disabled (RateLimitingEnabled=false).");
            FrameworkInit();
            GameLogicInit();
            StartNetSocketServer();
            if (role == ServerRole.ServerZone) NoticeModule.Instance.Start();
            if (role == ServerRole.Game) ServerNoticeModule.Instance.Start(int.Parse(ConfigurationManager.AppSettings["ServerId"]));
            stopWatch.Stop();
            logger.Info($"\n服务器启动完成,耗时[{stopWatch.ElapsedMilliseconds}]毫秒");
        }

        public async Task Shutdown()
        {
            try { await ShutdownServices(); }
            finally
            {
                MessageTask.BeginDatabaseTiming = null;
                DBService.Instance.ConfigureTimings(false);
            }
        }

        private async Task ShutdownServices()
        {
            if (role == ServerRole.ServerZone) await NoticeModule.Instance.StopAsync();
            if (role == ServerRole.Game) await ServerNoticeModule.Instance.StopAsync();
            await SessionMgr.Instance.StopAsync();
            await GM_AuthSessionMgr.Instance.StopLogoutRetriesAsync();
            if (server != null) await server.Shutdown();
            if (role == ServerRole.Game) await GM_OnlineTimeMgr.Instance.StopAsync();
            if (role == ServerRole.ServerZone) return;

            EconomicOperationCleanupService.Instance.Stop();
            GM_MailMsgMgr.Instance.Stop();
            RedisService.Instance.Shutdown();
            if (role == ServerRole.Login) return;
            LogicWorkerPool.Instance.Stop();
            TaskWorkerPool.Instance.Stop();
            bool isGateway = role == ServerRole.Gateway;
            if (isGateway) GatewayMgr.Instance.Stop();
        }
    }
}
