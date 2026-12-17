# Changelog

## 1.0.0
- `[StateObject]` / `[Sync(fieldId)]` 属性驱动状态类，服务端与客户端共用同一份类定义（sync var 风格 `SetSync` 标脏）
- `StateRoot`：`Add / RequestFull / TryBuildPatch / ApplyPatch / Version`，二进制差量补丁（flags + version + op*，fieldId 增量编码）
- `SyncList<T>` / `SyncMap<TKey, TValue>`：自动绑定 owner 标脏、元素级/键级差量、客户端复用实例并触发 `OnAdd / OnChange / OnRemove`
- 源生成器 `StateSync.SourceGenerator`（Roslyn 4.3）：生成 FieldCount / IsFieldUsed / WriteField / ReadField / 内联编码 / WriteInlineChanged / SameAs / CloneSync / 标量 `XxxChanged` 事件 / BindSyncContainers；诊断 STATESYNC001~007
- 补丁应用整包成功后统一派发事件（`SyncDispatch`），非法/截断包抛 `InvalidDataException` 不触发事件
- 纯 .NET 核心（`Server~/StateSync.Core.csproj`，netstandard2.1）+ Unity UPM 包（内置 Analyzer DLL）
- 验证工程 `Tests~/StateSyncVerify`（69 项）
