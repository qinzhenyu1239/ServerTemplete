---
name: zombie-ui-network-template
description: Build or refactor protocol-driven TowerDefence UI using direct UI-to-Manager calls, Network transport, and UniFramework result events. Use for gameplay panels and MainInterface features in D:\Zombie_Client\TowerDefence.
---

# 僵尸项目客户端事件模板

客户端为 `D:/Zombie_Client/TowerDefence`，服务端为本技能所在仓库。TowerDefence 当前代码、资源和场景结构是唯一实现依据。

## 两项必需模式

1. 使用 UI → Manager → Network 分层。Network 复用 TowerDefence 的 SessionNetwork；不新增传输层。
2. UI 直接调用 Manager 的公开业务方法发起查询和写操作，Manager 调用 Network。Manager 通过 UniEvent 发布加载、成功、失败或清空事件，UI 监听结果更新展示。禁止用请求事件代替 UI 对 Manager 的方法调用。UI 不直接调用 Network，Manager 不持有 UI 组件引用。

## 实施基准

先读取目标项目当前调用链与协议；路径失效时用 `rg` 定位，不沿用其他客户端的旧路径。TowerDefence 现有基础设施在 `Assets/Rogue/Scripts/HotUpdate`：`Game/Shared/Network/SessionNetwork.cs`、`UI/UIMgr.cs`、`UI/IUIPanel.cs`。完整本项目示例为 `Game/PlayerBasicInfo` 与 `UI/Panel/PlayerBasicInfo`。

`Start` 场景的主界面功能直接挂在序列化层级 `Start/Canvas/MainInterface ` 下；`MainInterface ` 名称末尾有空格，查找和修改 YAML 时必须保留。功能入口按钮、红点和面板应按现有层级直接写入 `Assets/Scenes/Start.unity`，并由 `MainInterface.cs` 持有序列化引用和接线。

## Unity 资源必须直接生成

- 禁止新增、修改或临时创建 `Editor` 目录下的 C# 文件、`MenuItem`、Prefab Builder、场景 Builder、资源生成器及其他 Unity Editor 执行脚本。
- Prefab、Scene、`.meta` 和序列化引用必须直接生成或直接修改目标文件；优先复制项目中结构相近的现有资源并保留其 YAML 结构，再按实际组件、fileID、GUID 和引用关系修改。
- 新资源的 GUID 必须一次生成并写入对应 `.meta`，所有引用方使用同一 GUID。修改前先读取相关脚本 `.meta`、资源 `.meta` 和相近 Prefab/Scene，确认脚本 GUID、组件结构及序列化字段。
- 不得为了生成资源而启动 Unity 批处理模式或让 Unity 执行生成菜单。Unity 只用于导入、编译和验证已经直接写好的资源。
- 如果目标资源无法安全地直接生成，停止资源写入并说明缺少的 GUID、序列化结构或参考资源；不能用 Editor 脚本绕过该限制。

## 职责和生命周期

- UI 在 Awake 绑定按钮、OnDestroy 解绑，OnEnable 订阅、OnDisable 退订。OnSHow 初始化并直接调用 Manager 的查询方法。UI 仅保存展示和请求匹配所需的短期状态。
- Manager 在功能初始化时注册会话事件，销毁时退订。初始化必须幂等，确保 UI 调用前已就绪。Manager 保存权威资料快照及请求状态。
- 使用 UniFramework.Event 发送结果，不创建事件总线。UI 调用 Manager 时传入唯一请求标识和取消令牌，结果事件带同一标识。会话级清空事件广播所有面板，单次结果只能更新匹配请求的面板。
- Network 只构造协议、调用 SessionNetwork、接收响应并设置超时与取消，不保存 UI 或全局业务状态。
- 关联面板、账号、连接和功能生命周期取消令牌。隐藏面板取消自己的读请求；注销、断线、切换连接清空快照。检查账号及连接代次，旧响应不得写入新会话。
- 加载期间禁用相关按钮，Manager 拒绝重复请求；错误必须通过结果事件恢复 UI。写请求的取消及重试规则以服务端幂等契约为准，不能机械套用读请求。
- 需要重连恢复的写请求必须在发送前把操作类型、参数和 UUID 持久化到 `UniversalStorage`。成功收到匹配 UUID 的响应后才能删除；断线、进程退出或超时不得生成新 UUID 覆盖它。
- 重连认证成功后的恢复顺序固定为：用原 UUID 重放待完成写请求，查询最新状态，完成恢复，再广播认证完成事件。恢复期间不允许 UI 发起同类写请求，旧连接响应不得清除新会话的待处理操作。
- 服务端在认证响应中提供自动业务的 `changed now` 字段时，客户端只依据该字段决定是否自动打开面板；查询到今天已完成不等同于本次刚完成。面板真正激活后再确认已消费自动打开信号。

## 验证

核对协议号、字段类型、服务端语义，编译实际 TowerDefence 项目及相关测试，不编译 MiaoWu 作为替代。验证重复点击、关闭、超时、注销、断线、重连及过期响应。确认 UI 直接调用 Manager，Manager 通过 UniEvent 返回结果，无请求事件、重复订阅、悬空监听或 UI 直连 Network。检查本次差异中没有新增或修改任何 Editor 脚本，Prefab、Scene、`.meta` 与序列化引用均为直接写入。按 show-code-diffs 要求保留已有改动，提供完整实际差异及验证限制。
