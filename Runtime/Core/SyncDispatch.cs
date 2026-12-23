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
        [ThreadStatic] static int _silentDepth;

        public static bool IsApplying => _depth > 0;

        /// <summary>当前是否处于静默模式：不派发任何字段/集合变更事件（用于首包快照灌数据）。</summary>
        public static bool IsSilent => _silentDepth > 0;

        /// <summary>
        /// 派发回调异常处理器：设置后单个回调异常不会中断整包派发；为空时继续向上抛出。
        /// </summary>
        public static Action<Exception>? OnDispatchError;

        public static void Enqueue(Action action)
        {
            if (_silentDepth > 0) return;

            if (_depth == 0)
            {
                action();
                return;
            }

            (_queue ??= new Queue<Action>()).Enqueue(action);
        }

        /// <summary>
        /// 在一个批处理中执行：期间入队的变更事件在 action 成功后按入队顺序统一派发；抛异常则丢弃事件。
        /// 用于自定义传输（如 JSON 快照）应用整包更新后对齐二进制补丁的事件语义。
        /// </summary>
        public static void Batch(Action action)
        {
            Begin();
            try
            {
                action();
                End();
            }
            catch
            {
                Abort();
                throw;
            }
        }

        /// <summary>静默执行：期间的属性赋值/集合变更不派发事件且不置脏，适合快照灌数据阶段。</summary>
        public static void Silent(Action action)
        {
            _silentDepth++;
            try
            {
                action();
            }
            finally
            {
                _silentDepth--;
            }
        }

        internal static void Begin() => _depth++;

        internal static void End()
        {
            if (--_depth > 0) return;

            var queue = _queue;
            if (queue == null || queue.Count == 0) return;

            try
            {
                while (queue.Count > 0)
                {
                    var action = queue.Dequeue();
                    try
                    {
                        action();
                    }
                    catch (Exception e)
                    {
                        var handler = OnDispatchError;
                        if (handler == null) throw;
                        handler(e);
                    }
                }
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
