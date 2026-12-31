# 账号登录、登出与连接超时

## 从封面到选服

封面点击进入游戏或个人中心时，`LoginManager` 先尝试复用当前会话，再尝试自动登录。缺少有效凭据时打开登录页。注册成功后回填账号、清空密码，玩家确认登录后才获取会话。进入游戏仍需选服，个人中心关闭后回封面。公告可在登录前查看。

账号协议沿用 AUTH 模块 101 和原有命令号。HTTP 请求为 22 字节业务头与 Protobuf 消息组合后转 Base64，HTTP 响应为二进制业务包。字段编号以 `GameServer/src/Game/Datas/Messages/AuthMessage.cs` 为准。

| 调用 | 请求 / 响应 | 请求字段 | 成功结果 |
| --- | --- | --- | --- |
| HTTP `/ReqRegisterUser` | 3 / 4 | `uname`、`upwd`、`channal` | 仅注册，密码确认由客户端校验 |
| HTTP `/ReqUserLogin` 手动 | 1001 / 1002 | `uname`、`upwd` | 返回账号和两种凭据，账号不存在时不建号 |
| HTTP `/ReqUserLogin` 自动 | 1001 / 1002 | `accountId`、`refreshToken` | 返回同一账号和新凭据，七天重新计时 |
| HTTP `/ReqIssueGameTicket` | 1003 / 1004 | `accessToken`、`serverId` | 获取一次性进服票据 |
| TCP `ReqGameAuthenticate` | 1005 / 1006 | `gameTicket`、`serverId`、`clientVersion` | 通过游戏服鉴权 |
| HTTP `/ReqUserLogout` | 1008 / 1009 | `accessToken`、`accountId`、`refreshToken` | 撤销对应会话和免登录资格 |
| HTTP `/ReqChangePassword` | 1012 / 1013 | `accessToken`、`oldPassword`、`newPassword` | 修改当前账号密码并撤销旧凭据 |
| HTTP `/ReqCancelAccount` | 1014 / 1015 | `accessToken`、`password` | 逻辑注销，永久保留账号名和游戏数据 |

`ReqUserLogin` 的账号密码和自动登录字段互斥。成功时 `ResUserLogin` 返回 `status=1`、`uinfo`、`accountIdOrOpenId`、`accessToken`、`refreshToken`、`refreshTokenExpiresAtUnixSeconds` 和 `accessTokenExpiresAtUnixSeconds`。两个时间均为 UTC Unix 秒，账号 ID 使用 64 位整数。

错误码包括账号不存在 `-110`、密码错误 `-105`、账号已注册 `-104`、输入无效 `-103`、账号冻结 `-101` 和凭据失效 `-108`。申请票据返回 `-108` 时，客户端只尝试一次自动登录并重新申请。自动登录凭据失效时回手动登录，网络异常可重试。

## 七天免登录

登录服在 `zombie_auth.account` 中仅保存当前免登录凭据的 SHA-256 摘要和 UTC 到期时间。自动登录以账号 ID、有效期和旧摘要为条件更新这两个字段。手动或自动登录成功都会替换旧凭据，即使没有选服也重新计时。新设备登录后，旧设备的自动登录或延迟退出都不能替换新凭据。

短期访问令牌默认 30 分钟，游戏票据默认 60 秒。关闭游戏不会主动登出。Windows 客户端用 DPAPI，Android 用 Keystore 保护本机免登录凭据，其他平台只保留本次运行的凭据。客户端不保存密码。若服务端已完成轮换但响应丢失，客户端手里的旧凭据会失效，需要重新输入密码。

## 个人中心

切换列表包含当前账号在内的最近五个账号，按登录服地址隔离，按账号 ID 去重。Windows 和 Android 加密保存列表及各账号的凭据，首次读取时迁移原有单账号记录。切换时先用目标账号的凭据请求 `ReqUserLogin`，需要密码时锁定目标账号名。成功后断开旧连接并清理旧账号状态。切换不调用退出接口，原账号保留原有的免登录期限。客服入口打开可关闭的空白页。

改密和注销仅由登录服提供。请求字段按上表从 1 顺序编号，均为字符串。响应字段 1 为 `int status`，字段 2 为可选的 `string errorMessage`。账号身份由当前会话确定。原密码错误返回 `-105`，新旧密码相同返回 `-134`，已注销返回 `-135`，冻结仍返回 `-101`。令牌无效时最多自动登录一次，超时不自动重放写请求。

- 改密需在客户端确认两次新密码一致。成功提示确认后打开登录页，回填账号名并清空密码。
- 注销需确认并输入当前密码。服务端将 `account.status` 置为 `2`，记录 UTC 时间 `cancelled_at`，保留 UID、账号名和各区角色进度。普通注册和游客转正都不能复用该名称。客户端移除该账号的最近登录记录。
- 两种操作均在账号变更时清空免登录摘要及到期时间，撤销访问会话，通知各区拒绝旧票据并断开旧连接。游戏服收到通知前可能存在短暂延迟。

## 主动退出

个人中心和选服页共用 `LoginManager.Singleton.LogoutAsync()`。先清除当前账号的本机登录凭据和回填值、停止连接和重连，再向登录服确认退出。个人中心退出后打开空白登录页，不自动选择其他账号。断网时仍完成本机退出，界面提示服务端未确认。

- 只有登录服开放 `POST /ReqUserLogout`。
- 请求保留字段 1 `accessToken`，新增字段 2 `accountId` 和字段 3 `refreshToken`。有免登录凭据时优先按账号 ID 和摘要撤销，即使访问令牌过期或登录服重启也可退出。仅传有效的旧版访问令牌时，只有当前会话可以撤销其关联的免登录资格。
- 响应 `ResUserLogout.status` 为字段 1，`errorMessage` 为字段 2。
- `OK` 表示已完成撤销，当前没有待确认通知。`SystemErr` 加 pending 文案表示凭证已撤销，通知仍在重试。
- `AccountIsNotLogin` 表示 token 未知或已过期。客户端仍完成本地退出。

登录服复用 cmd 1007 签名失效通知，以更高版本的撤销标记阻止旧票据鉴权。
旧会话的重复通知不会关闭更新版本的新连接。重试只更新时间戳、nonce 和签名。

## 时间与清理

- 单个通知 HTTP 超时 2 秒，多目标并行通知。
- 首次失败后等待 1、2、5 秒，之后每 10 秒重试，仅处理未确认目标。
- 已完成记录保留至访问令牌到期，至少保留一个票据有效期，供重复登出返回同一结果。未确认的通知再多重试一个票据有效期，到期仍失败时写入错误日志并删除任务。
- 客户端未能确认退出时提示“本机已退出，服务器未确认”。
- `GameConnectionIdleTimeoutSeconds` 默认 60，`GameConnectionCheckIntervalSeconds` 默认 5，必须是正整数。
- 已鉴权直连 TCP 连续没有有效请求达到阈值后关闭，默认正常运行下约 60～65 秒。
- 心跳和正常业务请求均刷新单调计时；非法包不刷新。关闭前再次检查活动时间和连接身份。
- 原有未鉴权连接 10 秒超时继续保留。超时只清理连接，不撤销 accessToken。

普通退出和改密的通知任务保存在内存中，登录服重启会丢失尚未发出的通知。已写入数据库的变更仍然有效。若退出请求没有到达登录服，服务端的免登录凭据仍依靠到期或再次登录替代。

账号注销另有重启恢复机制。登录服的 `Data/PendingAccountCancellations/` 目录必须可写，升级时保留。待处理标记文件只以账号 ID 命名，不包含密码或令牌。服务启动按注销时间复核是否已提交，补发未确认的通知，全部收到确认后移除标记。
WebSocket、网关和对局规则未纳入此次改动。

## 更新和验证

1. 在 `zombie_auth` 上依次执行 `sql/migrations/20261231_003_account_refresh_token.sql` 和 `sql/migrations/20261231_004_account_cancelled_at.sql`。已完成前者时仅执行后者。全新安装或完整升级使用 `sql/zombie_game.sql`。升级前确认历史状态值 2 未作他用。
2. 登录服和客户端配套更新。旧版封面注册只做本地校验，无法在新版登录服创建账号。新版客户端要求登录响应带上两个到期时间和免登录凭据。
3. 协议变更后执行 `node tools/GameProtocolGenerator/Export-LoginProtocol.mjs` 更新 Unity 消息。客户端测试脚本为 `Tools/Protocol/Test-Login.ps1`。
4. 服务端的 `AuthLoginTests` 覆盖注册、凭据轮换、到期、并发登录和退出。数据库用例沿用 `GACHA_RUN_DATABASE_TESTS=1` 和 `GACHA_DB_CONFIGURATION_PATH`，在本地测试实例创建并清理独立临时库。

运行 `dotnet test GameServerTests/GameServerTests.csproj --filter "Category!=Database&Category!=Performance"`。
`LogoutAndTcpLifecycleTests` 覆盖撤销、幂等、多目标重试、通知超时、任务截止、旧票据拒绝、
旧退出事件保护新连接，以及有效/无效数据对空闲计时的影响。

Unity 运行时验收：正常登录后调用登出、重复点击、断网后登出、选服期间登出、重新登录。
确认返回登录入口、异常提示显示、不会自动重连，普通断线仍可重连。
