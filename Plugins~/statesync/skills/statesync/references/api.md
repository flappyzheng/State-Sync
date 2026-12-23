# API 参考

## 1. 特性

```csharp
[AttributeUsage(AttributeTargets.Class)]    public sealed class StateObjectAttribute : Attribute;
[AttributeUsage(AttributeTargets.Property)] public sealed class SyncAttribute : Attribute { public int FieldId { get; } }
```

- `[StateObject]` 只能标在 `partial class` 上；生成器补全基类 `SyncObject` 与全部同步成员。
- `[Sync(fieldId)]` 标在属性上，`fieldId` 0~255；属性必须有 setter 且调用 `SetSync(fieldId, ref backingField, value)`。
- `SyncObject` 的 `SetSync` 是 `protected bool`：值相同返回 false 不置脏；赋值成功且不在补丁应用期时 `Dirty.Mark(fieldId)` + `Root?.MarkDirty(ObjectId)`；若新值是 `SyncList`/`SyncMap` 则自动调用 `Bind(this, fieldId)`。

## 2. 支持的类型与线格式

| 声明类型 | 编码 | 说明 |
| --- | --- | --- |
| `bool` | 1 字节 | |
| `int` / `enum` | zigzag varint（enum 按 int） | |
| `long` | zigzag varint | |
| `float` | 4 字节小端 IEEE754 | |
| `double` | 8 字节小端 IEEE754 | |
| `string` | varint 长度 + UTF8 | null / 空串都写 0 |
| `SyncList<标量>` | `u8 mode(0) + varint count + value*` | 服务端总是整表（mode 0）；读端同时支持 mode 1（`varint n + (varint index, value)*`） |
| `SyncList<[StateObject]>` | `u8 mode + ...`：mode 0 整表 `count + inline*`；mode 1 差量 `changedCount + (varint index, inlineChanged)*` | 结构（Count）变化或元素为 null 时回落整表；`inlineChanged` 格式 = `varint fieldCount + (u8 fieldId, value)*`，与 `ReadInline` 兼容 |
| 单个 `[StateObject]` | 内联编码：`varint fieldCount + (u8 fieldId, value)*`（全量 `WriteInline`） | null 按空对象处理；客户端复用实例原地 `ReadInline` |
| `SyncMap<int|string, 标量>` | `u8 mode + varint count + (string key, value)*` | key 统一按字符串编码（int 用 InvariantCulture）；mode 0 整表 / mode 1 只写变化键；只增改不删 |
| `SyncMap<int|string, [StateObject]>` | `u8 mode + varint count + (string key, inline)*` | mode 0 整表（跳过 null 值）/ mode 1 只写内容变化或新增的键 |

`SyncWriter.Full` 由 `StateRoot.TryBuildPatch` 按全量/差量设置，集合写入逻辑据此决定走 mode 0 还是 mode 1。

## 3. 状态根 `StateRoot`

```csharp
public sealed class StateRoot
{
    public uint Version { get; }
    public int ObjectCount { get; }
    public T Add<T>(T value) where T : SyncObject; // ObjectId = 注册下标（ushort）；绑定初始容器
    public void MarkDirty(ushort objectId);
    public void RequestFull();                       // 下一包全量
    public bool TryBuildPatch(out byte[] bytes);     // 无变化返回 false
    public void ApplyPatch(byte[] bytes);            // 客户端/回放/测试；非法抛 InvalidDataException
}
```

补丁格式（流式，读到结尾）：

```
u8    flags        bit0 = 全量
varint version     StateRoot.Version 递增（TryBuildPatch 成功时 +1）
op*:
  varint header = (objectId << 1) | hasFieldCount
  [varint fieldCount]         // hasFieldCount=1 时存在（多字段）；单字段默认 1 省 1 字节
  fieldCount × (varint fieldIdDelta, value)   // fieldId 升序写增量
```

`ApplyPatch` 校验：objectId 越界、fieldCount 为 0 或 >256、未知 fieldId、截断数据都抛 `InvalidDataException`。

## 4. 集合

### SyncList<T>（实现 `IList<T>`）

| 成员 | 说明 |
| --- | --- |
| `int Count` / `T this[int index]` | 索引 setter 值不同才触发 `OnChange` |
| `Add(T)` / `Insert(int, T)` | 触发 `OnAdd(index, item)` |
| `RemoveAt(int)` / `Remove(T)` | 触发 `OnRemove(index, item)` |
| `Clear()` | 逐个触发 `OnRemove`（倒序） |
| `Contains / IndexOf / CopyTo / GetEnumerator` | 标准列表能力 |
| `NotifyChanged()` | 元素对象内部字段被就地修改后调用，置脏所属字段 |
| `NotifyItemChanged(int index)` | 元素实例原地被修改后触发该下标的 `OnChange`（生成代码/自定义传输使用） |
| `Bind(SyncObject owner, int fieldId)` | 框架/`SetSync`/`ISyncContainerHost` 调用，业务不用手动调 |
| 事件 `Action<int,T> OnAdd` | `(index, item)` |
| 事件 `Action<int,T,T> OnChange` | `(index, oldValue, newValue)` |
| 事件 `Action<int,T> OnRemove` | `(index, item)` |

### SyncMap<TKey, TValue>（`where TKey : notnull`，实现 `IDictionary<TKey, TValue>`）

| 成员 | 说明 |
| --- | --- |
| `Count / this[TKey] / Keys / Values` | 索引 setter：新键触发 `OnAdd`；已有键值不同触发 `OnChange`；值相同什么都不做 |
| `Add(TKey, TValue)` | 触发 `OnAdd` |
| `Remove(TKey)` / `Clear()` | 触发 `OnRemove`（注意：删除不会同步到对端，仅本地操作） |
| `ContainsKey / TryGetValue / GetEnumerator` | 标准字典能力 |
| `NotifyChanged()` | 改对象值内部字段后置脏所属字段 |
| `NotifyEntryChanged(TKey key)` | 已有键的对象值原地被修改后触发 `OnChange`（生成代码/自定义传输使用） |
| 事件 `Action<TKey,TValue> OnAdd` | `(key, value)` |
| 事件 `Action<TKey,TValue,TValue> OnChange` | `(key, oldValue, newValue)` |
| 事件 `Action<TKey,TValue> OnRemove` | `(key, value)` |

> 服务端改集合内容必须用集合方法（`Add`、`this[key] = v` 等）才会自动触发 `NotifyChanged`；通过其它途径改内部状态不会标脏。

## 5. 事件与派发时序 `SyncDispatch`

- 应用补丁时 `ApplyPatch` 调 `SyncDispatch.Batch(...)`，期间生成代码和集合事件不会立即执行，而是入队；
- 整包应用成功 → `End()` 按入队顺序派发所有事件；应用失败 → `Abort()` 丢弃队列并重新抛出异常；
- `ApplyPatch(bytes, beforeDispatch)` 在整包落地后、事件派发前回调 `beforeDispatch`，用于把最新状态投影到其它系统；
- `SyncDispatch.Batch(Action)` / `SyncDispatch.Silent(Action)`：自定义传输（如 JSON 快照）可复用批量派发 / 静默灌数据语义；
- `SyncDispatch.OnDispatchError`：设置后单个回调异常不会中断整包派发；
- `SyncDispatch.IsApplying` 期间 `SetSync` 与集合 `NotifyChanged` 不置脏，保证客户端不会把收到的数据当成本地修改；
- 非应用期（本地修改集合或直接 `ReadField`）事件立即执行。
- `SyncObject.NotifyAllFields()`：按 `(当前值, 当前值)` 触发全部字段（含继承字段）的 `Changed` 事件，用于快照类传输应用首包。

## 6. 生成成员一览（每个 `[StateObject]`）

| 成员 | 用途 |
| --- | --- |
| `FieldCount` | 最大 fieldId + 1（含空洞） |
| `UsedFieldCount` | 实际 `[Sync]` 字段数 |
| `IsFieldUsed(int)` | 过滤空洞 fieldId |
| `WriteField(SyncWriter, int)` | 按 fieldId 写一个字段（不含 fieldId 本身） |
| `ReadField(SyncReader, int)` | 按 fieldId 读一个字段并应用 + 触发事件 |
| `WriteInline` / `ReadInline` | 内联编码：`varint fieldCount + (u8 fieldId, value)*` |
| `WriteInlineChanged(writer, previous)` | 只写与 `previous` 不同的字段（同内联格式） |
| `SameAs(SyncObject other)` | 内容比较（标签量 `EqualityComparer`、嵌套 `SameAs`、集合内容比较） |
| `CloneSync()` | 浅拷贝同步字段（集合/嵌套对象深拷贝一层，用于 shadow 快照） |
| `XxxChanged` 事件 | 每个 `[Sync]` 字段都生成：`Action<T, T>` `(newValue, oldValue)`；嵌套对象/集合字段更新时 new/old 为原地复用实例 |
| `ISyncContainerHost.BindSyncContainers()` | 有容器字段时显式实现，`StateRoot.Add` 调用 |

## 7. 诊断码

| 码 | 含义 |
| --- | --- |
| STATESYNC001 | 同类 fieldId 重复 |
| STATESYNC002 | `[Sync]` 属性 setter 未调用 `SetSync` |
| STATESYNC003 | setter 里 `SetSync` 的 fieldId 与 `[Sync]` 不一致 |
| STATESYNC004 | 字段类型不支持（改用 `SyncList`/`SyncMap`/标量/`[StateObject]`） |
| STATESYNC005 | 集合元素/字典值类型既不是标量也不是 `[StateObject]` |
| STATESYNC006 | `[StateObject]` 类不是 `partial` |
| STATESYNC007 | fieldId 超出 0~255 |
