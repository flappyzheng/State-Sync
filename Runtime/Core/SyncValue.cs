#nullable enable
using System.Collections.Generic;

namespace StateSync
{
    /// <summary>集合字段的差量比较辅助（生成代码调用）。</summary>
    public static class SyncValue
    {
        public static bool ScalarListEquals<T>(SyncList<T>? left, SyncList<T>? right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Count != right.Count) return false;

            var comparer = EqualityComparer<T>.Default;
            for (var i = 0; i < left.Count; i++)
            {
                if (!comparer.Equals(left[i], right[i])) return false;
            }

            return true;
        }

        public static bool ObjectListEquals<T>(SyncList<T>? left, SyncList<T>? right) where T : SyncObject
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Count != right.Count) return false;

            for (var i = 0; i < left.Count; i++)
            {
                var a = left[i];
                var b = right[i];
                if (a == null ? b != null : b == null || !a.SameAs(b)) return false;
            }

            return true;
        }

        public static bool ScalarMapEquals<TKey, TValue>(SyncMap<TKey, TValue>? left, SyncMap<TKey, TValue>? right) where TKey : notnull
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Count != right.Count) return false;

            var comparer = EqualityComparer<TValue>.Default;
            foreach (var pair in left)
            {
                if (!right.TryGetValue(pair.Key, out var value) || !comparer.Equals(pair.Value, value)) return false;
            }

            return true;
        }

        public static bool ObjectMapEquals<TKey, TValue>(SyncMap<TKey, TValue>? left, SyncMap<TKey, TValue>? right) where TKey : notnull where TValue : SyncObject
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Count != right.Count) return false;

            foreach (var pair in left)
            {
                if (!right.TryGetValue(pair.Key, out var value)) return false;
                if (pair.Value == null ? value != null : value == null || !pair.Value.SameAs(value)) return false;
            }

            return true;
        }
    }
}
