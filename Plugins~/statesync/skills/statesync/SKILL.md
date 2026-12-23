---
name: statesync
description: StateSync 属性驱动的状态同步框架（Unity UPM 包 com.statesync.framework + 纯 .NET Core，Colyseus Schema 风格）：[StateObject]/[Sync(fieldId)]、SyncList<T>/SyncMap<TKey,TValue>、StateRoot 全量/差量二进制补丁、自动脏标记、源生成器零反射读写与 Changed/OnAdd/OnChange/OnRemove 事件、版本断档 RequestFull 全量重发。适用于大厅、玩家持久数据、背包、卡牌、任务、房间列表等“单人、低频、可靠有序”的状态同步。只要项目引用了 com.statesync.framework、asmdef 引用了 StateSync，或代码里出现 StateSync、[StateObject]、[Sync(、StateRoot、SyncList、SyncMap、TryBuildPatch、ApplyPatch，就使用这个 skill——包括安装接入、设计状态类、服务端权威状态与客户端镜像、接入 Fantasy/WebSocket/TCP/KCP 任意传输、排查“字段没同步/事件不触发/编译报 STATESYNC00x”、性能优化；用户说 StateSync、“状态同步/差量同步/Colyseus schema”时也使用。
---

# StateSync

StateSync 是一个 Colyseus Schema 风格、但**运行时零反射**的状态同步框架：用 `[StateObject]` + `[Sync(fieldId)]` 声明状态类，属性赋值自动标脏，`StateRoot.TryBuildPatch` 只下发变化字段的二进制差量；客户端用同一份类定义 `ApplyPatch` 并触发字段/集合事件。核心 `Runtime/Core` 不依赖 Unity，可直接复用到 .NET 服务端。细节按第 11 节索引读 `references/`。

## 1. 思维模型（先记住这 6 条）

1. **服务器权威，客户端只消费**。服务端改状态对象属性；客户端只调 `ApplyPatch`，不要在客户端改属性（下次补丁会被覆盖）。
2. **同一份状态类两端共用**。服务端和客户端各自 `new` 同名的 `partial class`，用相同的注册顺序 `root.Add(...)`；服务端写，客户端读。
3. **`[Sync(id)]` 的 id 是协议**。fieldId 两端必须一致（0~255，可留空洞）；属性 setter 必须调用 `SetSync(id, ref _field, value)`（编译期校验）。
4. **写属性即标脏**。`player.Coin = 999;` 值变了自动标脏、值相等不置脏；不用手写 MarkDirty。
5. **集合内容变化**：`SyncList` / `SyncMap` 的 `Add / Remove / Clear / 索引赋值` 自动标脏；但**改元素对象自己的字段**（`player.Roles[1].Level = 6`）后要调 `player.Roles.NotifyChanged()`（或 `player.MarkFieldDirty(fieldId)`）。
6. **事件在整包应用后派发**。客户端 `XxxChanged(new,old)` 与集合 `OnAdd/OnChange/OnRemove` 在 `ApplyPatch` 全部应用成功后按顺序触发，handler 看到的是完整新状态；应用期间不会把客户端对象标脏。

## 2. 安装 / 接入

### Unity（UPM，内置源生成器，无需额外依赖）

`Packages/manifest.json` 的 `dependencies` 加一条（三选一）：

```json
"com.statesync.framework": "https://github.com/flappyzheng/State-Sync.git"
```

- 本地开发：`"file:../相对路径/StateSync"`（相对 `Packages/`）
- 锁定版本：`"https://github.com/flappyzheng/State-Sync.git#v1.0.0"`

或把整个 `StateSync` 文件夹拷到 `Packages/com.statesync.framework`（保留全部 `.meta`，尤其 `Analyzer/StateSync.SourceGenerator.dll.meta`）。自己的 asmdef 加 `"references": ["StateSync"]`。要求 Unity 2021.3+ / C# 9。

### 纯 .NET 服务端

- `ProjectReference Include="path/StateSync/Server~/StateSync.Core.csproj"`（netstandard2.1，C# 9），或把 `Runtime/Core/**/*.cs` 链接进工程；
- 源生成器：`ProjectReference Include="path/StateSync/SourceGenerator~/StateSync.SourceGenerator.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false"`；
- 服务端与客户端共享同一份状态类源码。

## 3. 最小可用示例

```csharp
using StateSync;

// 状态类：只写属性与 backing field，读写/事件/差量/克隆全部由生成器补上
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

```csharp
// 服务端
var serverRoot = new StateRoot();
var serverPlayer = serverRoot.Add(new PlayerState());   // 注册顺序 = objectId
serverPlayer.Coin = 10000;
serverPlayer.Roles.Add(new RoleState { RoleId = 10001, Level = 1 });
serverPlayer.Shards[10001] = 5;

serverRoot.RequestFull();
if (serverRoot.TryBuildPatch(out var full)) SendToClient(full);   // 首包/重连全量

serverPlayer.Coin = 999;
if (serverRoot.TryBuildPatch(out var diff)) SendToClient(diff);   // 6~12 字节差量

// 客户端
var clientRoot = new StateRoot();
var clientPlayer = clientRoot.Add(new PlayerState());   // 相同注册顺序

clientPlayer.CoinChanged += (newValue, oldValue) => UpdateCoinUI(newValue);
clientPlayer.Roles.OnAdd += (index, role) => AddRoleUI(role);
clientPlayer.Roles.OnRemove += (index, role) => RemoveRoleUI(role);
clientPlayer.Shards.OnChange += (key, oldValue, newValue) => UpdateShardUI(key, newValue);

clientRoot.ApplyPatch(bytes);   // 收到服务器补丁；事件在整包应用完后派发
```

## 4. 开发流程（推荐顺序，agent 照此推进）

1. **先分清「命令」与「状态」**：写操作（购买/升级/上阵）走命令 RPC（带错误码与幂等）；结果写进状态对象，客户端 UI 只读状态 + 订阅事件。
2. **设计状态类**：一个持久数据域 = 一个 `[StateObject] partial class`；只把客户端要显示的状态放 `[Sync]`；若复用已有 Colyseus schema，fieldId 直接沿用 `[Type(index)]` 的数字。
3. **写属性模板**：`private T _x;` + `[Sync(id)] public T X { get => _x; set => SetSync(id, ref _x, value); }`；集合字段用 `SyncList<T>` / `SyncMap<TKey,TValue>` 并初始化。
4. **接入 StateRoot**：服务端与客户端以**相同顺序** `root.Add(...)`；首次发送/重连 `RequestFull()`；命令执行完立即 `TryBuildPatch`，再加 100ms 兜底 tick 覆盖异步改数据。
5. **客户端订阅事件**：标量用 `XxxChanged`，列表用 `OnAdd/OnChange/OnRemove`，字典用 `OnAdd/OnChange/OnRemove`；写 UI 更新逻辑。
6. **先离线验证**：用两个 `StateRoot` 做「改值 → TryBuildPatch → ApplyPatch」回环（模板见 `references/recipes.md` 第 6 节），确认字节数小、事件对，再接入传输/Unity。

## 5. 核心规则与常见坑

**类型支持**
- 标量：`bool` / `int` / `long` / `float` / `double` / `string` / `enum`；所有 `[Sync]` 字段生成 `XxxChanged(new, old)` 事件。
- 列表：`SyncList<T>`（T 为标量或 `[StateObject]`）；字典：`SyncMap<TKey, TValue>`（TKey 为 `int`/`string`，TValue 为标量或 `[StateObject]`）；嵌套对象：单个 `[StateObject]` 类型属性（整块内联，客户端原地更新）。
- 不支持 `List<T>` / `Dictionary<K,V>` / 嵌套集合类型直接当属性（报 `STATESYNC004`），请换 `SyncList` / `SyncMap`。
- 字典只同步**新增与修改**，不同步删除键（键集合只增不减的业务）；数组按索引对齐：尾部增删触发 `OnAdd/OnRemove`，中间插入/删除表现为后续索引的 `OnChange`。

**服务端语义**
- `StateRoot.Add` 注册顺序即 objectId；两端注册的对象数量/顺序必须一致，中途不要增删根对象。
- 标量改属性即脏；集合 `Add/Remove/Clear/索引赋值` 即脏；**改元素对象字段后调 `list.NotifyChanged()`**（或 `obj.MarkFieldDirty(fieldId)`）。
- `TryBuildPatch(out bytes)` 没变化返回 false，不要发包；`RequestFull()` 强制下一包全量。
- 全量/差量对解释器等价；差量里集合元素/键只发改动部分（shadow 快照对比）。
- 数据模型允许 fieldId 空洞（例如只用了 1/3/4）；生成代码按 `[Sync]` 列表写，不会写空洞。

**客户端语义**
- 客户端 `ApplyPatch` 触发事件且不置脏；不要自己调 `TryBuildPatch`。
- 集合应用补丁时**复用同一个实例**（`SyncList`/`SyncMap` 不换引用），事件订阅不会失效。
- 版本连续性：`root.Version` 与补丁里的 version 一致；客户端收到不连续版本时发 resync 命令，服务端 `RequestFull()` 重发全量（框架不自动重传历史）。
- 截断 / 越界 objectId / fieldCount=0 / 未知 fieldId 抛 `InvalidDataException`，不会触发事件。
- **客户端不要在事件 handler 里改状态对象**（补丁只负责覆盖）；要修改请发命令给服务端。

## 6. API 速查

| 位置 | 成员 |
| --- | --- |
| 特性 | `[StateObject]`（类，必须 `partial`）；`[Sync(int fieldId)]`（属性，setter 调 `SetSync`） |
| `SyncObject` | 生成成员：`FieldCount / UsedFieldCount / IsFieldUsed / WriteField / ReadField / WriteInline / ReadInline / WriteInlineChanged / SameAs / CloneSync / NotifyAllFields`；手写可用：`MarkAllDirty() / MarkFieldDirty(fieldId) / RaiseFieldChanged(fieldId, oldValue, newValue)`；生成事件：全字段 `XxxChanged(new,old)` |
| `StateRoot` | `Add<T>(T) / RequestFull() / TryBuildPatch(out byte[] bytes) / ApplyPatch(byte[] bytes) / ApplyPatch(byte[] bytes, Action beforeDispatch) / MarkDirty(ushort objectId) / Version / ObjectCount` |
| `SyncList<T>` | `Count / this[i] / Add / Insert / RemoveAt / Remove / Clear / Contains / IndexOf / CopyTo / NotifyChanged() / NotifyItemChanged(int)`；事件 `OnAdd(int, T) / OnChange(int, T old, T new) / OnRemove(int, T)`，实现 `IList<T>` |
| `SyncMap<TKey,TValue>` | `Count / this[key] / Add / Remove / Clear / ContainsKey / TryGetValue / Keys / Values / NotifyChanged() / NotifyEntryChanged(TKey)`；事件 `OnAdd(TKey, TValue) / OnChange(TKey, TValue old, TValue new) / OnRemove(TKey, TValue)`，实现 `IDictionary<TKey,TValue>` |
| `SyncWriter` / `SyncReader` | `WriteByte/Bool/VarUInt/VarInt/VarULong/VarLong/Float/Double/String`；`ReadXxx / HasMore / Position`；`SyncWriter.Full` |
| `SyncDispatch` | `IsApplying / IsSilent / Batch(Action) / Silent(Action) / OnDispatchError` |

完整说明见 `references/api.md`。

## 7. 源生成器与诊断

- 源码在 `SourceGenerator~/`，产物 `Analyzer/StateSync.SourceGenerator.dll`（Roslyn 4.3，`RoslynAnalyzer` 标签）。改源码后：`cd SourceGenerator~ && dotnet build -c Release` 自动复制到 `Analyzer/`。
- 对 `[StateObject] partial class` 生成：`FieldCount / UsedFieldCount / IsFieldUsed / WriteField / ReadField / WriteInline / ReadInline / WriteInlineChanged / SameAs / CloneSync / NotifyAllFields`、全字段 `XxxChanged(new,old)` 事件、`ISyncContainerHost`（绑定初始 `SyncList`/`SyncMap`）。
- 诊断：
  - `STATESYNC001`：同一类 fieldId 重复；
  - `STATESYNC002`：`[Sync]` 属性 setter 没有调用 `SetSync`；
  - `STATESYNC003`：setter 里 `SetSync` 的 fieldId 与 `[Sync]` 不一致；
  - `STATESYNC004`：字段类型不支持（提示换 `SyncList` / `SyncMap`）；
  - `STATESYNC005`：集合元素/值类型不支持；
  - `STATESYNC006`：`[StateObject]` 类不是 `partial`；
  - `STATESYNC007`：fieldId 超出 0~255。

## 8. 接入传输与生命周期

- 补丁是普通 `byte[]`，与传输无关：WebSocket / TCP / KCP（NetSync）、Fantasy 消息、HTTP 或内存队列都行；一包补丁 = 一条消息。
- 服务端推送时机：命令执行完立即 Flush（响应先于/伴随补丁）+ 100ms 兜底 tick 覆盖异步改数据；进厅/重连/断档 `RequestFull()` 发全量。
- 客户端收到持续版本号：`root.Version` 与补丁 version 对比，不连续 → 发 resync 命令；服务端 `RequestFull()`。
- 与 NetSync 组合：大厅/持久数据用 StateSync（命令 + 状态补丁），战斗实时表现用 NetSync（`[SyncVar]` / RPC），两者互不冲突。
- 纯 .NET 服务端复用见 `references/server.md`；Unity 接入见 `references/unity.md`。

## 9. 性能

- 改一个 `long` / `int` 字段补丁 6~12 字节（对比 JSON 约 120 字节）；值没变不发包。
- 零反射：全部读写在编译期生成；`TryBuildPatch` 复用内部 `SyncWriter`，无变化时零分配（结构体比较）。
- 对象列表/字典：结构不变只下发变化元素/键（`WriteInlineChanged` + shadow 快照）；增删元素回落整表。
- 数组/字典小规模（几十项）整表/键级差量足够；上百项且高频变动时考虑拆对象。
- 集合内容比较（`SameAs` / 元素差量）是逐元素比较，列表很大时成本线性；改元素字段后统一调一次 `NotifyChanged()` 即可。

## 10. 验证与排错（先看这里）

- 官方验证工程：`StateSync/Tests~/StateSyncVerify`（纯 .NET 控制台，`dotnet run -c Release`，69 项：全量/标量差量/对象列表元素差量/标量列表/字典差量/嵌套集合/事件延迟/非法包/版本/未初始化容器）。新特性先在回环测试跑通再进 Unity。
- 常见现象 → 排查表、诊断码、Unity/IL2CPP/HybridCLR 注意事项见 `references/troubleshooting.md`。

## 11. references 索引

| 文件 | 内容 |
| --- | --- |
| `references/api.md` | 完整 API：特性、线格式、`StateRoot`、`SyncList`/`SyncMap`、`SyncWriter`/`SyncReader`、事件与派发时序 |
| `references/unity.md` | Unity 接入：manifest/asmdef、IL2CPP/HybridCLR、与 UI 绑定、与 NetSync/Fantasy 组合 |
| `references/server.md` | 纯 .NET 服务端：csproj、最小服务器、与 Fantasy 命令通道/推送协议集成、重连/断档自愈 |
| `references/recipes.md` | 常见写法：大厅状态、背包/卡牌列表、碎片字典、命令+补丁、版本连续性与 resync、离线回环测试 |
| `references/troubleshooting.md` | 排错清单、诊断码 `STATESYNC001~007`、性能注意事项、测试验证 |
