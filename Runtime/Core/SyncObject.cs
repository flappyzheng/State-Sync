#nullable enable
using System.Collections.Generic;

namespace StateSync
{
    /// <summary>
    /// 可同步状态对象的基类。属性 setter 走 <see cref="SetSync{T}"/>，值变了才置脏；
    /// 业务代码正常赋值即可，不需要手写 MarkDirty。
    /// 生成器产物实现抽象成员（编码/解码/差量/快照），两端（服务端权威对象、客户端镜像对象）用同一份类定义。
    /// </summary>
    public abstract class SyncObject
    {
        /// <summary>补丁里的对象标识。根对象由 <see cref="StateRoot"/> 按注册顺序分配（0 起），其余仅用于内联编码。</summary>
        public ushort ObjectId { get; internal set; }

        public StateRoot? Root { get; internal set; }

        internal DirtyMask Dirty;

        /// <summary>是否已在 StateRoot 的脏列表里，用它替代 List.Contains 避免每次赋值 O(n) 扫描。</summary>
        internal bool InDirtyList;

        /// <summary>该类参与同步的字段数上限（最大 fieldId + 1），生成器给出。</summary>
        public abstract int FieldCount { get; }

        /// <summary>真正参与同步的字段个数（fieldId 可能有空洞，比如复用 Colyseus schema 索引）。</summary>
        public abstract int UsedFieldCount { get; }

        /// <summary>这个 fieldId 是否真的参与同步。</summary>
        public abstract bool IsFieldUsed(int fieldId);

        /// <summary>按 fieldId 写一个字段的值（不含 fieldId 本身）。</summary>
        public abstract void WriteField(SyncWriter writer, int fieldId);

        /// <summary>读一个字段的值并落到本地（客户端应用补丁 / 服务端回放 / 单元测试）。</summary>
        public abstract void ReadField(SyncReader reader, int fieldId);

        /// <summary>内联编码：写自身所有字段，不带 objectId（数组/字典元素、嵌套对象用）。</summary>
        public abstract void WriteInline(SyncWriter writer);

        /// <summary>
        /// 内联差量编码：只写和上一个已下发版本不同的字段，格式与 <see cref="WriteInline"/> 一致
        /// （先写字段数，再按 (fieldId, value)*），读端用 <see cref="ReadInline"/> 即可。
        /// </summary>
        public abstract void WriteInlineChanged(SyncWriter writer, SyncObject previous);

        /// <summary>内联解码：按 fieldId 逐个落到本地。</summary>
        public abstract void ReadInline(SyncReader reader);

        /// <summary>逐字段比较（差量下发靠它判断哪些元素要发）。</summary>
        public abstract bool SameAs(SyncObject other);

        /// <summary>浅拷贝所有同步字段，用作「上次下发的快照」。</summary>
        public abstract SyncObject CloneSync();

        /// <summary>
        /// 字段 setter 调用：值不同才赋值并置脏（集合会自动绑定 owner，改内容即置脏）。
        /// 补丁应用期间（<see cref="SyncDispatch.IsApplying"/>）只赋值，不置脏。
        /// </summary>
        protected bool SetSync<T>(int fieldId, ref T field, T value)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;

            var oldValue = field;
            field = value;

            if (value is ISyncContainerBindable container)
            {
                container.Bind(this, fieldId);
            }

            if (!SyncDispatch.IsApplying && !SyncDispatch.IsSilent)
            {
                Dirty.Mark(fieldId);
                Root?.MarkDirty(ObjectId);
            }

            RaiseFieldChanged(fieldId, oldValue, value);
            return true;
        }

        /// <summary>
        /// 触发某个字段的变更事件（生成代码实现）。二进制解码和自定义传输（JSON 快照）都走这里，
        /// 事件参数顺序统一为 (newValue, oldValue)；处于 <see cref="SyncDispatch.IsSilent"/> 时直接忽略。
        /// </summary>
        public void RaiseFieldChanged(int fieldId, object? oldValue, object? newValue)
        {
            if (SyncDispatch.IsSilent) return;
            OnSyncFieldChanged(fieldId, oldValue, newValue);
        }

        /// <summary>由生成器按 fieldId 分发到具体字段的 XxxChanged 事件；有 [StateObject] 基类时派生类先处理自己字段再转基类。</summary>
        protected virtual void OnSyncFieldChanged(int fieldId, object? oldValue, object? newValue)
        {
        }

        /// <summary>
        /// 以 (当前值, 当前值) 触发所有字段的变更事件（包括继承字段）。用于快照类传输应用首包后，
        /// 按二进制全量包的语义通知所有监听方。应在事件批处理中调用（见 <see cref="SyncDispatch.Batch"/>）。
        /// </summary>
        public virtual void NotifyAllFields()
        {
        }

        /// <summary>对象整体重建（进厅全量）时不做逐字段比较，直接全标脏。</summary>
        public void MarkAllDirty()
        {
            for (var i = 0; i < FieldCount; i++) Dirty.Mark(i);
            Root?.MarkDirty(ObjectId);
        }

        /// <summary>
        /// 集合类字段内容改完后的兜底置脏（例如数组元素自己的字段改了、而元素不在 StateRoot 里时）。
        /// 一般直接用 SyncList / SyncMap 的 <c>NotifyChanged()</c> 即可。
        /// </summary>
        public void MarkFieldDirty(int fieldId)
        {
            Dirty.Mark(fieldId);
            Root?.MarkDirty(ObjectId);
        }
    }

    /// <summary>可被 SetSync 自动绑定 owner 的容器（SyncList / SyncMap 实现）。</summary>
    public interface ISyncContainerBindable
    {
        void Bind(SyncObject owner, int fieldId);
    }

    /// <summary>
    /// 由源生成器在含容器字段的 [StateObject] 上显式实现：<see cref="StateRoot.Add{T}"/> 注册对象时
    /// 绑定字段初始值里已经 new 好的 SyncList / SyncMap，保证就地修改也能自动置脏。
    /// </summary>
    public interface ISyncContainerHost
    {
        void BindSyncContainers();
    }
}
