#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using StateSync;

namespace StateSyncVerify
{
    public enum TestRank
    {
        Bronze = 0,
        Silver = 1,
        Gold = 2,
    }

    [StateObject]
    public sealed partial class TestRole
    {
        private int _roleId;
        private int _level;
        private SyncList<int> _tags = new SyncList<int>();

        [Sync(0)]
        public int RoleId { get => _roleId; set => SetSync(0, ref _roleId, value); }

        [Sync(1)]
        public int Level { get => _level; set => SetSync(1, ref _level, value); }

        [Sync(2)]
        public SyncList<int> Tags { get => _tags; set => SetSync(2, ref _tags, value); }

        public TestRole()
        {
        }

        public TestRole(int roleId, int level)
        {
            RoleId = roleId;
            Level = level;
        }
    }

    [StateObject]
    public sealed partial class TestPlayer
    {
        private long _coin;
        private string _name = string.Empty;
        private int _level;
        private TestRole _primary = new TestRole { RoleId = 1, Level = 1 };
        private SyncList<TestRole> _roles = new SyncList<TestRole>();
        private SyncList<int> _groupIds = new SyncList<int>();
        private SyncMap<int, long> _shards = new SyncMap<int, long>();
        private SyncMap<string, TestRole> _roleMap = new SyncMap<string, TestRole>();
        private TestRank _rank;

        [Sync(1)]
        public long Coin { get => _coin; set => SetSync(1, ref _coin, value); }

        [Sync(3)]
        public string Name { get => _name; set => SetSync(3, ref _name, value); }

        [Sync(4)]
        public int Level { get => _level; set => SetSync(4, ref _level, value); }

        [Sync(5)]
        public TestRole Primary { get => _primary; set => SetSync(5, ref _primary, value); }

        [Sync(8)]
        public SyncList<TestRole> Roles { get => _roles; set => SetSync(8, ref _roles, value); }

        [Sync(9)]
        public SyncList<int> GroupIds { get => _groupIds; set => SetSync(9, ref _groupIds, value); }

        [Sync(10)]
        public SyncMap<int, long> Shards { get => _shards; set => SetSync(10, ref _shards, value); }

        [Sync(11)]
        public SyncMap<string, TestRole> RoleMap { get => _roleMap; set => SetSync(11, ref _roleMap, value); }

        [Sync(12)]
        public TestRank Rank { get => _rank; set => SetSync(12, ref _rank, value); }
    }


    [StateObject]
    public partial class TestBaseState
    {
        private int _code;

        [Sync(0)]
        public int Code { get => _code; set => SetSync(0, ref _code, value); }
    }

    [StateObject]
    public partial class TestDerivedState : TestBaseState
    {
        private int _extra;
        private SyncList<int> _items = new SyncList<int>();

        [Sync(1)]
        public int Extra { get => _extra; set => SetSync(1, ref _extra, value); }

        [Sync(2)]
        public SyncList<int> Items { get => _items; set => SetSync(2, ref _items, value); }
    }

    public static class Program
    {
        private static int _passed;
        private static int _failed;

        private static void Check(bool condition, string name)
        {
            if (condition)
            {
                _passed++;
            }
            else
            {
                _failed++;
                Console.WriteLine("FAIL: " + name);
            }
        }

        private static (StateRoot Source, TestPlayer Player) BuildSource()
        {
            var root = new StateRoot();
            var player = root.Add(new TestPlayer());
            player.Coin = 10000;
            player.Name = "玩家一";
            player.Level = 7;
            player.Rank = TestRank.Gold;
            player.Primary.RoleId = 100;
            player.Primary.Level = 3;
            player.Roles.Add(new TestRole(10001, 1));
            player.Roles.Add(new TestRole(20003, 5));
            player.Roles[0].Tags.Add(11);
            player.Roles[0].Tags.Add(12);
            player.GroupIds.Add(10001);
            player.GroupIds.Add(20003);
            player.Shards[10001] = 5;
            player.Shards[10002] = 0;
            player.RoleMap["main"] = new TestRole(40001, 3);
            player.RoleMap["sub"] = new TestRole(20003, 7);
            return (root, player);
        }

        private static (StateRoot Target, TestPlayer Player) BuildTarget()
        {
            var root = new StateRoot();
            var player = root.Add(new TestPlayer());
            return (root, player);
        }

        public static int Main()
        {
            TestFullRoundtrip();
            TestScalarDelta();
            TestUnchangedNoPatch();
            TestNoHoleFields();
            TestObjectListDeltaAndStructure();
            TestScalarListEvents();
            TestScalarMapDelta();
            TestObjectMapDelta();
            TestNestedContainerInsideElement();
            TestDeferredEvents();
            TestInvalidPatches();
            TestSameObjectMultipleFields();
            TestFullRequestVersion();
            TestScalarListDeltaMode();
            TestUninitializedContainers();
            TestDerivedStateObject();
            TestFieldChangedEvents();
            TestObjectElementChangeEvents();
            TestNotifyAllFields();
            TestBatchAndSilent();
            TestDerivedStateEvents();

            Console.WriteLine($"StateSync verify: {_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }

        private static void TestFullRoundtrip()
        {
            var (source, player) = BuildSource();
            source.RequestFull();
            Check(source.TryBuildPatch(out var bytes), "full patch built");

            var (target, tplayer) = BuildTarget();
            target.ApplyPatch(bytes);

            Check(tplayer.Coin == 10000 && tplayer.Name == "玩家一" && tplayer.Level == 7, "full roundtrip scalars");
            Check(tplayer.Rank == TestRank.Gold, "full roundtrip enum");
            Check(tplayer.Primary.RoleId == 100 && tplayer.Primary.Level == 3, "full roundtrip single nested object");
            Check(tplayer.Roles.Count == 2 && tplayer.Roles[0].RoleId == 10001 && tplayer.Roles[1].Level == 5, "full roundtrip object list");
            Check(tplayer.Roles[0].Tags.Count == 2 && tplayer.Roles[0].Tags[1] == 12, "full roundtrip list inside element");
            Check(tplayer.GroupIds.Count == 2 && tplayer.GroupIds[0] == 10001 && tplayer.GroupIds[1] == 20003, "full roundtrip scalar list");
            Check(tplayer.Shards.Count == 2 && tplayer.Shards[10001] == 5 && tplayer.Shards[10002] == 0, "full roundtrip scalar map");
            Check(tplayer.RoleMap.Count == 2 && tplayer.RoleMap["main"].RoleId == 40001 && tplayer.RoleMap["sub"].Level == 7, "full roundtrip object map");
            Check(target.Version == 1, "version increments to 1");
        }

        private static void TestScalarDelta()
        {
            var (source, player) = BuildSource();
            source.RequestFull();
            source.TryBuildPatch(out _);

            player.Coin = 999;
            Check(source.TryBuildPatch(out var diff), "scalar delta built");
            Check(diff.Length <= 8, $"scalar delta small ({diff.Length} bytes)");

            var (target, tplayer) = BuildTarget();
            target.ApplyPatch(diff);
            Check(tplayer.Coin == 999, "scalar delta applied");
            Check(tplayer.Name == string.Empty, "scalar delta only writes changed field");
        }

        private static void TestUnchangedNoPatch()
        {
            var (source, player) = BuildSource();
            source.RequestFull();
            source.TryBuildPatch(out _);

            player.Coin = 10000;
            player.Name = "玩家一";
            Check(!source.TryBuildPatch(out _), "unchanged assignment produces no patch");
        }

        private static void TestNoHoleFields()
        {
            var (source, _) = BuildSource();
            source.RequestFull();
            source.TryBuildPatch(out var bytes);

            var (target, _) = BuildTarget();
            target.ApplyPatch(bytes);
            Check(bytes.Length < 160, $"full patch compact without hole fields ({bytes.Length} bytes)");
        }

        private static void TestObjectListDeltaAndStructure()
        {
            var (source, player) = BuildSource();
            var (target, tplayer) = BuildTarget();
            source.RequestFull();
            source.TryBuildPatch(out var full);
            target.ApplyPatch(full);

            // 元素原地改字段 + NotifyChanged 置脏父字段 → 只发变化元素的变化字段
            player.Roles[1].Level = 6;
            player.Roles.NotifyChanged();
            Check(source.TryBuildPatch(out var diff), "object list element delta built");
            Check(diff.Length < 20, $"object list element delta small ({diff.Length} bytes)");
            target.ApplyPatch(diff);
            Check(tplayer.Roles.Count == 2 && tplayer.Roles[0].Level == 1 && tplayer.Roles[1].Level == 6, "object list element delta applied");
            Check(tplayer.Roles[1].RoleId == 20003, "unchanged element field preserved");

            // 增元素 → 回落整表
            player.Roles.Add(new TestRole(30001, 3));
            Check(source.TryBuildPatch(out var grown), "object list add built");
            target.ApplyPatch(grown);
            Check(tplayer.Roles.Count == 3 && tplayer.Roles[2].RoleId == 30001 && tplayer.Roles[2].Level == 3, "object list add applied");

            // 删元素 → 回落整表
            player.Roles.RemoveAt(0);
            Check(source.TryBuildPatch(out var shrunk), "object list remove built");
            target.ApplyPatch(shrunk);
            Check(tplayer.Roles.Count == 2 && tplayer.Roles[0].RoleId == 20003 && tplayer.Roles[1].RoleId == 30001, "object list remove applied");
        }

        private static void TestScalarListEvents()
        {
            var (target, tplayer) = BuildTarget();
            var added = new List<int>();
            var removed = new List<int>();
            var changed = new List<(int oldValue, int newValue, int index)>();
            tplayer.GroupIds.OnAdd += (index, item) => added.Add(item);
            tplayer.GroupIds.OnRemove += (index, item) => removed.Add(item);
            tplayer.GroupIds.OnChange += (index, oldValue, newValue) => changed.Add((oldValue, newValue, index));

            var source = new StateRoot();
            var player = source.Add(new TestPlayer());
            player.GroupIds.Add(10);
            player.GroupIds.Add(20);
            source.RequestFull();
            source.TryBuildPatch(out var bytes);
            target.ApplyPatch(bytes);

            Check(tplayer.GroupIds.Count == 2 && tplayer.GroupIds[1] == 20, "scalar list full applied");
            Check(added.Count == 2 && added[0] == 10 && added[1] == 20, "scalar list OnAdd events");

            added.Clear();
            player.GroupIds[1] = 25;
            Check(source.TryBuildPatch(out var diff), "scalar list change patch built");
            target.ApplyPatch(diff);
            Check(tplayer.GroupIds[1] == 25, "scalar list change applied");
            Check(changed.Count == 1 && changed[0].oldValue == 20 && changed[0].newValue == 25 && changed[0].index == 1, "scalar list OnChange event");

            player.GroupIds.RemoveAt(0);
            Check(source.TryBuildPatch(out diff), "scalar list remove patch built");
            target.ApplyPatch(diff);
            Check(tplayer.GroupIds.Count == 1 && tplayer.GroupIds[0] == 25, "scalar list remove applied");
            Check(removed.Count == 1 && removed[0] == 25, "scalar list OnRemove event");
        }

        private static void TestScalarMapDelta()
        {
            var (source, player) = BuildSource();
            var (target, tplayer) = BuildTarget();
            source.RequestFull();
            source.TryBuildPatch(out var full);
            target.ApplyPatch(full);
            Check(tplayer.Shards[10001] == 5 && tplayer.Shards[10002] == 0, "scalar map full applied");

            var added = new List<(int key, long value)>();
            var changed = new List<(int key, long oldValue, long newValue)>();
            tplayer.Shards.OnAdd += (key, value) => added.Add((key, value));
            tplayer.Shards.OnChange += (key, oldValue, newValue) => changed.Add((key, oldValue, newValue));

            player.Shards[10002] = 9;
            player.Shards.NotifyChanged();
            Check(source.TryBuildPatch(out var diff), "scalar map change delta built");
            Check(diff.Length < 14, $"scalar map change delta small ({diff.Length} bytes)");
            target.ApplyPatch(diff);
            Check(tplayer.Shards[10002] == 9 && tplayer.Shards[10001] == 5, "scalar map change applied");
            Check(changed.Count == 1 && changed[0].key == 10002 && changed[0].oldValue == 0 && changed[0].newValue == 9, "scalar map OnChange event");

            player.Shards[10003] = 77;
            player.Shards.NotifyChanged();
            Check(source.TryBuildPatch(out var addDiff), "scalar map add delta built");
            Check(addDiff.Length < 16, $"scalar map add delta small ({addDiff.Length} bytes)");
            target.ApplyPatch(addDiff);
            Check(tplayer.Shards[10003] == 77 && tplayer.Shards[10001] == 5, "scalar map add applied");
            Check(added.Count == 1 && added[0].key == 10003 && added[0].value == 77, "scalar map OnAdd event");
        }

        private static void TestObjectMapDelta()
        {
            var (source, player) = BuildSource();
            var (target, tplayer) = BuildTarget();
            source.RequestFull();
            source.TryBuildPatch(out var full);
            target.ApplyPatch(full);

            var added = new List<string>();
            tplayer.RoleMap.OnAdd += (key, value) => added.Add(key);

            player.RoleMap["main"].Level = 9;
            player.RoleMap["extra"] = new TestRole(50001, 2);
            player.RoleMap.NotifyChanged();
            Check(source.TryBuildPatch(out var diff), "object map delta built");
            target.ApplyPatch(diff);

            Check(tplayer.RoleMap["main"].Level == 9 && tplayer.RoleMap["main"].RoleId == 40001, "object map element field delta applied");
            Check(tplayer.RoleMap["extra"].RoleId == 50001 && tplayer.RoleMap["extra"].Level == 2, "object map new key applied");
            Check(added.Count == 1 && added[0] == "extra", "object map OnAdd event");
        }

        private static void TestNestedContainerInsideElement()
        {
            var (source, player) = BuildSource();
            var (target, tplayer) = BuildTarget();
            source.RequestFull();
            source.TryBuildPatch(out var full);
            target.ApplyPatch(full);
            Check(tplayer.Roles[0].Tags.Count == 2, "nested tags full applied");

            player.Roles[0].Tags.Add(13);
            player.Roles.NotifyChanged();
            Check(source.TryBuildPatch(out var diff), "nested container change patch built");
            target.ApplyPatch(diff);
            Check(tplayer.Roles[0].Tags.Count == 3 && tplayer.Roles[0].Tags[2] == 13, "nested container change applied");
        }

        private static void TestDeferredEvents()
        {
            var (source, player) = BuildSource();
            var (target, tplayer) = BuildTarget();

            string? nameSeenInCoinHandler = null;
            var order = new List<string>();
            tplayer.CoinChanged += (newValue, oldValue) =>
            {
                nameSeenInCoinHandler = tplayer.Name;
                order.Add("coin");
            };
            tplayer.NameChanged += (newValue, oldValue) => order.Add("name");

            source.RequestFull();
            source.TryBuildPatch(out _);

            player.Coin = 555;
            player.Name = "新名字";
            Check(source.TryBuildPatch(out var diff), "multi field patch built");

            // 清掉客户端初始 _needFull，验证应用补丁不会把客户端置脏
            target.RequestFull();
            target.TryBuildPatch(out _);
            target.ApplyPatch(diff);

            Check(tplayer.Coin == 555 && tplayer.Name == "新名字", "multi field patch applied");
            Check(nameSeenInCoinHandler == "新名字", "events dispatched after whole patch applied");
            Check(order.Count == 2 && order[0] == "coin" && order[1] == "name", "events dispatched in field order");

            // 应用补丁过程中不应该触发业务状态修改导致的脏标记
            Check(!target.TryBuildPatch(out _), "apply does not dirty client root");
        }

        private static void TestInvalidPatches()
        {
            var (source, _) = BuildSource();
            source.RequestFull();
            source.TryBuildPatch(out var bytes);

            var (target, tplayer) = BuildTarget();
            var threw = false;
            try
            {
                target.ApplyPatch(bytes[..3]);
            }
            catch (InvalidDataException)
            {
                threw = true;
            }

            Check(threw && tplayer.Name == string.Empty, "truncated patch throws without partial apply");

            threw = false;
            try
            {
                target.ApplyPatch(new byte[] { 1, 1, 1, 0 }); // fieldCount = 0
            }
            catch (InvalidDataException)
            {
                threw = true;
            }

            Check(threw, "fieldCount zero rejected");

            threw = false;
            try
            {
                target.ApplyPatch(new byte[] { 1, 1, 18, 1, 0 }); // objectId = 9 (out of range)
            }
            catch (InvalidDataException)
            {
                threw = true;
            }

            Check(threw, "unknown objectId rejected");

            threw = false;
            try
            {
                // flags=full, version=1, objectId=0 single field, fieldIdDelta=77 (unknown field)
                target.ApplyPatch(new byte[] { 1, 1, 0, 77, 0 });
            }
            catch (InvalidDataException)
            {
                threw = true;
            }

            Check(threw, "unknown fieldId rejected");
        }

        private static void TestSameObjectMultipleFields()
        {
            var (source, player) = BuildSource();
            source.RequestFull();
            source.TryBuildPatch(out _);

            player.Name = "玩家二";
            player.Coin = 20000;
            Check(source.TryBuildPatch(out var diff), "two fields same object patch built");

            var (target, tplayer) = BuildTarget();
            target.ApplyPatch(diff);
            Check(tplayer.Name == "玩家二" && tplayer.Coin == 20000, "two fields same object applied");
        }

        private static void TestFullRequestVersion()
        {
            var (source, player) = BuildSource();
            source.RequestFull();
            source.TryBuildPatch(out _);
            Check(source.Version == 1, "version 1 after full");

            player.Coin = 1;
            source.TryBuildPatch(out _);
            Check(source.Version == 2, "version 2 after delta");

            source.RequestFull();
            Check(source.TryBuildPatch(out var full), "full resync patch built");
            Check(source.Version == 3, "version 3 after resync");

            var (target, tplayer) = BuildTarget();
            target.ApplyPatch(full);
            Check(target.Version == 3 && tplayer.Coin == 1 && tplayer.Name == "玩家一", "resync full patch restores state and version");
        }

        private static void TestScalarListDeltaMode()
        {
            // 生成器读端同时支持 mode=1 的标量列表元素差量（为未来/兼容保留）
            var w = new SyncWriter();
            w.WriteByte(0); // flags full
            w.WriteVarUInt(3);
            w.WriteVarUInt(0); // objectId 0, single field
            w.WriteVarUInt(9); // fieldId 9 (GroupIds)
            w.WriteByte(1); // mode delta
            w.WriteVarUInt(1); // one element change
            w.WriteVarUInt(1); // index 1
            w.WriteVarInt(99);

            var (target, tplayer) = BuildTarget();
            tplayer.GroupIds.Add(5);
            tplayer.GroupIds.Add(6);
            target.ApplyPatch(w.ToArray());
            Check(tplayer.GroupIds.Count == 2 && tplayer.GroupIds[0] == 5 && tplayer.GroupIds[1] == 99, "scalar list delta mode applied");
        }

        private static void TestUninitializedContainers()
        {
            var root = new StateRoot();
            var player = root.Add(new LazyPlayer());

            // 初始值里已经 new 好的 SyncList：StateRoot.Add 通过 ISyncContainerHost 自动绑定
            player.Items.Add(1);
            root.RequestFull();
            root.TryBuildPatch(out _);
            player.Items.Add(2);
            Check(root.TryBuildPatch(out var diff), "auto-bound initial SyncList marks field dirty");

            var target = new StateRoot();
            var tplayer = target.Add(new LazyPlayer());
            target.ApplyPatch(diff);
            Check(tplayer.Items.Count == 2 && tplayer.Items[0] == 1 && tplayer.Items[1] == 2, "auto-bound list diff applied to fresh client");

            // 属性从未初始化的容器：客户端读补丁时自动 new 并应用
            player.Bag = new SyncMap<string, int>();
            player.Bag["a"] = 1;
            Check(root.TryBuildPatch(out var mapDiff), "lazy map patch built");
            target.ApplyPatch(mapDiff);
            Check(tplayer.Bag.Count == 1 && tplayer.Bag["a"] == 1, "null container created on client");
        }

        private static void TestDerivedStateObject()
        {
            var sourceRoot = new StateRoot();
            var source = sourceRoot.Add(new TestDerivedState());
            source.Code = 1;
            source.Extra = 2;
            source.Items.Add(3);
            sourceRoot.RequestFull();
            Check(sourceRoot.TryBuildPatch(out var full), "derived state full patch");

            var targetRoot = new StateRoot();
            var target = targetRoot.Add(new TestDerivedState());
            targetRoot.ApplyPatch(full);
            Check(target.Code == 1 && target.Extra == 2 && target.Items.Count == 1 && target.Items[0] == 3, "derived state full roundtrip");

            source.Code = 4;
            source.Extra = 5;
            source.Items.Add(6);
            Check(sourceRoot.TryBuildPatch(out var diff), "derived state diff patch");
            targetRoot.ApplyPatch(diff);
            Check(target.Code == 4 && target.Extra == 5 && target.Items.Count == 2 && target.Items[1] == 6, "derived state diff roundtrip");
        }


        private static void TestFieldChangedEvents()
        {
            var (source, player) = BuildSource();
            source.RequestFull();
            source.TryBuildPatch(out var full);

            var (target, tplayer) = BuildTarget();
            var events = new List<string>();
            long coinNew = -1, coinOld = -1;
            string? nameNew = null;
            tplayer.CoinChanged += (newValue, oldValue) => { events.Add("coin"); coinNew = newValue; coinOld = oldValue; };
            tplayer.NameChanged += (newValue, oldValue) => { events.Add("name"); nameNew = newValue; };
            tplayer.PrimaryChanged += (newValue, oldValue) => events.Add("primary");
            tplayer.RolesChanged += (newValue, oldValue) => events.Add("roles");
            tplayer.Roles.OnAdd += (index, role) => events.Add("role_add:" + role.RoleId);
            tplayer.GroupIdsChanged += (newValue, oldValue) => events.Add("groupIds");
            tplayer.ShardsChanged += (newValue, oldValue) => events.Add("shards");
            tplayer.RoleMapChanged += (newValue, oldValue) => events.Add("roleMap");

            target.ApplyPatch(full);

            Check(coinNew == 10000 && coinOld == 0, "scalar Changed receives (newValue, oldValue)");
            Check(nameNew == "玩家一", "string Changed receives new value");
            Check(events.Contains("primary"), "object field Changed fired on full apply");
            Check(events.Contains("roles") && events.Contains("role_add:10001") && events.Contains("role_add:20003"), "list field Changed + OnAdd fired on full apply");
            Check(events.Contains("groupIds") && events.Contains("shards") && events.Contains("roleMap"), "collection field Changed events fired on full apply");

            var before = events.Count;
            tplayer.Coin = 10000;
            Check(events.Count == before, "assigning same scalar value emits no Changed event");
            tplayer.Coin = 12345;
            Check(coinNew == 12345 && coinOld == 10000, "local setter emits Changed(new, old)");
        }

        private static void TestObjectElementChangeEvents()
        {
            var (source, player) = BuildSource();
            var (target, tplayer) = BuildTarget();
            source.RequestFull();
            source.TryBuildPatch(out var full);
            target.ApplyPatch(full);

            var listChanged = new List<(int index, TestRole item)>();
            var mapChanged = new List<(string key, TestRole item)>();
            var listFieldChanged = 0;
            var mapFieldChanged = 0;
            tplayer.Roles.OnChange += (index, oldValue, newValue) => listChanged.Add((index, newValue));
            tplayer.RolesChanged += (newValue, oldValue) => listFieldChanged++;
            tplayer.RoleMap.OnChange += (key, oldValue, newValue) => mapChanged.Add((key, newValue));
            tplayer.RoleMapChanged += (newValue, oldValue) => mapFieldChanged++;

            player.Roles[1].Level = 6;
            player.Roles.NotifyChanged();
            player.RoleMap["main"].Level = 9;
            player.RoleMap.NotifyChanged();
            source.TryBuildPatch(out var diff);
            target.ApplyPatch(diff);

            Check(tplayer.Roles[1].Level == 6, "object list delta applied");
            Check(listChanged.Count == 1 && listChanged[0].index == 1 && ReferenceEquals(listChanged[0].item, tplayer.Roles[1]), "object list OnChange(index, old, new) fired");
            Check(tplayer.RoleMap["main"].Level == 9, "object map delta applied");
            Check(mapChanged.Count == 1 && mapChanged[0].key == "main" && ReferenceEquals(mapChanged[0].item, tplayer.RoleMap["main"]), "object map OnChange(key, old, new) fired");
            Check(listFieldChanged == 1 && mapFieldChanged == 1, "parent collection field Changed fired once per patch");
        }

        private static void TestNotifyAllFields()
        {
            var (_, player) = BuildTarget();
            player.Coin = 7;
            player.Name = "n";

            var fired = new List<string>();
            var coinArgs = (newValue: 0L, oldValue: 0L);
            player.CoinChanged += (newValue, oldValue) => { fired.Add("coin"); coinArgs = (newValue, oldValue); };
            player.NameChanged += (newValue, oldValue) => fired.Add("name");
            player.PrimaryChanged += (newValue, oldValue) => fired.Add("primary");
            player.RolesChanged += (newValue, oldValue) => fired.Add("roles");
            player.GroupIdsChanged += (newValue, oldValue) => fired.Add("groupIds");
            player.ShardsChanged += (newValue, oldValue) => fired.Add("shards");
            player.RoleMapChanged += (newValue, oldValue) => fired.Add("roleMap");
            player.RankChanged += (newValue, oldValue) => fired.Add("rank");

            player.NotifyAllFields();

            Check(fired.Contains("coin") && fired.Contains("name") && fired.Contains("primary") && fired.Contains("roles")
                && fired.Contains("groupIds") && fired.Contains("shards") && fired.Contains("roleMap") && fired.Contains("rank"),
                "NotifyAllFields fires every field event");
            Check(coinArgs.newValue == 7 && coinArgs.oldValue == 7, "NotifyAllFields passes (value, value)");
        }

        private static void TestBatchAndSilent()
        {
            var (_, player) = BuildTarget();
            player.Coin = 1;
            player.Name = "a";

            var order = new List<string>();
            string? coinSawName = null;
            long coinNew = 0;
            player.CoinChanged += (newValue, oldValue) => { order.Add("coin:" + newValue); coinNew = newValue; coinSawName = player.Name; };
            player.NameChanged += (newValue, oldValue) => order.Add("name:" + newValue);

            SyncDispatch.Batch(() =>
            {
                player.Coin = 2;
                player.Name = "b";
                Check(order.Count == 0, "Batch defers events until completion");
            });
            Check(coinNew == 2 && coinSawName == "b", "Batch handlers see whole batch applied");
            Check(order.Count == 2 && order[0] == "coin:2" && order[1] == "name:b", "Batch events dispatched in order");

            order.Clear();
            SyncDispatch.Silent(() =>
            {
                player.Coin = 3;
                player.Name = "c";
            });
            Check(order.Count == 0 && player.Coin == 3 && player.Name == "c", "Silent applies values without events");

            var (silentRoot, silentPlayer) = BuildTarget();
            silentRoot.RequestFull();
            silentRoot.TryBuildPatch(out _);
            SyncDispatch.Silent(() => { silentPlayer.Coin = 5; });
            Check(silentPlayer.Coin == 5 && !silentRoot.TryBuildPatch(out _), "Silent does not dirty state");

            var threw = false;
            try
            {
                SyncDispatch.Batch(() =>
                {
                    player.Coin = 4;
                    throw new InvalidOperationException("boom");
                });
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            Check(threw && order.Count == 0, "failed Batch aborts queued events");
        }

        private static void TestDerivedStateEvents()
        {
            var root = new StateRoot();
            var state = root.Add(new TestDerivedState());
            state.Code = 1;
            state.Extra = 2;
            state.Items.Add(3);
            root.RequestFull();
            root.TryBuildPatch(out var full);

            var targetRoot = new StateRoot();
            var target = targetRoot.Add(new TestDerivedState());
            var fired = new List<string>();
            target.CodeChanged += (newValue, oldValue) => fired.Add("code:" + newValue);
            target.ExtraChanged += (newValue, oldValue) => fired.Add("extra:" + newValue);
            target.ItemsChanged += (newValue, oldValue) => fired.Add("items");
            targetRoot.ApplyPatch(full);
            Check(fired.Contains("code:1") && fired.Contains("extra:2") && fired.Contains("items"), "derived class base + own events fired");

            fired.Clear();
            state.Code = 4;
            state.Extra = 5;
            root.TryBuildPatch(out var diff);
            targetRoot.ApplyPatch(diff);
            Check(target.Code == 4 && target.Extra == 5, "derived state delta values");
            Check(fired.Count == 2 && fired.Contains("code:4") && fired.Contains("extra:5"), "derived events dispatch for base and own fields");
        }

    }

    [StateObject]
    public sealed partial class LazyPlayer
    {
        private SyncList<int> _items = new SyncList<int>();
        private SyncMap<string, int>? _bag;

        [Sync(1)]
        public SyncList<int> Items { get => _items; set => SetSync(1, ref _items, value); }

        [Sync(2)]
        public SyncMap<string, int> Bag { get => _bag!; set => SetSync(2, ref _bag, value); }
    }
}
