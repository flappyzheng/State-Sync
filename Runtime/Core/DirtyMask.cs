using System;

namespace StateSync
{
    /// <summary>
    /// 字段脏标记位图，支持 256 个字段（fieldId 0~255）。
    /// struct + 四个 ulong 是为了零分配：每次赋值都走 SetSync，如果这里分配对象，GC 压力会盖过同步本身的开销。
    /// </summary>
    public struct DirtyMask
    {
        public const int MaxFields = 256;

        ulong _w0;
        ulong _w1;
        ulong _w2;
        ulong _w3;

        public bool Any => _w0 != 0 || _w1 != 0 || _w2 != 0 || _w3 != 0;

        public void Mark(int fieldId)
        {
            if ((uint)fieldId >= MaxFields) throw new ArgumentOutOfRangeException(nameof(fieldId));

            switch (fieldId >> 6)
            {
                case 0: _w0 |= 1UL << fieldId; break;
                case 1: _w1 |= 1UL << (fieldId - 64); break;
                case 2: _w2 |= 1UL << (fieldId - 128); break;
                default: _w3 |= 1UL << (fieldId - 192); break;
            }
        }

        public bool IsSet(int fieldId)
        {
            if ((uint)fieldId >= MaxFields) return false;

            return (fieldId >> 6) switch
            {
                0 => (_w0 & (1UL << fieldId)) != 0,
                1 => (_w1 & (1UL << (fieldId - 64))) != 0,
                2 => (_w2 & (1UL << (fieldId - 128))) != 0,
                _ => (_w3 & (1UL << (fieldId - 192))) != 0,
            };
        }

        public void Clear()
        {
            _w0 = 0;
            _w1 = 0;
            _w2 = 0;
            _w3 = 0;
        }
    }
}
