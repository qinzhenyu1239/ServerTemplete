# 本次修改清单

## 项目文件

- 修改 `sql/zombie_game.sql`：player_item 新增 is_on_use，更新说明，加入兼容 MySQL 5.7 的可重复执行升级段。

## 本地数据库

- 127.0.0.1:3306 / zombie_game.player_item：新增 is_on_use tinyint(1) NOT NULL DEFAULT 0。
- 已有 6 条记录的 id、player_id、item_id、quantity 保持不变；主键、唯一索引、自增值保持不变。
- 未导入完整初始化脚本，仅执行物品字段升级段；未修改其他业务表。

## 临时基线、备份和验证文件

- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\docs\ItemUseSql-20261116\changes.patch`：本次实际修改与修改前基线的完整差异
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\docs\ItemUseSql-20261116\files.md`：本次全部修改、备份和验证文件清单
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\docs\ItemUseSql-20261116\import.log`：仅导入物品字段升级段的执行输出
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\docs\ItemUseSql-20261116\keys.after.txt`：修改后索引和自增值
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\docs\ItemUseSql-20261116\keys.before.txt`：修改前主键、唯一索引和自增值
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\docs\ItemUseSql-20261116\repeat-import.log`：重复执行升级 SQL 的输出
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\docs\ItemUseSql-20261116\schema.after.txt`：修改后数据库表结构
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\docs\ItemUseSql-20261116\schema.before.txt`：修改前数据库表结构
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\docs\ItemUseSql-20261116\verification.log`：记录保留、字段定义和重复执行验证结果
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\Temp\ItemUseSqlBaseline-20261116\player-item-rows.before.tsv`：原有物品记录快照，仅本地用于逐行校验
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\Temp\ItemUseSqlBaseline-20261116\player-item.before.sql`：修改前 player_item 结构和数据备份
- `D:\BaiduNetdiskDownload\CSharpGame_js\CSharpGameServer\Temp\ItemUseSqlBaseline-20261116\ugame_10001.before.sql`：修改前 SQL 文件基线
