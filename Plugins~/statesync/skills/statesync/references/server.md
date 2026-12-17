# 纯 .NET 服务端

## 1. 引用

```xml
<ProjectReference Include="path/to/StateSync/Server~/StateSync.Core.csproj" />
<ProjectReference Include="path/to/StateSync/SourceGenerator~/StateSync.SourceGenerator.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

或者把 `Runtime/Core/**/*.cs` 链接进现有服务端工程，再挂上生成器 Analyzer。Core 目标 netstandard2.1 / C# 9，无第三方依赖。

## 2. 最小服务器

```csharp
using StateSync;

public sealed class LobbyPlayer
{
    public readonly StateRoot Root = new StateRoot();
    public readonly PlayerState State;

    public LobbyPlayer()
    {
        State = Root.Add(new PlayerState());     // 注册顺序 = objectId（两端一致）
    }
}

// 玩家进入 / 重连
void OnEnter(LobbyPlayer p, Action<byte[]> sendPatch)
{
    p.Root.RequestFull();
    if (p.Root.TryBuildPatch(out var full)) sendPatch(full);
}

// 命令执行完立即 Flush
void OnCommand(LobbyPlayer p, Action<byte[]> sendPatch, Action<PlayerState> mutate)
{
    mutate(p.State);
    if (p.Root.TryBuildPatch(out var patch)) sendPatch(patch);
}

// 100ms 兜底 tick（异步发奖、活动结算等不在命令链路里的修改）
void OnTick(IEnumerable<LobbyPlayer> players)
{
    foreach (var p in players)
    {
        if (p.Root.TryBuildPatch(out var patch)) p.SendPatch(patch);
    }
}
```

## 3. 命令 + 状态（推荐架构）

| 方向 | 内容 | 形式 |
| --- | --- | --- |
| 客户端 → 服务端 | 写操作（购买/升级/上阵/领奖） | 命令 RPC：`{ Cmd, Mid, Payload }`，返回 `Code`（错误语义 + 幂等） |
| 服务端 → 客户端 | 状态变化 | 二进制差量补丁 `byte[]`（StateSync） |
| 进厅/重连/断档 | 全量状态 | `RequestFull()` + `TryBuildPatch` |

理由：错误码（碎片不足/等级上限）、幂等、等待结果必须靠命令；状态补丁只表达「结果」。
响应体不用再塞业务数据（客户端状态已是最新），只回 `Code` 即可。

## 4. 与 Fantasy 集成

- 命令通道：`C2Game_LobbyCommandRequestHandler` 收到命令 → 加账号/会话协程锁 → 执行命令改 `StateRoot` → `TryBuildPatch` → `session.SendToClient(new Game2C_LobbyStatePatch { Body = patch })`；
- 异步改数据（定时器、任务结算）由 100ms 兜底 tick 统一 Flush；
- 断档自愈：客户端发现 `patchVersion != localVersion + 1` → 发 `Cmd = Resync` → 服务端 `Root.RequestFull()`；
- 会话销毁：`LobbySession` 持有的 `StateRoot` 与文档随 Terminus 销毁一并清理。

## 5. 版本与顺序

- `StateRoot.Version` 每成功 `TryBuildPatch` 一次 +1；补丁头带 version；
- 同一 session 的命令要串行（协程锁 / 队列），避免并发 `await` 交错读写同一 `StateRoot`；
- 每个玩家独立一个 `StateRoot`（注册该玩家自己的状态对象）；多玩家房间也可以一个根 + 多个对象，只要两端注册顺序一致。

## 6. 多条补丁合并

- 同一帧内多次修改同一字段：脏位天然合并，`TryBuildPatch` 只发一次；
- 同一帧内多次 `TryBuildPatch`：每次返回一包（版本递增），按顺序发送即可；通常一帧只 Flush 一次。

## 7. 测试

用两个 `StateRoot`（source / target）在进程内跑完整链路：

```csharp
var source = new StateRoot();
var player = source.Add(new PlayerState());
source.RequestFull();
source.TryBuildPatch(out var full);
var target = new StateRoot();
var mirror = target.Add(new PlayerState());
target.ApplyPatch(full);

player.Coin = 999;
source.TryBuildPatch(out var diff);
target.ApplyPatch(diff);
Assert.Equal(999, mirror.Coin);
```

参考 `StateSync/Tests~/StateSyncVerify`（69 项断言）。
