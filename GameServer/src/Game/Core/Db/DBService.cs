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
        private int commandTimeoutSeconds = 5;
        internal DatabaseTimings Timings { get; private set; }

        internal void ConfigureTimings(bool enabled, Action<string> report = null)
        {
            Timings?.Dispose();
            Timings = enabled ? new DatabaseTimings(report) : null;
        }


        public void Init() {
            ConfigureTimings(bool.TryParse(ConfigurationManager.AppSettings["DatabaseTimingEnabled"], out bool enabled) && enabled);
            connAuthUserStr = ConfigurationManager.ConnectionStrings["connAuthUserStr"];
            connGameDataStr = ConfigurationManager.ConnectionStrings["connGameDataStr"];
            if (int.TryParse(ConfigurationManager.AppSettings["DatabaseCommandTimeoutSeconds"], out int configuredTimeout) &&
                configuredTimeout > 0)
            {
                commandTimeoutSeconds = configuredTimeout;
            }
        }

        public SqlSugarClient GetGameInstance() => CreateClient(connGameDataStr.ConnectionString);

        public SqlSugarClient GetAuthInstance() => CreateClient(connAuthUserStr.ConnectionString);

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


