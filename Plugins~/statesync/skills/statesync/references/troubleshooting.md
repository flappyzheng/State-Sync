# 排错与验证

## 1. 先看编译诊断

| 诊断 | 含义 | 处理 |
| --- | --- | --- |
| `STATESYNC001` | 同一类 fieldId 重复 | 改成唯一编号（0~255） |
| `STATESYNC002` | `[Sync]` 属性 setter 没有调用 `SetSync` | 写成 `set => SetSync(id, ref _field, value);` |
| `STATESYNC003` | setter 里 `SetSync` 的 id 与 `[Sync]` 不一致 | 两边用同一个数字/常量 |
| `STATESYNC004` | 字段类型不支持 | 标量、`SyncList<T>`、`SyncMap<TKey,TValue>`、`[StateObject]` 嵌套对象；`List<T>`/`Dictionary<K,V>` 请换成 `SyncList`/`SyncMap` |
| `STATESYNC005` | 集合元素/值类型不支持 | 元素类型加 `[StateObject]` 且 `partial`，或用标量 |
| `STATESYNC006` | `[StateObject]` 类不是 `partial` | 加 `partial` |
| `STATESYNC007` | fieldId 超出 0~255 | 改到 0~255 之间 |

## 2. 现象 → 原因 → 修复

| 现象 | 常见原因 | 修复 |
| --- | --- | --- |
| 改字段后没有补丁 | 赋值走了 backing field；值没变；集合元素字段改动没 `NotifyChanged`；服务端没调 `TryBuildPatch` | 用属性 setter；元素改动后 `list.NotifyChanged()` / `MarkFieldDirty(id)`；每帧或命令后 Flush |
| 客户端全量后某些字段是默认值 | 两端状态类字段集合不一致（版本不同）；fieldId 不一致 | 两端共用同一份状态类源码 |
| 客户端收到补丁抛 `InvalidDataException` | 包截断/损坏；两端版本不一致（未知 fieldId）；注册顺序不同（objectId 越界）；传了非补丁数据 | 校验传输完整性；版本不匹配时发 resync 让服务端 `RequestFull()`；两端相同注册顺序 |
| 客户端事件不触发 | 值相同（相等判断跳过）；容器事件订阅在 apply 之后/实例被换（StateSync 不换实例）；改的是服务端对象 | 值变化才触发；先订阅再 ApplyPatch；客户端只 apply 不改 |
| `OnAdd` 没触发但数据变了 | 对象列表已有元素原地 `ReadInline` 不触发列表 `OnAdd`，只触发元素字段事件 | 正常语义；新元素才 `OnAdd` |
| 字典删键后对端还在 | StateSync 只同步增/改，不删键 | 用值为 0/null 语义，或删键后 `NotifyChanged` + 自定义全量（框架不自动删） |
| 服务端元素改了但没发差量 | 父字段未置脏；元素内集合改了但引用没变 | 改完元素调 `parentList.NotifyChanged()`；生成器对集合做内容比较，但父字段必须先置脏 |
| 客户端 `root.TryBuildPatch` 有输出 | 在客户端调用了构建；或 apply 之外修改了客户端对象 | 客户端只 `ApplyPatch`；apply 期间不置脏 |
| 给元素对象设置初始值后没同步 | 元素是嵌套对象，不在 StateRoot 里；父字段没标脏 | 先改父字段（`MarkFieldDirty` 或重新赋值集合元素/列表） |
| Unity 编译没生成成员 | 缺 Analyzer（拷包漏了 `.meta`）；类没写 `partial`；文件不在参与编译的程序集 | 保留 `Analyzer/StateSync.SourceGenerator.dll.meta`（`RoslynAnalyzer`）；加 `partial` |

## 3. 验证清单（改完必查）

- [ ] 编译 0 error；没有 `STATESYNC001~007`
- [ ] 两端注册 `StateRoot.Add` 顺序和对象数量一致；状态类同一份源码
- [ ] 客户端订阅事件在 `ApplyPatch` 之前；UI handler 里只读不改
- [ ] 进厅/重连首包 `RequestFull()`；版本断档走 resync
- [ ] 集合元素字段改动后调 `NotifyChanged()`
- [ ] 纯 .NET 回环测过：全量 → 标量差量 → 列表元素差量 → 增删列表 → 字典增改 → 截断包
- [ ] 字节数符合预期（改一个 long ≤ 12 字节；无变化不发包）

## 4. 性能注意事项

- 无变化时 `TryBuildPatch` 返回 false 且无分配；有变化时复用内部 `SyncWriter`，只在 `ToArray` 时分配一包字节。
- 集合内容比较（`SameAs` / 元素差量 / 克隆 shadow）是 O(元素数)；列表上百项且每帧变化时考虑拆对象或降低 Flush 频率。
- 客户端 `ApplyPatch` 的事件闭包只在有订阅者时分配，按字段变化数分配。
- 字典/列表的 shadow 快照会随命中差量更新；整表模式会 Clear 后重建。
- 频繁改同一字段多次只发一次（脏位合并）。

## 5. 测试

```bash
cd StateSync/Tests~/StateSyncVerify
dotnet run -c Release
# StateSync verify: 69 passed, 0 failed
```

改动 Core 或生成器后至少跑一遍。
