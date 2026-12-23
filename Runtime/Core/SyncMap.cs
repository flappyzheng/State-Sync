#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;

namespace StateSync
{
    /// <summary>
    /// 可同步字典（键为 int 或 string，值为标量或 [StateObject] 对象）。线上键统一按字符串编码（与 Colyseus MapSchema 一致）。
    /// 只同步新增与修改，不同步删除（键集合只增不减的常见业务场景；有删除需求请用 <see cref="NotifyChanged"/> + 全量）。
    /// 事件在整包补丁应用完后派发。
    /// </summary>
    public sealed class SyncMap<TKey, TValue> : IDictionary<TKey, TValue>, ISyncContainerBindable where TKey : notnull
    {
        readonly Dictionary<TKey, TValue> _items = new Dictionary<TKey, TValue>();
        SyncObject? _owner;
        int _fieldId;

        public event Action<TKey, TValue>? OnAdd;

        /// <summary>已有键的值变化时触发：参数 (key, oldValue, newValue)。</summary>
        public event Action<TKey, TValue, TValue>? OnChange;

        public event Action<TKey, TValue>? OnRemove;

        public void Bind(SyncObject owner, int fieldId)
        {
            _owner = owner;
            _fieldId = fieldId;
        }

        public void NotifyChanged()
        {
            if (!SyncDispatch.IsApplying && !SyncDispatch.IsSilent) _owner?.MarkFieldDirty(_fieldId);
        }

        /// <summary>已有键对应的对象值原地被修改后触发 OnChange(key, oldValue, newValue)（old/new 为同一实例）。</summary>
        public void NotifyEntryChanged(TKey key)
        {
            if (!_items.TryGetValue(key, out var value)) return;

            if (OnChange != null)
            {
                var callback = OnChange;
                SyncDispatch.Enqueue(() => callback(key, value, value));
            }
        }

        public int Count => _items.Count;

        public bool IsReadOnly => false;

        public TValue this[TKey key]
        {
            get
            {
                return _items.TryGetValue(key, out var value) ? value : default!;
            }
            set
            {
                if (_items.TryGetValue(key, out var old))
                {
                    if (EqualityComparer<TValue>.Default.Equals(old, value)) return;

                    _items[key] = value;
                    NotifyChanged();
                    if (OnChange != null)
                    {
                        var callback = OnChange;
                        SyncDispatch.Enqueue(() => callback(key, old, value));
                    }
                }
                else
                {
                    _items[key] = value;
                    NotifyChanged();
                    if (OnAdd != null)
                    {
                        var callback = OnAdd;
                        SyncDispatch.Enqueue(() => callback(key, value));
                    }
                }
            }
        }

        public ICollection<TKey> Keys => _items.Keys;

        public ICollection<TValue> Values => _items.Values;

        public void Add(TKey key, TValue value)
        {
            _items.Add(key, value);
            NotifyChanged();
            if (OnAdd != null)
            {
                var callback = OnAdd;
                SyncDispatch.Enqueue(() => callback(key, value));
            }
        }

        public void Add(KeyValuePair<TKey, TValue> item) => Add(item.Key, item.Value);

        public bool ContainsKey(TKey key) => _items.ContainsKey(key);

        public bool TryGetValue(TKey key, out TValue value) => _items.TryGetValue(key, out value!);

        public bool Contains(KeyValuePair<TKey, TValue> item)
        {
            return _items.TryGetValue(item.Key, out var value) && EqualityComparer<TValue>.Default.Equals(value, item.Value);
        }

        public bool Remove(TKey key)
        {
            if (!_items.TryGetValue(key, out var value)) return false;

            _items.Remove(key);
            NotifyChanged();
            if (OnRemove != null)
            {
                var callback = OnRemove;
                SyncDispatch.Enqueue(() => callback(key, value));
            }

            return true;
        }

        public bool Remove(KeyValuePair<TKey, TValue> item)
        {
            if (!Contains(item)) return false;
            return Remove(item.Key);
        }

        public void Clear()
        {
            if (_items.Count == 0) return;

            var removed = new List<KeyValuePair<TKey, TValue>>(_items);
            _items.Clear();
            NotifyChanged();

            if (OnRemove != null)
            {
                var callback = OnRemove;
                foreach (var pair in removed)
                {
                    var key = pair.Key;
                    var value = pair.Value;
                    SyncDispatch.Enqueue(() => callback(key, value));
                }
            }
        }

        public void CopyTo(KeyValuePair<TKey, TValue>[] array, int arrayIndex)
        {
            ((ICollection<KeyValuePair<TKey, TValue>>)_items).CopyTo(array, arrayIndex);
        }

        public Dictionary<TKey, TValue>.Enumerator GetEnumerator() => _items.GetEnumerator();

        IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() => _items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
    }
}
