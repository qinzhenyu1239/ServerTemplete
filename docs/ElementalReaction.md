# 元素反应图鉴接入

客户端在战斗结算时上报 `SkillMgr.Singleton._recordedIds`，通过 `TowerDefence.Networking.Integration.ElementalReactionManager.Singleton` 查询当前角色的图鉴。上报值为 `ElementalReaction.ID`。

## 战斗内登记

反应技能释放后，`Buff_Mixture` 调用 `SkillMgr.AddId` 记录配置 ID。主线、噩梦和爬塔在首次提交结算前将这份列表去重并复制到本局请求，再清空技能列表。胜负面板无需传参或清空记录。

其他触发来源仍可调用 `ElementalReactionManager.Singleton.RecordTriggered(reactionId)`。没有进行中的战斗或结算列表已固定时，调用会被忽略。

战斗胜负均以游戏服接受结算为准。未有效结算的战斗和扫荡不会解锁条目。超时重试沿用首次上报列表。游戏服忽略配置中不存在的 ID，不推断其他反应。单次上报超过 256 项时忽略整份反应列表，原战斗结算继续。

## 读取进度

每次登录后的首次展示先等待查询成功。若查询失败，保留加载失败状态并允许重试，避免把尚未加载的数据展示为未解锁。

```csharp
var atlas = ElementalReactionManager.Singleton;
if (await atlas.RefreshAsync(cancellationToken))
{
    bool unlocked = atlas.IsUnlocked(reactionId);
    // 用 unlocked 刷新当前条目。
}
```

- `RefreshAsync()` 返回 `UniTask<bool>`。可传面板生命周期的取消令牌和用于区分请求的 `Guid`。同一时间只执行一个查询。
- `IsUnlocked(int reactionId)` 只读取当前缓存，不发包。刚登记的 ID 需等服务端确认后才生效。
- 通过 `UniEvent` 监听 `ElementalReactionChangedEvent`，收到通知后重新读取缓存。通知也会在缓存清空时发出，回调中无需再次查询。面板关闭时取消监听。
- `ElementalReactionRefreshEvent` 提供 `Request`、`Loading`、`Success` 和 `Error`。同一角色此前查过图鉴或有新增解锁时，断线重连会尝试恢复。退出或切换角色后重新按需查询。

## 发布顺序

1. 在目标游戏库执行 `sql/migrations/20261231_005_player_elemental_reaction.sql`。新库也可直接使用 `sql/zombie_game.sql`。
2. 发布游戏服，确认共享配置包包含 `elementalreaction.json`。使用独立网关转发游戏协议的环境应同步更新网关。登录服无需改动。
3. 更新客户端协议与业务代码，再接入触发调用和图鉴界面。

| PLAYER 协议号 | 内容 |
| --- | --- |
| 130、160 | 结算请求字段 15 为 `triggeredReactionIds`，传本局触发列表 |
| 131、161 | 结算响应字段 15 为 `newlyUnlockedReactionIds`，只返回本局新增列表 |
| 219 | `ReqGetElementalReaction` 为空请求，由游戏服会话确定角色 |
| 220 | `ResGetElementalReaction` 返回 `status`、`errorMessage`、`unlockedReactionIds` |
