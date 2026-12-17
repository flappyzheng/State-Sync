using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace StateSync
{
    /// <summary>状态补丁的读端，与 <see cref="SyncWriter"/> 严格对称。截断/伪造的包直接抛 <see cref="InvalidDataException"/>。</summary>
    public sealed class SyncReader
    {
        readonly byte[] _buffer;
        int _position;

        public SyncReader(byte[] buffer, int offset = 0)
        {
            _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
            _position = offset;
        }

        public int Position => _position;

        public bool HasMore => _position < _buffer.Length;

        public byte ReadByte()
        {
            Ensure(1);
            return _buffer[_position++];
        }

        public bool ReadBool() => ReadByte() != 0;

        public uint ReadVarUInt()
        {
            uint result = 0;
            var shift = 0;

            while (true)
            {
                Ensure(1);
                var b = _buffer[_position++];
                result |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;

                shift += 7;
                if (shift > 35) throw new InvalidDataException("变长整数超过 5 字节，补丁已损坏");
            }

            return result;
        }

        public int ReadVarInt() => UnZigZag(ReadVarUInt());

        public ulong ReadVarULong()
        {
            ulong result = 0;
            var shift = 0;

            while (true)
            {
                Ensure(1);
                var b = _buffer[_position++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;

                shift += 7;
                if (shift > 63) throw new InvalidDataException("变长整数超过 10 字节，补丁已损坏");
            }
        }

        public long ReadVarLong()
        {
            var raw = ReadVarULong();
            return (long)(raw >> 1) ^ -(long)(raw & 1);
        }

        public float ReadFloat()
        {
            Ensure(4);
            var value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(_buffer.AsSpan(_position, 4)));
            _position += 4;
            return value;
        }

        public double ReadDouble()
        {
            Ensure(8);
            var value = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(_buffer.AsSpan(_position, 8)));
            _position += 8;
            return value;
        }

        public string ReadString()
        {
            var length = (int)ReadVarUInt();
            if (length == 0) return string.Empty;

            Ensure(length);
            var value = Encoding.UTF8.GetString(_buffer, _position, length);
            _position += length;
            return value;
        }

        void Ensure(int size)
        {
            if (_position + size > _buffer.Length)
            {
                throw new InvalidDataException($"补丁截断：pos={_position} need={size} length={_buffer.Length}");
            }
        }

        static int UnZigZag(uint value) => (int)(value >> 1) ^ -(int)(value & 1);
    }
}
