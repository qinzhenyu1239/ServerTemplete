using SqlSugar;
using System;

namespace GenDbClass
{
    class Program
    {
        // Keep JSON as raw strings to avoid double encoding persisted snapshots.
        private static void GenerateRawEntity(SqlSugarClient db, string table)
        {
            var classes = db.DbFirst.Where(table).ToClassStringList("Game.Datas.DBEntities");
            if (classes.Count != 1) throw new InvalidOperationException($"Missing table: {table}");
            foreach (var generated in classes)
            {
                string code = System.Text.RegularExpressions.Regex.Replace(generated.Value,
                    @"\[SugarColumn\(IsJson=true\)\]\s+public object ", "public string ");
                code = System.Text.RegularExpressions.Regex.Replace(code, @"[ \t]+(?=\r?$)", "",
                    System.Text.RegularExpressions.RegexOptions.Multiline);
                var name = char.ToUpperInvariant(table[0]) + table.Substring(1);
                System.IO.File.WriteAllText($"../../../../../GameServer/src/Game/Datas/DbEntities/{name}.cs", code);
            }
        }

        static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--global-only")
            {
                var connection = Environment.GetEnvironmentVariable("ZOMBIE_GLOBAL_CONNECTION")
                    ?? throw new InvalidOperationException("Set ZOMBIE_GLOBAL_CONNECTION to the local zombie_global connection.");
                using var global = new SqlSugarClient(new ConnectionConfig
                {
                    ConnectionString = connection,
                    DbType = DbType.MySql, IsAutoCloseConnection = true, InitKeyType = InitKeyType.Attribute
                });
                if (global.Ado.GetString("SELECT DATABASE()") != "zombie_global")
                    throw new InvalidOperationException("Expected zombie_global.");
                global.MappingTables.Add("Notice", "notice");
                GenerateRawEntity(global, "notice");
                return;
            }

            if (args.Length == 1 && args[0] == "--mail-from-sql")
            {
                MailSchema.Generate();
                return;
            }

            // step1: 创建连接
            var db = new SqlSugarClient(new ConnectionConfig()
            {
                ConnectionString = "Database=zombie_auth;Data Source=127.0.0.1;Port=3306;User Id=root;Password=123456;Charset=utf8", // 数据库连接字符串
                DbType = DbType.MySql, // 指定数据库类型
                IsAutoCloseConnection = true, // 是否自动关闭连接
                InitKeyType = InitKeyType.Attribute // 从实体特性中读取主键自增列信息
            });

            // 为了规范所有的命名，我们统一給关系数据对象，加一个前缀DB_
            var tables = db.DbMaintenance.GetTableInfoList();
            for (int i = 0; i < tables.Count; i++) {
                Console.WriteLine($"{tables[i].Name}");
                string input = tables[i].Name;
                string output = input.Substring(0, 1).ToUpper() + input.Substring(1);
                db.MappingTables.Add(output, tables[i].Name);
            }
            // end


            if (args.Length == 1 && args[0] == "--auth-only")
            {
                GenerateRawEntity(db, "account");
                return;
            }

            bool historyOnly = args.Length == 1 && args[0] == "--resource-history";
            bool reactionOnly = args.Length == 1 && args[0] == "--elemental-reaction";
            if (!historyOnly && !reactionOnly)
                db.DbFirst.CreateClassFile("../../../../../GameServer/src/Game/Datas/DbEntities", "Game.Datas.DBEntities");

            // step1: 创建连接
            var gamedb = new SqlSugarClient(new ConnectionConfig()
            {
                ConnectionString = "Database=zombie_game;Data Source=127.0.0.1;Port=3306;User Id=root;Password=123456;Charset=utf8", // 数据库连接字符串
                DbType = DbType.MySql, // 指定数据库类型
                IsAutoCloseConnection = true, // 是否自动关闭连接
                InitKeyType = InitKeyType.Attribute // 从实体特性中读取主键自增列信息
            });

            // 为了规范所有的命名，我们统一給关系数据对象，加一个前缀DB_
            var gameTables = gamedb.DbMaintenance.GetTableInfoList();
            for (int i = 0; i < gameTables.Count; i++)
            {
                Console.WriteLine($"{gameTables[i].Name}");
                string input = gameTables[i].Name;
                string output = input.Substring(0, 1).ToUpper() + input.Substring(1);
                gamedb.MappingTables.Add(output, gameTables[i].Name);
            }
            // end
            if (reactionOnly)
            {
                GenerateRawEntity(gamedb, "player_elemental_reaction");
                return;
            }
            if (!historyOnly)
                gamedb.DbFirst.CreateClassFile("../../../../../GameServer/src/Game/Datas/DbEntities", "Game.Datas.DBEntities");
            GenerateRawEntity(gamedb, "player_return");
            GenerateRawEntity(gamedb, "player_equipment_upgrade_record");


        }
    }
}
