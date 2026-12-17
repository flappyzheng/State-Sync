#nullable enable
using System;
using System.Collections.Generic;

namespace StateSync
{
    /// <summary>
    /// 补丁应用期间的变更事件派发器：
    /// - 应用一包补丁时，字段/集合事件先入队，整包应用完再按顺序派发（handler 不会看到半应用状态，也不会在 apply 中途改业务状态）；
    /// - 非应用期（例如直接 ReadField 或本地修改集合）立即执行；
    /// - 应用期 <see cref="IsApplying"/> 为 true，<see cref="SyncObject.SetSync{T}"/> 与集合据此跳过脏标记，客户端不会误积累脏位。
    /// </summary>
    public static class SyncDispatch
    {
        [ThreadStatic] static Queue<Action>? _queue;
        [ThreadStatic] static int _depth;

        public static bool IsApplying => _depth > 0;

        public static void Enqueue(Action action)
        {
            if (_depth == 0)
            {
                action();
                return;
            }

            (_queue ??= new Queue<Action>()).Enqueue(action);
        }

        internal static void Begin() => _depth++;

        internal static void End()
        {
            if (--_depth > 0) return;

            var queue = _queue;
            if (queue == null || queue.Count == 0) return;

            try
            {
                while (queue.Count > 0) queue.Dequeue()();
            }
            finally
            {
                queue.Clear();
            }
        }

        /// <summary>补丁应用到一半失败时调用：丢弃已入队事件，不让半截状态触发 UI 回调。</summary>
        internal static void Abort()
        {
            if (_depth > 0) _depth--;
            _queue?.Clear();
        }
    }
}
