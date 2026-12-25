# Unity 接入

## 1. 安装

`Packages/manifest.json`：

```json
{
  "dependencies": {
    "com.statesync.framework": "https://github.com/flappyzheng/State-Sync.git"
  }
}
```

- 本地开发：`"file:../../StateSync"`（相对 `Packages/` 目录）；
- 锁定版本：`#v1.0.0`；
- 或者整个 `StateSync` 目录拷到 `Packages/com.statesync.framework`，**保留 `.meta`**（尤其 `Analyzer/StateSync.SourceGenerator.dll.meta`，标签 `RoslynAnalyzer`，平台全部取消勾选）。

自己的 asmdef：

```json
{ "references": ["StateSync"] }
```

`StateSync.Runtime.asmdef` 无 UnityEngine 依赖（`noEngineReferences: true`），业务代码用 `using StateSync;` 即可。要求 Unity 2021.3+ / C# 9。

## 2. 状态类放哪

- 状态类（`[StateObject]`）**不要**放在 `Editor/` 或热更未引用的程序集；服务端与客户端最好共享同一份 `.cs` 源码（例如 Shared 目录链接到两端工程）。
- HybridCLR 热更：状态类是编译进热更 dll 的普通 partial 类，生成代码随编译产物走；源生成器在编译期运行，产物是普通 C# 代码，不依赖运行时反射。
- IL2CPP：无反射路径，不需要额外 `link.xml` 保留（生成代码直接调用）。

## 3. 接入传输（推荐与 NetSync/Fantasy 组合）

StateSync 只负责 `byte[]` 补丁，不绑定传输。Unity 侧两种常见接法：

### 通过 NetSync 的 `[Command]/[TargetRpc]` 或 WebSocket 自定义消息

```csharp
// 服务端：命令执行完立即下发
void OnLobbyCommand(NetConnection sender, string cmd, NetPayload payload)
{
    ApplyCommand(sender, cmd, payload);                 // 改 serverRoot 里的状态对象
    if (serverRoot.TryBuildPatch(out var patch))
        SendPatch(sender, patch);                       // 通过你的网络通道发给该玩家
}

// 客户端：收到补丁
void OnLobbyPatch(byte[] patch)
{
    clientRoot.ApplyPatch(patch);                       // 触发 UI 事件
}
```

### 通过 Fantasy 房间/大厅协议（大厅常用）

- 协议：`Game2C_LobbyStatePatch { bytes Body }`（把 `Body` 从 `string` 改成 `bytes`）；
- 客户端命令：`C2Game_LobbyCommandRequest { Cmd, Mid, Payload }`；服务端执行命令后 `TryBuildPatch` 推送；
- 100ms 兜底 tick 覆盖异步任务改数据；进厅/重连 `RequestFull()`。

## 4. UI 绑定方式

```csharp
// Mono 面板 OnEnable / 模型初始化时订阅，OnDisable / 销毁时取消
void Bind(PlayerState s)
{
    s.CoinChanged += OnCoinChanged;
    s.Roles.OnAdd += OnRoleAdded;
    s.Roles.OnRemove += OnRoleRemoved;
}

void OnCoinChanged(long newValue, long oldValue) => _coinText.text = newValue.ToString();
```

- 如果订阅时面板还没数据，先手动调用一次刷新函数（框架没有 immediate 回放，当前值直接读属性）。
- 事件在整包补丁应用后按字段顺序派发，handler 里读取其它字段不会读到半应用状态。
- 事件在 Unity 主线程触发（`ApplyPatch` 在哪个线程调用就在哪个线程派发）。

## 5. 与 Colyseus schema 迁移

- 现有 Colyseus schema 的字段编号（`[Type(index, ...)]`）可直接作为 `StateSync` 的 `fieldId`，服务端 `[Sync(id)]` 与客户端 schema 编号天然一致；
- 线格式即 StateSync `StateRoot` 补丁格式（flags/version/op、集合 mode 0/1、内联编码）；老 Colyseus schema 可渐进替换为 StateSync 状态类（`RollsRoyceServer` 服务端与客户端现已统一使用 StateSync）；
- 原 schema 的 `ArraySchema`/`MapSchema` 事件在 StateSync 对应 `SyncList`/`SyncMap` 的 `OnAdd / OnChange / OnRemove`（参数顺序：`SyncList` 为 `(index, item)` / `(index, old, new)` / `(index, item)`，`SyncMap` 为 `(key, value)` / `(key, old, new)` / `(key, value)`）；所有字段同时生成 `XxxChanged(newValue, oldValue)` 事件。

## 6. 注意事项

- `StateRoot` 属于一个玩家/房间，**不要**跨线程共享；Unity 主线程与网络回调在同一线程（NetSync/Fantasy 都是主线程 Pump）。
- 服务端每帧/每 100ms 调 `TryBuildPatch` 的根对象复用同一个 `StateRoot`，不要每次 Flush new。
- 客户端只创建一个镜像 `StateRoot`，收到补丁即 apply；断线重连后先清空本地事件订阅或复用对象，等待服务端全量覆盖。
