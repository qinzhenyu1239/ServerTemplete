using SqlSugar;
using System;
using System.Diagnostics;
using System.Configuration;

namespace Game.Core.Db
{
    partial class DBService {
        public static DBService Instance = new DBService();

        private ConnectionStringSettings connAuthUserStr;
        private ConnectionStringSettings connGameDataStr;
        private string globalConnection;
        private int commandTimeoutSeconds = 5;
        internal DatabaseTimings Timings { get; private set; }

        internal void ConfigureTimings(bool enabled, Action<string> report = null)
        {
            Timings?.Dispose();
            Timings = enabled ? new DatabaseTimings(report) : null;
        }


        public void Init(ServerRole role) => Init(role, ConfigurationManager.ConnectionStrings);

        internal void Init(ServerRole role, ConnectionStringSettingsCollection connections)
        {
            ConfigureTimings(bool.TryParse(ConfigurationManager.AppSettings["DatabaseTimingEnabled"], out bool enabled) && enabled);
            connAuthUserStr = role == ServerRole.Login ? Required("connAuthUserStr") : null;
            connGameDataStr = role is ServerRole.Game or ServerRole.Gateway ? Required("connGameDataStr") : null;
            globalConnection = role == ServerRole.ServerZone
                ? Environment.GetEnvironmentVariable("ZOMBIE_GLOBAL_CONNECTION") ?? connections["connGlobalDataStr"]?.ConnectionString
                : null;
            if (int.TryParse(ConfigurationManager.AppSettings["DatabaseCommandTimeoutSeconds"], out int configuredTimeout) &&
                configuredTimeout > 0)
            {
                commandTimeoutSeconds = configuredTimeout;
            }

            ConnectionStringSettings Required(string key) => !string.IsNullOrWhiteSpace(connections[key]?.ConnectionString)
                ? connections[key]
                : throw new ConfigurationErrorsException($"{role} requires {key}.");
        }

        internal SqlSugarClient GetGlobalInstance() => !string.IsNullOrWhiteSpace(globalConnection)
            ? CreateClient(globalConnection)
            : throw new InvalidOperationException("ServerZone requires connGlobalDataStr or ZOMBIE_GLOBAL_CONNECTION for notices.");

        public SqlSugarClient GetGameInstance() => CreateClient(connGameDataStr?.ConnectionString
            ?? throw new InvalidOperationException("The game database is not enabled for this role."));

        public SqlSugarClient GetAuthInstance() => CreateClient(connAuthUserStr?.ConnectionString
            ?? throw new InvalidOperationException("Only the Login role can access the account database."));

        internal SqlSugarClient CreateClient(string connectionString, bool autoClose = true)
        {
            var timings = Timings;
            long start = timings == null ? 0 : Stopwatch.GetTimestamp();
            var db = new SqlSugarClient(new ConnectionConfig
            {
                ConnectionString = connectionString,
                ConfigureExternalServices = new ConfigureExternalServices { EntityNameService = ConfigureEntityTableName },
                DbType = DbType.MySql,
                IsAutoCloseConnection = autoClose,
                InitKeyType = InitKeyType.Attribute
            });
            db.Ado.CommandTimeOut = commandTimeoutSeconds;
            timings?.Attach(db, start);
            return db;
        }

        private static void ConfigureEntityTableName(Type entityType, EntityInfo entityInfo)
        {
            // Generated entity names start uppercase, but the SQL schema uses lowercase tables.
            if (entityType.Namespace == typeof(Game.Datas.DBEntities.Player).Namespace &&
                !Attribute.IsDefined(entityType, typeof(SugarTable), inherit: true))
            {
                entityInfo.DbTableName = entityType.Name.ToLowerInvariant();
            }
        }
    }
}


