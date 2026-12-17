# Basic Sample

`PlayerState.cs` 定义了两个 `[StateObject]`，服务端和客户端共用：

```csharp
// 服务端
var serverRoot = new StateRoot();
var serverPlayer = serverRoot.Add(new PlayerState());
serverPlayer.Coin = 10000;
serverPlayer.Roles.Add(new RoleState { RoleId = 10001, Level = 1 });
serverRoot.RequestFull();
serverRoot.TryBuildPatch(out var full);          // 首包全量

// 客户端
var clientRoot = new StateRoot();
var clientPlayer = clientRoot.Add(new PlayerState());
clientPlayer.CoinChanged += (oldValue, newValue) => { /* 刷 UI */ };
clientPlayer.Roles.OnAdd += (role, index) => { /* 加列表项 */ };
clientRoot.ApplyPatch(full);

// 之后服务端改一个字段
serverPlayer.Coin = 999;
serverRoot.TryBuildPatch(out var diff);           // 6~12 字节
clientRoot.ApplyPatch(diff);                      // 触发 CoinChanged(10000, 999)
```

补丁 `byte[]` 通过任意传输发送（WebSocket / TCP / KCP / Fantasy 消息）。
