# 游戏公告

未选服时，客户端向 `ServerIntegrationConfig.json` 独立配置的 `NoticeUrl` 发送 HTTP POST 请求。进服后只通过 TCP 向本服 Game 获取列表。两个入口共用 Unity 的 `UIPanel_Notice`。公告不记录已读，不显示红点，不需要登录服代查。

## 配置与部署

1. 在同一 MySQL 实例部署时，用有建库、建表及升级权限的账号导入 [zombie_game.sql](../sql/zombie_game.sql) 一次即可创建 `zombie_global.notice` 和 `game_admin.notice_operation_log`，无需再导入两份公告迁移。完整脚本也会执行账号库和游戏库的初始化及升级，已有库请先备份。若后台单独部署在另一台 MySQL 上，在后台实例的 `game_admin` 库运行 GameAdmin 仓库的 `sql/migrations/20261230_001_notice_operation_log.sql`。
2. 先部署 ServerZone。通过环境变量 `ZOMBIE_GLOBAL_CONNECTION` 或 `connGlobalDataStr` 指定 `zombie_global`，字符集用 `utf8mb4`。只需要公告表的 SELECT、INSERT 和 UPDATE 权限。请勿把全局库连接分发给 Game 和 Login。
3. 在 ServerZone 和 Game 配置一致的 `ZOMBIE_NOTICE_SYNC_SECRET` 或 `NoticeSyncSecret`，使用至少 32 字节的独立密钥。同步仅在可信网络内使用，内部接口不要暴露给公网。管理接口使用现有 `GameAdminHttpSecret`，只由后台和对应服务端配置，禁止下发到客户端。
4. 在 Game 设置 `NoticeServerZoneUrl`，在 GameAdmin 设置 `GameServers:ServerZoneUrl`。同机默认均指向 `http://127.0.0.1:19090/`。ServerZone 从 `Configs/Csvs/HttpServerZone.csv` 读取各区 `ID`、`HttpWebsite`。核对双向可达，尤其注意测试配置不要指向正式区服。若设置了 `GatewayMode=true`，须另行提供直达 Game 的内部 HTTP 入口。
5. 部署 GameAdmin，再发布 Unity 的热更代码、场景、面板和资源。客户端 `Assets/Resources/ServerIntegrationConfig.json` 的 `NoticeUrl` 填写完整公告地址，例如 `https://example.com/PullNotice`，可与 `ServerListUrl` 使用不同的域名或端口。用空 JSON 对象发起 POST，成功响应的 `code` 为 1。公告地址未配置或服务尚未就绪时，选服和登录仍然可用。
6. 用超级管理员打开 GameAdmin 的 `/notices`。先存草稿，预览后发布。测试指定服时关闭「登录前展示」，否则所有登录页访客都能看到。后台操作成功后，打开「区服同步」手动刷新查看实际确认状态。

本地启动脚本 [Start-ZombieServers.ps1](../tools/Start-ZombieServers.ps1) 为开发环境生成分角色配置。默认沿用本机 MySQL 开发凭据连接独立的全局库，并为同一轮 Game 和 ServerZone 生成同步密钥。使用 `-PrepareOnly` 只准备文件。单独部署时请自行提供上述连接和密钥，环境变量优先于配置文件。

## 内容与范围

- `zombie_global.notice` 同时保存正文和区服范围。全服用 `Scope=0`、`ServerIds=[]`，指定服用 `Scope=1` 和非空整数数组，例如 `[5,6]`。区服 ID 必须存在。
- 时间存 UTC，接口传 Unix 毫秒。开始时刻包含在展示期内，结束时刻不包含。结束时间留空为长期有效。发布维护公告不会改变服务器维护开关。
- 正文至少一段文字，允许在段落间插入多张客户端已有图片。填大小写完全一致的本地资源键，例如 `baoxiang`，不带路径或后缀。缺图只收起对应图片。单篇展示数据上限 16 KiB。
- 三个弹窗开关分别控制登录前、进服和在线期间的首次效。战斗、结算或其他阻塞界面结束后，客户端重新核对待弹公告。编辑错别字、重连或补发不产生新发布批次。需要重新提醒时，先下架再发布。
- `game_admin.notice_operation_log` 记录后台操作。请求超时先在操作记录中核对，避免重复发布。若公告已经被后续操作修改，可能无法从当前行恢复旧操作结果。

## 同步与排障

Game 启动后拉取本区完整列表。ServerZone 在启动、发布、修改、下架、生效及过期时通知相应区服。Game 分页取齐后才替换缓存并确认，空列表也要覆盖旧数据。已订阅的在线客户端收到 216 推送后用 214/215 刷新。没有变化时无需轮询。

首次通知未确认时，再按 1、3、10 秒的间隔尝试，最多发送 4 次。重试耗尽后检查双向地址、时钟和签名密钥，再在「区服同步」补发该区最新版本。只要求更新失败服时无需重新发布公告。

例如 5 服错过了 A，随后单发给 6 服的 B 不会更新 5 服。下一次全服或 5 服变更成功送达后，5 服将同时拿到仍有效的 A。若始终没有相关变更、补发或重启，旧缓存可能继续存在，已知结束时间到达后会被过滤。ServerZone 重启后，内存中的失败记录和重试次数清空，每区重新确认，历史操作日志保留。

本版按单个 ServerZone 和每区一个 Game 实例进行通知。确认仅表示目标进程已安装列表，不能推断玩家看过公告。
