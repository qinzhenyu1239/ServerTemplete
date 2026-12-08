# 僵尸项目 Excel → 服务端 CSV

源表目录：`D:/apk/TowerDefence/Assets/Luban/Template/Datas`。

现有批处理入口：服务端根目录 `Export-LubanExcelToCsv.bat`，工具目录 `Run.bat` 也可继续使用。两者使用同一份 `LubanExcelToCsv.json`。需要本机安装 Microsoft Excel 或 WPS。

## 导出已有表

双击根目录 BAT 会检查 `LubanExcelToCsv.json` 中默认启用的表。默认按文件内容比对源工作簿和服务端副本。源工作簿变化、服务端副本缺失或 CSV 缺失时执行导出，否则跳过。全部跳过时无需启动 Excel 或 WPS。导出成功后才更新工作簿副本，CSV 内容一致时保留原文件。

显式指定 `-TableName` 可以缩小检查范围。调整了工作表、导出选项或 CSV 表头时，加上 `-Force` 重新导出选中的表。

在服务端根目录指定表名。显式选择会覆盖该表的 `enabled` 开关。

```bat
Export-LubanExcelToCsv.bat -TableName Item
Export-LubanExcelToCsv.bat -TableName Dropgroup,Dropbase
Export-LubanExcelToCsv.bat -TableName ChapterOverall,Stagedrop
Export-LubanExcelToCsv.bat -TableName PhysicalPower
Export-LubanExcelToCsv.bat -TableName Shop
Export-LubanExcelToCsv.bat -TableName Shop -Force
```

检查路径并预览哪些表需要导出，不打开 Excel、不复制、不导出：

```bat
Export-LubanExcelToCsv.bat -ValidateOnly
Export-LubanExcelToCsv.bat -TableName Dropgroup,Dropbase -ValidateOnly
Export-LubanExcelToCsv.bat -TableName ChapterOverall,Stagedrop -ValidateOnly
Export-LubanExcelToCsv.bat -TableName PhysicalPower -ValidateOnly
Export-LubanExcelToCsv.bat -TableName Shop -ValidateOnly
```

这项检查不校验工作表内容、字段类型和业务引用。

导出时会将源工作簿复制到本项目 `Excels` 目录，并在 `GameServer/Configs/Csvs` 生成 CSV。原始客户端 Excel 不会被修改。

两张掉落表均取源工作簿的 `Sheet1`，对应后端的 `Dropgroup.csv` 和 `Dropbase.csv`。保留这两个 CSV 的前三行服务端表头，转换器用其中的字段名和类型匹配源列。Excel 将这些列声明为字符串，服务端的 ID、概率和类型列需要按对应 CSV 表头转成整数。掉落两表的配置类已存在，单纯更新 Excel 数据行无需重新生成配置类。

章节表同样取 `Sheet1`。`Stagedrop` 允许同一个 `Stage_ID + WaveID` 出现多行；这些行表示该结算点关联多组 `Drop_ID`，服务端会逐组计算并汇总奖励。

## 添加其他表

1. 将源表放入上述 `Datas` 目录，保持现有 Luban 表头格式。
2. 在 `LubanExcelToCsv.json` 的 `tables` 数组中添加配置，例如：

```json
{
  "enabled": true,
  "name": "ChapterOverall",
  "workbook": "ChapterOverall.xlsx",
  "worksheet": "Sheet1",
  "outputCsv": "ChapterOverall.csv"
}
```

`name` 是命令行选择用的表名；`workbook` 是源文件名；`worksheet` 必须匹配实际工作表名称；`outputCsv` 是后端 CSV 文件名。设为 `false` 可排除默认导出，仍可通过 `-TableName ChapterOverall` 单独导出。

3. 执行 `Export-LubanExcelToCsv.bat -TableName ChapterOverall -ValidateOnly` 检查路径，再自行执行去掉 `-ValidateOnly` 的导出命令。
4. 新表或字段变更后，在服务端根目录运行已有配置类生成工具：

```powershell
dotnet run --project tools/GenExcelClass/GenExcelClass.csproj
```

它会根据 CSV 的描述、类型、字段名三行表头，生成 `GameServer/src/Game/Datas/Excels` 下的配置类。该工具会扫描全部 CSV，请检查生成差异后再编译服务端。

服务端加载使用现有 `ExcelUtils.GetConfigDatas<配置类>("CSV文件名")`。新增配置表的消费逻辑需要在对应模块接入；生成 CSV 和配置类不会自动新增业务功能。

当前客户端 Item 表比旧服务端配置类多出 `RateValue`、`IsonUse`、`EquipmentPrefab` 字段，首次同步后也需要更新配置类。旧抽卡配置包含该 Item 表没有的物品 ID（例如 30002），导入后的关联配置需要一并核对。

本次只修改批处理与配套配置/脚本；未覆盖后端 Item.csv、Item.cs 或 Excel 副本。前期临时验证输出仅位于客户端 `Temp/ItemTableSync/staged`。
