using System.Collections.Generic;
using System.IO;

namespace StateSync
{
    /// <summary>
    /// 一棵状态树的根（一个玩家 / 一个房间的权威状态）。ObjectId 是对象在注册列表里的下标，
    /// 注册顺序必须稳定——根对象集合是固定的（如 玩家/资源/背包），中途不增删根对象。
    ///
    /// 补丁格式（流式，读到结尾为止）：
    ///   u8 flags(bit0=full) | varint version | op*
    ///   op: varint header = (objectId &lt;&lt; 1) | 多字段标记
    ///       多字段时跟 varint fieldCount；单字段默认 1，省掉这个字节
    ///       然后 fieldCount × (varint fieldIdDelta, value)
    /// fieldId 按升序写增量，同一对象的 objectId/fieldId 不逐字段重复。
    ///
    /// 服务端：改对象属性 → Flush 调用 <see cref="TryBuildPatch"/> 取一包差量；
    /// 客户端：用同一份类定义注册相同顺序的对象 → <see cref="ApplyPatch"/> 应用并触发事件。
    /// </summary>
    public sealed class StateRoot
    {
        readonly List<SyncObject> _objects = new List<SyncObject>();
        readonly List<SyncObject> _dirty = new List<SyncObject>();

        /// <summary>复用同一个 writer：每次 Flush 都 new 一个 512 字节数组没必要。</summary>
        readonly SyncWriter _writer = new SyncWriter(512);

        uint _version;
        bool _needFull = true;

        public uint Version => _version;

        public int ObjectCount => _objects.Count;

        /// <summary>注册一个状态对象，返回它自己，方便链式取用。</summary>
        public T Add<T>(T value) where T : SyncObject
        {
            if (value == null) throw new System.ArgumentNullException(nameof(value));
            if (value.Root != null) throw new System.InvalidOperationException("该状态对象已注册到其它 StateRoot");

            value.Root = this;
            value.ObjectId = (ushort)_objects.Count;
            _objects.Add(value);

            if (value is ISyncContainerHost host)
            {
                host.BindSyncContainers();
            }

            return value;
        }

        public void MarkDirty(ushort objectId)
        {
            if (objectId >= _objects.Count) return;

            var obj = _objects[objectId];
            if (obj.InDirtyList) return;

            obj.InDirtyList = true;
            _dirty.Add(obj);
        }

        /// <summary>要求下一包走全量（首次发送、重连、客户端版本断档时用）。</summary>
        public void RequestFull() => _needFull = true;

        /// <summary>取一包待下发数据。没有变化返回 false，调用方不要发包。</summary>
        public bool TryBuildPatch(out byte[] bytes)
        {
            bytes = null!;

            var full = _needFull;
            if (!full && _dirty.Count == 0) return false;

            _writer.Reset();
            _writer.Full = full;
            _writer.WriteByte((byte)(full ? 1 : 0));
            _writer.WriteVarUInt(unchecked(_version + 1));

            var count = 0;
            if (full)
            {
                foreach (var obj in _objects) count += WriteObject(_writer, obj, null);
            }
            else
            {
                foreach (var obj in _dirty) count += WriteObject(_writer, obj, obj.Dirty);
            }

            if (count == 0)
            {
                // 只翻了 _needFull 但没内容，别发空包
                _needFull = false;
                foreach (var obj in _dirty)
                {
                    obj.Dirty.Clear();
                    obj.InDirtyList = false;
                }

                _dirty.Clear();
                return false;
            }

            _version++;
            _needFull = false;

            if (full)
            {
                foreach (var obj in _objects)
                {
                    obj.Dirty.Clear();
                    obj.InDirtyList = false;
                }
            }
            else
            {
                foreach (var obj in _dirty)
                {
                    obj.Dirty.Clear();
                    obj.InDirtyList = false;
                }
            }

            _dirty.Clear();
            bytes = _writer.ToArray();
            return true;
        }

        /// <summary>
        /// 把一包补丁应用回状态对象（客户端接收 / 服务端回放 / 单元测试）。
        /// 包不合法直接抛 <see cref="InvalidDataException"/>；整包应用期间变更事件延后到成功应用后统一派发。
        /// </summary>
        public void ApplyPatch(byte[] bytes)
        {
            ApplyPatch(bytes, null);
        }

        /// <summary>
        /// 应用补丁，并在批量事件派发前回调（如把最新状态投影到其它系统，避免事件回调读到旧视图）。
        /// </summary>
        public void ApplyPatch(byte[] bytes, System.Action? beforeDispatch)
        {
            SyncDispatch.Batch(() =>
            {
                ApplyPatchCore(bytes);
                beforeDispatch?.Invoke();
            });
        }

        void ApplyPatchCore(byte[] bytes)
        {
            var reader = new SyncReader(bytes);
            reader.ReadByte(); // flags：全量/差量对解释器来说没有区别，都是逐字段写值
            _version = reader.ReadVarUInt();

            while (reader.HasMore)
            {
                var header = reader.ReadVarUInt();
                var objectId = (int)(header >> 1);

                if (objectId < 0 || objectId >= _objects.Count)
                {
                    throw new InvalidDataException($"补丁里的 objectId={objectId} 越界，已注册 {_objects.Count} 个对象");
                }

                var fieldCount = (header & 1) != 0 ? reader.ReadVarUInt() : 1;
                if (fieldCount == 0 || fieldCount > DirtyMask.MaxFields)
                {
                    throw new InvalidDataException($"补丁里的 fieldCount={fieldCount} 越界");
                }

                var obj = _objects[objectId];
                var fieldId = 0;

                for (var i = 0u; i < fieldCount; i++)
                {
                    fieldId += (int)reader.ReadVarUInt();
                    obj.ReadField(reader, fieldId);
                }
            }
        }

        /// <summary>写一个对象的字段。mask 为 null 表示全量，写全部字段。</summary>
        static int WriteObject(SyncWriter writer, SyncObject obj, DirtyMask? mask)
        {
            var count = 0;
            for (var fieldId = 0; fieldId < obj.FieldCount; fieldId++)
            {
                if (!obj.IsFieldUsed(fieldId)) continue;
                if (mask.HasValue && !mask.Value.IsSet(fieldId)) continue;
                count++;
            }

            if (count == 0) return 0;

            // header 低一位标记「后面是否跟 fieldCount」：单字段省一个字节；多字段时 objectId 只写一次，字段号用增量
            writer.WriteVarUInt(((uint)obj.ObjectId << 1) | (count > 1 ? 1u : 0u));
            if (count > 1) writer.WriteVarUInt((uint)count);

            var previousFieldId = 0;
            for (var fieldId = 0; fieldId < obj.FieldCount; fieldId++)
            {
                if (!obj.IsFieldUsed(fieldId)) continue;
                if (mask.HasValue && !mask.Value.IsSet(fieldId)) continue;

                writer.WriteVarUInt((uint)(fieldId - previousFieldId));
                previousFieldId = fieldId;
                obj.WriteField(writer, fieldId);
            }

            return count;
        }
    }
}
