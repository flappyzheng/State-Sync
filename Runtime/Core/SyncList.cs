#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;

namespace StateSync
{
    /// <summary>
    /// 可同步列表（服务端权威对象与客户端镜像对象共用同一类型）。
    /// - 服务端：就地 Add/Remove/索引赋值会自动把所属字段置脏；元素对象内部字段改动后调 <see cref="NotifyChanged"/>；
    /// - 客户端：应用补丁时复用同一个实例（不换引用），按变化触发 <see cref="OnAdd"/> / <see cref="OnChange"/> / <see cref="OnRemove"/>，
    ///   事件在整包补丁应用完后派发。
    /// 线格式：mode(0=整表, 1=元素差量) + count + ...
    /// </summary>
    public sealed class SyncList<T> : IList<T>, ISyncContainerBindable
    {
        readonly List<T> _items = new List<T>();
        SyncObject? _owner;
        int _fieldId;

        public event Action<T, int>? OnAdd;

        /// <summary>元素被**新增**替换时触发：参数 (oldValue, newValue, index)。</summary>
        public event Action<T, T, int>? OnChange;

        public event Action<T, int>? OnRemove;

        public void Bind(SyncObject owner, int fieldId)
        {
            _owner = owner;
            _fieldId = fieldId;
        }

        /// <summary>通知所属字段内容已变化（就地改了元素对象的字段后调用）。</summary>
        public void NotifyChanged()
        {
            if (!SyncDispatch.IsApplying) _owner?.MarkFieldDirty(_fieldId);
        }

        public int Count => _items.Count;

        public bool IsReadOnly => false;

        public T this[int index]
        {
            get => _items[index];
            set
            {
                var old = _items[index];
                if (EqualityComparer<T>.Default.Equals(old, value)) return;

                _items[index] = value;
                NotifyChanged();
                if (OnChange != null)
                {
                    var callback = OnChange;
                    SyncDispatch.Enqueue(() => callback(old, value, index));
                }
            }
        }

        public void Add(T item)
        {
            var index = _items.Count;
            _items.Add(item);
            NotifyChanged();
            if (OnAdd != null)
            {
                var callback = OnAdd;
                SyncDispatch.Enqueue(() => callback(item, index));
            }
        }

        public void Insert(int index, T item)
        {
            _items.Insert(index, item);
            NotifyChanged();
            if (OnAdd != null)
            {
                var callback = OnAdd;
                SyncDispatch.Enqueue(() => callback(item, index));
            }
        }

        public void RemoveAt(int index)
        {
            var item = _items[index];
            _items.RemoveAt(index);
            NotifyChanged();
            if (OnRemove != null)
            {
                var callback = OnRemove;
                SyncDispatch.Enqueue(() => callback(item, index));
            }
        }

        public bool Remove(T item)
        {
            var index = _items.IndexOf(item);
            if (index < 0) return false;
            RemoveAt(index);
            return true;
        }

        public void Clear()
        {
            if (_items.Count == 0) return;

            var removed = _items.ToArray();
            _items.Clear();
            NotifyChanged();

            if (OnRemove != null)
            {
                var callback = OnRemove;
                for (var i = removed.Length - 1; i >= 0; i--)
                {
                    var item = removed[i];
                    var index = i;
                    SyncDispatch.Enqueue(() => callback(item, index));
                }
            }
        }

        public bool Contains(T item) => _items.Contains(item);

        public int IndexOf(T item) => _items.IndexOf(item);

        public void CopyTo(T[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

        public List<T>.Enumerator GetEnumerator() => _items.GetEnumerator();

        IEnumerator<T> IEnumerable<T>.GetEnumerator() => _items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
    }
}
