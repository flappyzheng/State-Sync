# 常见写法

## 1. 大厅玩家状态（标量 + 列表 + 字典）

```csharp
[StateObject]
public sealed partial class LobbyPlayerState
{
    private long _coin;
    private int _level;
    private SyncList<RoleState> _roles = new SyncList<RoleState>();
    private SyncMap<int, long> _shards = new SyncMap<int, long>();

    [Sync(1)] public long Coin { get => _coin; set => SetSync(1, ref _coin, value); }
    [Sync(2)] public int Level { get => _level; set => SetSync(2, ref _level, value); }
    [Sync(8)] public SyncList<RoleState> Roles { get => _roles; set => SetSync(8, ref _roles, value); }
    [Sync(10)] public SyncMap<int, long> Shards { get => _shards; set => SetSync(10, ref _shards, value); }
}
```

- 改金币：`player.Coin += 100;` → 补丁约 6~12 字节；
- 卡牌升级：`player.Roles[1].Level++; player.Roles.NotifyChanged();` → 只发该元素的变化字段；
- 碎片变化：`player.Shards[roleId] = count;` → 只发该键。

## 2. 碎片字典（`MapSchema<long>` 对应写法）

服务端：

```csharp
state.Shards[10001] = 5;          // 新增键 → OnAdd
state.Shards[10001] = 9;          // 修改键 → OnChange
```

客户端：

```csharp
state.Shards.OnAdd += (roleId, count) => RefreshCard(roleId, count);
state.Shards.OnChange += (roleId, oldCount, newCount) => RefreshCard(roleId, newCount);
```

注意：StateSync 不同步删除键；碎片消耗到 0 保持 key=0。

## 3. 列表增删与事件顺序

```csharp
// 服务端
state.Roles.Add(new RoleState { RoleId = 30001, Level = 1 });   // 尾部新增 → 整表下发
state.Roles.RemoveAt(0);                                         // 删除 → 客户端按索引对齐更新 + 尾部 OnRemove

// 客户端
state.Roles.OnAdd += (index, role) => { /* 新元素实例，可缓存引用 */ };
state.Roles.OnChange += (index, oldRole, newRole) => { /* 元素实例被替换或原地更新 */ };
state.Roles.OnRemove += (index, role) => { /* 移除 UI 项 */ };
```

对象列表全量/差量应用时**复用已有元素实例**原地 `ReadInline`（元素字段变化触发元素自己的 `XxxChanged`）；新增元素时才触发列表 `OnAdd`，尾部删除触发 `OnRemove`。
标量列表的 `OnChange(index, old, new)` 只在值变化时触发；对象列表元素原地更新时 `OnChange` 的 old/new 为同一个实例。

## 4. 命令 + 补丁（服务端）

```csharp
// 命令执行完立即 Flush，保证客户端收到响应时状态已是最新
int ExecuteUpgrade(LobbyPlayer p, int roleId)
{
    if (!p.CanUpgrade(roleId)) return ErrorCode.NoShard;
    p.State.Shards[roleId] -= 10;
    p.State.Roles[roleId].Level++;
    p.State.Roles.NotifyChanged();
    Flush(p);
    return 0;
}

void Flush(LobbyPlayer p)
{
    if (p.Root.TryBuildPatch(out var patch)) p.SendPatch(patch);
}
```

## 5. 版本连续性与 resync

```csharp
// 客户端
uint expected = clientRoot.Version + 1;
if (firstPatch || incomingVersion == expected) clientRoot.ApplyPatch(bytes);
else SendCommand(Cmd.Resync);   // 服务端：root.RequestFull()，下一包 flags=full 覆盖

// 服务端收到 Resync 命令
player.Root.RequestFull();
Flush(player);
```

首包通常是全量，`incomingVersion` 可能直接是任意递增后的值，首包不做连续性校验。

## 6. 离线回环验证（推荐先跑通）

```csharp
var source = new StateRoot();
var player = source.Add(new PlayerState());
var target = new StateRoot();
var mirror = target.Add(new PlayerState());

source.RequestFull();
source.TryBuildPatch(out var full);
target.ApplyPatch(full);
// 断言 mirror 与 player 全量一致

player.Coin = 999;
Assert.True(source.TryBuildPatch(out var diff));
Assert.True(diff.Length <= 8);
target.ApplyPatch(diff);
Assert.Equal(999, mirror.Coin);
```

模板见 `StateSync/Tests~/StateSyncVerify/Program.cs`。

## 7. 嵌套对象（单 ref 字段）

```csharp
[StateObject]
public sealed partial class ResourceState
{
    private long _coin;
    private long _diamond;
    [Sync(1)] public long Coin { get => _coin; set => SetSync(1, ref _coin, value); }
    [Sync(2)] public long Diamond { get => _diamond; set => SetSync(2, ref _diamond, value); }
}

[StateObject]
public sealed partial class PlayerState
{
    private ResourceState _resource = new ResourceState();
    [Sync(1)] public ResourceState Resource { get => _resource; set => SetSync(1, ref _resource, value); }
}
```

- 服务端 `player.Resource.Coin = 10` 不会自动置脏父字段（子对象不在 StateRoot）；改完调 `player.MarkFieldDirty(1)`，或直接 `player.Resource = new ResourceState { ... }` 触发 setter；
- 客户端 `player.Resource` 始终是同一个实例，字段事件走 `player.Resource.CoinChanged(newValue, oldValue)`。

## 8. 自定义事件回放（immediate）

框架不自动回放当前值；订阅时先手动刷新一次：

```csharp
void Bind(PlayerState s)
{
    UpdateCoin(s.Coin);
    s.CoinChanged += (newValue, _) => UpdateCoin(newValue);
}
```

## 9. 与 NetSync 共同使用

- 大厅/持久数据：StateSync（命令 + 状态差量）；
- 战斗实时表现：NetSync `[SyncVar]` / `[Command]` / `[ClientRpc]`；
- 两者可以共用同一个传输通道（各走各的消息类型），互不干扰。
