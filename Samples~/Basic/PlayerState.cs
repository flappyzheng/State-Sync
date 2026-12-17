using StateSync;

namespace StateSyncSamples
{
    /// <summary>
    /// 最小状态类示例：服务端权威对象与客户端镜像对象共用同一份定义。
    /// </summary>
    [StateObject]
    public sealed partial class PlayerState
    {
        private long _coin;
        private string _name = string.Empty;
        private int _level;
        private SyncList<RoleState> _roles = new SyncList<RoleState>();
        private SyncMap<int, long> _shards = new SyncMap<int, long>();

        [Sync(1)]
        public long Coin { get => _coin; set => SetSync(1, ref _coin, value); }

        [Sync(2)]
        public string Name { get => _name; set => SetSync(2, ref _name, value); }

        [Sync(3)]
        public int Level { get => _level; set => SetSync(3, ref _level, value); }

        [Sync(4)]
        public SyncList<RoleState> Roles { get => _roles; set => SetSync(4, ref _roles, value); }

        [Sync(5)]
        public SyncMap<int, long> Shards { get => _shards; set => SetSync(5, ref _shards, value); }
    }

    [StateObject]
    public sealed partial class RoleState
    {
        private int _roleId;
        private int _level;

        [Sync(0)]
        public int RoleId { get => _roleId; set => SetSync(0, ref _roleId, value); }

        [Sync(1)]
        public int Level { get => _level; set => SetSync(1, ref _level, value); }
    }
}
