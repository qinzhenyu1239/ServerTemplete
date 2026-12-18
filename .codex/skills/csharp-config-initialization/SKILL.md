---
name: csharp-config-initialization
description: 在 CSharpGameServer 新增或调整 Luban 公共 JSON、服务端 CSV、模块 Init、配置索引、版本确认、ConfigSnapshot 或热更新时使用。仅修改普通业务请求或玩家存档时无需使用。
---

# 游戏服务端配置初始化

先查看 GameServer/src/Game 下的 GameServer.cs、Core/GM_Config/GM_ConfigMgr.cs、ConfigSnapshot.cs 和相应 Entries/Modules。区分使用完整快照的角色与 Login、ServerZone 等独立启动路径。保留现有角色限制和禁用模块。

## 注册和构建

1. 在 GM_ConfigMgr.LoadTables() 显式区分公共 JSON 和专属 CSV。公共表调用 building.LoadShared<T>(current)，文件名取类型名的小写形式。专属表调用 building.LoadServer<T>(serverSource)，沿用 ExcelUtils。保持 GatewayConfig 等角色条件。FinishTableLoading() 后禁止补读表。后台发布复用原版本专属表，避免吸收磁盘上的其他修改。
2. 在 GameServer.BuildModuleConfigurations() 按依赖顺序注册 XxxModule.Instance.Init()。例如先加载物品和章节，再加载爬塔，最后加载依赖爬塔赛季的天赋。保持同步构建。
3. 模块 Init() 读取已预加载的行，调用自身 Configuration 或 Manager 构建配置、校验引用、生成索引。复用已排序的行。需要通用分组查询时，先验证等级从 1 连续递增，再用 Writable.RegisterGroups 注册同一份只读索引。参照 SkillUpgradeModule 和 GM_SkillUpgradeMgr.Configure。
4. 配置写入 GM_ConfigMgr.Instance.Writable，业务通过 Current 读取。ConfigSnapshot 仅保存版本、通用缓存和各模块配置。禁止在构造函数、Seal 或发布逻辑中加入模块专用计算、类型分支或延迟业务索引。保留通用原始表缓存的并发保护。
5. 使用完整 Luban output，详见 ../../../docs/ActivityConfig.md。共享表只使用原始 JSON，禁止二次导出 CSV、删行、删列、过滤客户端模板或重写内容。任务业务可以筛选行，但 GetAll<Mission>() 必须包括所有模板。服务端暂时不用的表也纳入完整集合、校验和备份。服务端专属 CSV 永远不参与公共版本。
6. 客户端通过原有资源热更加载 ConfigVersion.json。游戏服只处理 201/202 版本确认及 205 通知。版本不一致阻止进入，在线玩家返回登录页。禁止恢复游戏服下载表格、覆盖客户端内存或本地缓存。保持共享版本与服务器内部发布序号分离。
7. 每张表按文件原始字节计算 SHA256，总版本对按文件名 Ordinal 排序的 “文件名:大写哈希 + LF” 拼接后取 UTF-8 SHA256。上传由 GameAdmin 选择整个文件夹。完整校验后仅替换和重新解析有变化的表，复用未变化的只读数据。所有业务模块仍按依赖顺序重建。检查发布、回滚、异常恢复、重复请求、删除或缺少文件、版本不匹配及客户端登录和重连。

## 发布与验证

- 构建阶段仅写候选快照。不得修改已发布对象、单例业务缓存、数据库或磁盘，也不要启动后台任务。数据库初始化留在启动路径，例如发布成功后调用 EnsureSeasonActivities()。
- 保留 Use(next)、Pin()、构建锁、异常清理、beforeCommit 和原子发布。预览以及失败时保持线上快照不变。配置错误应在发布前抛出。
- 仅需要原始表时按需注册，避免创建空模块。直接构造的测试快照若依赖业务索引，先初始化对应模块或用 Build(..., publish: false, ...) 构建。
- 在仓库根目录运行 dotnet build GameServer/GameServer.csproj --no-restore 和 dotnet test GameServerTests/GameServerTests.csproj --no-restore --filter "FullyQualifiedName~ConfigManagerTests|FullyQualifiedName~ConfigPublicationTests"。再覆盖受影响模块，检查每表只读一次、索引与原始行一致、在途请求固定旧版本、失败回退、预览和跨端总版本一致。按实际结果说明跳过项与未验证的运行环境。
