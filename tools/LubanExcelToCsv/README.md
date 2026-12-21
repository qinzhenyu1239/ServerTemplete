# 同步 Luban 公共表并导出服务端专属 CSV

开发环境继续双击仓库根目录的 `Export-LubanExcelToCsv.bat`。工具目录的 `Run.bat` 调用同一份 PowerShell 脚本。

## 公共 JSON

1. 修改 Excel 后，先运行 `D:\Zombie_Client\TowerDefence\Assets\Luban\Template\gen.bat`，生成 `output` 和 `ConfigVersion.json`。
2. 运行 `Export-LubanExcelToCsv.bat`。脚本读取 `sourceExcelDirectory` 同级的 `output`，校验文件集合、逐表 SHA256 和总版本，然后同步到 `csvOutputDirectory` 同级的 `Shared`。首次运行可创建 Shared。
3. 仅更新变化的 JSON，保留原始字节，忽略 Unity 的 .meta 文件，最后写入版本清单。旧清单已登记且本地未改动的下线表会移除。遇到未登记或已修改的多余 JSON 会停止并提示核对。

指定任意公共表都会同步完整公共版本。脚本不会启动游戏服或发布到线上，正式区服通过 GameAdmin 上传完整 output。

## 服务端专属 CSV

`LubanExcelToCsv.json` 的 tables 只登记专属表，目前是 TrapGrid 和 EnemyStageData。源工作簿内容变化、服务端工作簿副本缺失或 CSV 缺失时，脚本通过 Excel 或 WPS 导出并更新副本。只同步 JSON 时无需启动 Excel。

默认处理公共表和启用的专属表。显式选择专属表时只处理指定项，覆盖 enabled 开关。修改工作表、导出选项或 CSV 表头后可用 `-Force` 强制重导 CSV。

```bat
Export-LubanExcelToCsv.bat -ValidateOnly
Export-LubanExcelToCsv.bat -TableName Mission
Export-LubanExcelToCsv.bat -TableName TrapGrid,EnemyStageData -Force
```

`-ValidateOnly` 预览所选范围的变化，不写文件、不打开工作簿。业务字段和跨表引用由游戏服加载配置时校验。
