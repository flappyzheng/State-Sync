using System;

namespace StateSync
{
    /// <summary>
    /// 标记一个参与状态同步的类（必须写在 partial class 上）。
    /// 源生成器会为它生成 FieldCount / WriteField / ReadField / 内联编码 / 事件 / 差量辅助成员。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class StateObjectAttribute : Attribute
    {
    }

    /// <summary>
    /// 标记一个要同步的属性。数字是 fieldId（0~255），两端靠这个数字对齐，改号等于改协议。
    /// 属性必须有 setter，且 setter 里调用 <see cref="SyncObject.SetSync{T}"/>（编译期 LSYNC002/003 校验）。
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false)]
    public sealed class SyncAttribute : Attribute
    {
        public SyncAttribute(int fieldId)
        {
            FieldId = fieldId;
        }

        public int FieldId { get; }
    }
}
