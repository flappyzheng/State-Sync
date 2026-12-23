# StateSync

Colyseus Schema 风格的状态同步框架（Unity UPM 包 + 纯 C# 核心可用于 .NET 服务端）。

面向**单人、低频、可靠有序**的状态同步场景：大厅 / 玩家持久数据 / 背包 / 卡牌 / 任务 / 房间列表等。

- `[StateObject]` + `[Sync(fieldId)]`：属性驱动的状态类，两端共用同一份类定义；
- 改属性即标脏（`SetSync` 值相等不置脏），`TryBuildPatch` 只下发变化字段的二进制差量；
- `SyncList<T>` / `SyncMap<TKey, TValue>`：集合自动标脏、服务端元素级/键级差量下发，客户端复用原实例并触发 `OnAdd / OnChange / OnRemove`；
- 源生成器（Roslyn）：为零反射生成全部读写/差量/克隆代码与全字段 `XxxChanged` 事件，`partial` 类即用；
- 补丁格式：`flags(1B) + version + op*`（varint/zigzag，改一个 `long` 字段约 6~12 字节）；支持全量重发（`RequestFull`）做重连/版本断档自愈；
- 与传输层无关：`byte[]` 补丁可走 WebSocket、TCP、KCP（NetSync）、Fantasy 消息、HTTP 或本地回环。

## 安装（UPM，已内置编译好的源生成器）

目录：https://github.com/flappyzheng/State-Sync

`Packages/manifest.json` 加一条：

```json
"com.statesync.framework": "https://github.com/flappyzheng/State-Sync.git"
```

- 本地开发：`"file:../相对路径/StateSync"`（相对 `Packages/` 目录）
- 锁定版本：`"https://github.com/flappyzheng/State-Sync.git#v1.0.0"`

或把整个 `StateSync` 目录拷到 `Packages/com.statesync.framework`（保留 `.meta`，尤其 `Analyzer/StateSync.SourceGenerator.dll.meta`，带 `RoslynAnalyzer` 标签）。

自己的 asmdef 加 `"references": ["StateSync"]`。要求 Unity 2021.3+ / C# 9。

> **使用 AI 助手？** 把 `Plugins~/statesync/README.md` 里的一句提示词发给任意 Agent 自动安装 skill。

## 快速开始

### 1. 定义状态类（服务端与客户端共用）

```csharp
using StateSync;

[StateObject]
public sealed partial class PlayerState
{
    private long _coin;
    private string _name = "";
    private SyncList<RoleState> _roles = new SyncList<RoleState>();
    private SyncMap<int, long> _shards = new SyncMap<int, long>();

    [Sync(1)] public long Coin { get => _coin; set => SetSync(1, ref _coin, value); }
    [Sync(2)] public string Name { get => _name; set => SetSync(2, ref _name, value); }
    [Sync(3)] public SyncList<RoleState> Roles { get => _roles; set => SetSync(3, ref _roles, value); }
    [Sync(4)] public SyncMap<int, long> Shards { get => _shards; set => SetSync(4, ref _shards, value); }
}

[StateObject]
public sealed partial class RoleState
{
    private int _roleId;
    private int _level;

    [Sync(0)] public int RoleId { get => _roleId; set => SetSync(0, ref _roleId, value); }
    [Sync(1)] public int Level { get => _level; set => SetSync(1, ref _level, value); }
}
```

### 2. 服务端（权威状态）

```csharp
var root = new StateRoot();
var player = root.Add(new PlayerState());   // 注册顺序 = objectId，两端必须一致

player.Coin = 10000;
player.Roles.Add(new RoleState { RoleId = 10001, Level = 1 });
player.Shards[10001] = 5;

root.RequestFull();                         // 进厅/首包全量
if (root.TryBuildPatch(out var full)) SendToClient(full);

// 之后任意修改 → 只下发变化字段
player.Coin = 999;
if (root.TryBuildPatch(out var diff)) SendToClient(diff);   // 6~12 字节
```

### 3. 客户端（镜像 + 事件）

```csharp
var root = new StateRoot();
var player = root.Add(new PlayerState());

player.CoinChanged += (newValue, oldValue) => UpdateCoinUI(newValue);
player.Roles.OnAdd += (index, role) => AddRoleUI(role);
player.Roles.OnRemove += (index, role) => RemoveRoleUI(role);
player.Shards.OnChange += (key, oldValue, newValue) => UpdateShardUI(key, newValue);

root.ApplyPatch(bytes);                     // 收到服务器补丁；事件在整包应用完后派发
```

## 支持的类型

| 字段类型 | 说明 |
| --- | --- |
| `bool` / `int` / `long` / `float` / `double` / `string` / `enum` | 标量，值相等不置脏；生成 `XxxChanged(newValue, oldValue)` 事件 |
| `SyncList<T>`（T 为标量或 `[StateObject]`） | 列表；服务端元素级差量，客户端复用实例并触发 `OnAdd(index, item) / OnChange(index, old, new) / OnRemove(index, item)`；内容更新同时触发字段 `XxxChanged(newValue, oldValue)` |
| `SyncMap<TKey, TValue>`（TKey 为 `int`/`string`，TValue 为标量或 `[StateObject]`） | 字典；服务端键级差量，客户端触发 `OnAdd(key, value) / OnChange(key, old, new) / OnRemove(key, value)`；内容更新同时触发字段 `XxxChanged(newValue, oldValue)`；只同步增/改，不删键 |
| 单个 `[StateObject]` 类型属性 | 嵌套对象，整块内联编码，客户端原地更新；子树字段更新触发字段 `XxxChanged(newValue, oldValue)` |

所有 `[Sync]` 字段（标量、嵌套对象、`SyncList`、`SyncMap`）都会生成 `XxxChanged` 事件，参数顺序统一为 `(newValue, oldValue)`；嵌套对象/集合字段更新时 new/old 为同一个原地复用实例。

`fieldId` 取 0~255，可留空洞（例如复用 Colyseus schema 的 `[Type(index)]`，两边号码相同即可）。

## 集合置脏规则

- `SyncList` / `SyncMap` 的 `Add / Remove / Clear / 索引赋值` 自动置脏所属字段（`StateRoot.Add` 与 setter 都会绑定 owner）；
- 修改**列表元素对象自己的字段**（如 `player.Roles[1].Level = 6`）不会自动传到父字段，改完调用：
  ```csharp
  player.Roles[1].Level = 6;
  player.Roles.NotifyChanged();   // 等价于 player.MarkFieldDirty(fieldId)
  ```
- 元素带嵌套集合（如 `RoleState.Tags`）同理：改完 `player.Roles.NotifyChanged()`，元素级差量会只发变化部分。

## 事件与补丁应用

- 客户端 `XxxChanged` / `OnAdd` / `OnChange` / `OnRemove` 在 `StateRoot.ApplyPatch` 应用整包成功后**按顺序**派发（handler 看到的是完整新状态）；
- `ApplyPatch(bytes, beforeDispatch)` 可在整包落地后、事件派发前把最新状态投影到其它系统（例如 ECS 组件）；
- 应用补丁期间（`SyncDispatch.IsApplying`）不会把客户端对象标脏；`SyncDispatch.Batch(Action)` / `SyncDispatch.Silent(Action)` 供自定义传输（如 JSON 快照）对齐批量/静默语义；
- 截断/非法包抛 `InvalidDataException`，半截状态不会触发事件；
- 版本连续性：`StateRoot.Version` 是补丁版本号；客户端收到断档版本时可发 resync 命令，服务端 `RequestFull()` 重发全量。

## 目录结构

```
StateSync/
  package.json
  Runtime/
    StateSync.Runtime.asmdef (assembly name: StateSync, no engine references)
    Core/                 同步核心：SyncObject / StateRoot / SyncList / SyncMap / SyncWriter / SyncReader
  Analyzer/
    StateSync.SourceGenerator.dll (+ .meta RoslynAnalyzer)
  SourceGenerator~/       源生成器源码（Roslyn 4.3，netstandard2.0）
  Server~/                StateSync.Core.csproj（netstandard2.1，纯 .NET 服务端引用）
  Tests~/StateSyncVerify  纯 .NET 验证工程（dotnet run -c Release）
  Samples~/Basic          示例状态类
  Plugins~/statesync/     AI skill 安装说明 + skill 文件
```

## 与 Colyseus Schema 的关系

数据模型与编码思路参考 Colyseus Schema：字段索引对齐、全量/差量补丁、引用对象平铺、数组/字典复用原实例并按变化触发事件。区别：

- 运行时零反射：由 Roslyn 源生成器在编译期生成全部读写与事件代码（不建 change tree）；
- 不依赖 Colyseus 运行时，纯 C#，可直接用于 .NET 服务端与 Unity 客户端；
- 集合支持元素级/键级差量（`WriteInlineChanged` + shadow 快照），不只是整表替换。

## 验证

```bash
cd StateSync/Tests~/StateSyncVerify
dotnet run -c Release
# StateSync verify: 96 passed, 0 failed
```

覆盖：全量/标量差量/无变化不发包/空洞 fieldId、对象列表元素差量+增删回落、标量列表/字典/对象字典事件与差量、元素内嵌套集合、全字段 `Changed` 事件、`NotifyAllFields`、`Batch`/`Silent`（含静默不置脏）、事件延迟派发与顺序、截断/非法包拒绝、多字段同对象、全量重发版本、未初始化容器、派生类继承事件。
