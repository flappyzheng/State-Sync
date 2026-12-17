# 服务端引用（纯 .NET，无 Unity 依赖）

`Runtime/Core` 不依赖 UnityEngine（netstandard2.1，C# 9），可直接复用到 .NET 服务端。

## 方式一：ProjectReference

```xml
<ProjectReference Include="path/to/StateSync/Server~/StateSync.Core.csproj" />
```

## 方式二：链接源码

```xml
<Compile Include="path/to/StateSync/Runtime/Core/**/*.cs" LinkBase="StateSync/Core" />
```

## 源生成器（必须）

`[StateObject]` 依赖源生成器产出读写/事件代码，服务端工程在 csproj 里加：

```xml
<ProjectReference Include="path/to/StateSync/SourceGenerator~/StateSync.SourceGenerator.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

## 最小服务端示例

```csharp
var root = new StateRoot();
var player = root.Add(new PlayerState());

root.RequestFull();                               // 玩家进入 / 重连
if (root.TryBuildPatch(out var full)) Send(session, full);

// 命令执行完立即 Flush（保证客户端收到响应时状态已是最新）
player.Coin += 100;
if (root.TryBuildPatch(out var diff)) Send(session, diff);

// 兜底 tick（例如 100ms）：覆盖异步任务改数据（发奖、定时结算）
void FlushTick()
{
    if (root.TryBuildPatch(out var patch)) BroadcastPatch(patch);
}
```

## 与大厅/网关（Fantasy 等）集成

- 客户端命令通道（Req/Resp）保持不变：命令表达「意图 + 结果码」；
- 状态通过推送消息下发：`Game2C_LobbyStatePatch { bytes Body }`；
- 进厅/重连时 `RequestFull()` 发全量；
- 客户端版本断档时发 resync 命令，服务端 `RequestFull()`；
- AI skill 的 `references/server.md` 有完整协议与重连模式。
