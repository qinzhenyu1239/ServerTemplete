# 同步 Luban 公共表并导出服务端专属 CSV

开发环境继续双击仓库根目录的 `Export-LubanExcelToCsv.bat`。工具目录的 `Run.bat` 调用同一份 PowerShell 脚本。

## 公共 JSON

1. 修改 Excel 后，先运行 `D:\Zombie_Client\TowerDefence\Assets\Luban\Template\gen.bat`，生成 `output` 和 `ConfigVersion.json`。
2. 运行 `Export-LubanExcelToCsv.bat`。脚本读取 `sourceExcelDirectory` 同级的 `output`，校验文件集合、逐表 SHA256 和总版本，然后同步到 `csvOutputDirectory` 同级的 `Shared`。首次运行可创建 Shared。
3. 仅更新变化的 JSON，保留原始字节，忽略 Unity 的 .meta 文件，最后写入版本清单。旧清单已登记且本地未改动的下线表会移除。遇到未登记或已修改的多余 JSON 会停止并提示核对。
4. 编译 GameServer 的 Debug 版本，运行目录的 `Configs/Shared` 会同步为刚导出的整包，覆盖本地后台版本。Release 编译和 `dotnet publish` 保留已有版本。

指定任意公共表都会同步完整公共版本。脚本不会启动游戏服或发布到线上，正式区服通过 GameAdmin 上传完整 output。

## 同步服务端配置类

同步公共版本时，脚本扫描通过校验的 JSON，将缺少的类和字段补到 `GameServer/src/Game/Datas/Excels`。类名优先使用已有文件名或同名工作簿名。新增字段优先参考同名工作簿第一张表前两行的 Luban 字段名和类型，缺少定义时按 JSON 非空样本推断。复杂值使用 JsonElement。已有字段按大小写不敏感匹配，保留原名称和类型。控制台列出新增类、字段、下线表，以及与旧 JSON 相比消失的字段和样本类型变化。移除或改名需要人工检查引用，脚本不会删除已有 C# 成员。

先用 `-ValidateOnly` 预览，再执行同步。脚本会同时提交类和公共 JSON，写入失败时恢复本次已写入的文件。新增类不会自动注册业务逻辑。如需服务端读取新表，在 GM_ConfigMgr.LoadTables 中注册并编译部署。已部署兼容版本的区服可跳过客户端新增字段并记录警告。热更新仍校验原有服务端字段、数据类型和业务引用。

同步后运行 `dotnet test GameServerTests/GameServerTests.csproj --filter FullyQualifiedName~ConfigPublicationTests`，检查每张共享表的类、字段和反序列化。

## 服务端专属 CSV

`LubanExcelToCsv.json` 的 tables 登记 TrapGrid 和 EnemyStageData。`GenExcelClass` 跳过已有同名公共 JSON 的 CSV，避免覆盖 Luban 补齐的字段。TrapGrid 是例外，服务端布局逻辑继续读取 CSV。源工作簿内容变化、服务端工作簿副本缺失或 CSV 缺失时，脚本通过 Excel 或 WPS 导出并更新副本。只同步 JSON 时无需启动 Excel。

默认处理公共表和启用的专属表。显式选择专属表时只处理指定项，覆盖 enabled 开关。修改工作表、导出选项或 CSV 表头后可用 `-Force` 强制重导 CSV。

```bat
Export-LubanExcelToCsv.bat -ValidateOnly
Export-LubanExcelToCsv.bat -TableName Mission
Export-LubanExcelToCsv.bat -TableName TrapGrid,EnemyStageData -Force
```

`-ValidateOnly` 预览所选范围的变化，按需只读解析 XLSX，不写文件、不启动 Excel。业务字段和跨表引用由游戏服加载配置时校验。
