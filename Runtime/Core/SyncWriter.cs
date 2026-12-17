using System;
using System.Buffers.Binary;
using System.Text;

namespace StateSync
{
    /// <summary>
    /// 状态补丁的写端。字段类型两端都已知，不需要类型标签，所以手写二进制比 Protobuf 省一半字节。
    /// 整数用 zigzag + varint（小数值占 1 字节），float/double 定长小端，string 长度 + UTF8。
    /// </summary>
    public sealed class SyncWriter
    {
        byte[] _buffer;
        int _position;

        public SyncWriter(int capacity = 256)
        {
            _buffer = new byte[capacity < 16 ? 16 : capacity];
        }

        public int Length => _position;

        /// <summary>当前是否在写全量包。集合字段据此决定要不要走差量。</summary>
        public bool Full { get; set; }

        public void WriteByte(byte value)
        {
            Ensure(1);
            _buffer[_position++] = value;
        }

        public void WriteBool(bool value) => WriteByte(value ? (byte)1 : (byte)0);

        /// <summary>无符号变长整数，每字节 7 位，最高位表示续读。</summary>
        public void WriteVarUInt(uint value)
        {
            Ensure(5);

            while (value >= 0x80)
            {
                _buffer[_position++] = (byte)(value | 0x80);
                value >>= 7;
            }

            _buffer[_position++] = (byte)value;
        }

        public void WriteVarInt(int value) => WriteVarUInt(ZigZag(value));

        public void WriteVarULong(ulong value)
        {
            Ensure(10);

            while (value >= 0x80)
            {
                _buffer[_position++] = (byte)(value | 0x80);
                value >>= 7;
            }

            _buffer[_position++] = (byte)value;
        }

        public void WriteVarLong(long value) => WriteVarULong((ulong)((value << 1) ^ (value >> 63)));

        public void WriteFloat(float value)
        {
            Ensure(4);
            BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_position, 4), BitConverter.SingleToInt32Bits(value));
            _position += 4;
        }

        public void WriteDouble(double value)
        {
            Ensure(8);
            BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_position, 8), BitConverter.DoubleToInt64Bits(value));
            _position += 8;
        }

        public void WriteString(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                WriteVarUInt(0);
                return;
            }

            var count = Encoding.UTF8.GetByteCount(value);
            WriteVarUInt((uint)count);
            Ensure(count);
            Encoding.UTF8.GetBytes(value, 0, value.Length, _buffer, _position);
            _position += count;
        }

        public byte[] ToArray()
        {
            var result = new byte[_position];
            Buffer.BlockCopy(_buffer, 0, result, 0, _position);
            return result;
        }

        /// <summary>复用同一个 writer 时调用，避免每次 Flush 都 new 数组。</summary>
        public void Reset() => _position = 0;

        void Ensure(int size)
        {
            if (_position + size <= _buffer.Length) return;

            var capacity = _buffer.Length * 2;
            while (capacity < _position + size) capacity *= 2;
            Array.Resize(ref _buffer, capacity);
        }

        static uint ZigZag(int value) => (uint)((value << 1) ^ (value >> 31));
    }
}
