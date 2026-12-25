using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Persistence
{
    /// <summary>
    /// P3 文件级持久化边界。目录结构：
    ///   snapshots/snap-000001.json      不可变完整快照
    ///   worldlines/wl-xxxxx-0.json      世界线种子与谱系
    ///   worlds/world-xxxxx.json         ActiveWorldlineId
    /// 同一世界线可保存多份快照；读档必须创建新世界线并生成新 Seed，旧快照不改。
    /// 时间只用于元数据，正式玩法由系统熵生成新 Seed；测试可注入固定时钟与显式 Seed。
    /// </summary>
    public sealed class WorldlineService
    {
        private readonly string _root;
        private readonly Func<DateTime> _utcNow;
        private readonly object _gate = new object();

        public WorldlineService(string rootDirectory, Func<DateTime> utcNow)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
                throw new ArgumentException("必须提供持久化根目录", nameof(rootDirectory));
            _root = Path.GetFullPath(rootDirectory);
            _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
        }

        public string RootDirectory { get { return _root; } }
        public string SnapshotsDirectory { get { return Path.Combine(_root, "snapshots"); } }
        public string WorldlinesDirectory { get { return Path.Combine(_root, "worldlines"); } }
        public string WorldsDirectory { get { return Path.Combine(_root, "worlds"); } }

        // ---------- 创建与保存 ----------

        /// <summary>登记新世界并写入第 0 份快照（年份可大于 0，用于导入/调试）。</summary>
        public WorldRecord CreateWorld(WorldState world, string reason = "NEW_WORLD")
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            ValidateWorldMetadata(world);
            lock (_gate)
            {
                EnsureDirectories();
                string worldId = world.WorldId;
                string worldPath = WorldPath(worldId);
                if (File.Exists(worldPath))
                    throw new InvalidOperationException("世界已存在，不能重复创建: " + worldId);

                string worldlineId = string.IsNullOrWhiteSpace(world.WorldlineId)
                    ? "wl-" + ShortSeed(world.Seed) + "-0" : world.WorldlineId;
                EnsureSafeId(worldlineId, "WorldlineId");
                if (File.Exists(WorldlinePath(worldlineId)))
                    throw new InvalidOperationException("世界线已存在: " + worldlineId);

                DateTime now = NowUtc();
                WorldState state = SnapshotSerializer.CloneState(world);
                state.WorldId = worldId;
                state.WorldlineId = worldlineId;
                state.SchemaVersion = SnapshotSerializer.CurrentSchemaVersion;

                string snapshotId = NextSnapshotId();
                WorldSnapshot snapshot = SnapshotSerializer.CreateSnapshot(
                    state, snapshotId, reason, null, null, now, worldlineId);

                var record = new WorldlineRecord
                {
                    WorldlineId = worldlineId,
                    WorldId = worldId,
                    Seed = state.Seed,
                    StartYear = state.Year,
                    Reason = reason,
                    LineageDepth = 0,
                    InitialSnapshotId = snapshotId,
                    LatestSnapshotId = snapshotId,
                    CreatedAtUtc = now
                };
                var worldRecord = new WorldRecord
                {
                    WorldId = worldId,
                    ActiveWorldlineId = worldlineId,
                    InitialWorldlineId = worldlineId,
                    CreatedAtUtc = now
                };

                WriteSnapshot(snapshot);
                WriteWorldline(record);
                WriteWorld(worldRecord);
                return worldRecord;
            }
        }

        /// <summary>保存当前活动世界线的完整快照；不修改旧快照，并把 LatestSnapshotId 前移。</summary>
        public WorldSnapshot SaveSnapshot(WorldState world, string reason = "MANUAL_SAVE")
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            ValidateWorldMetadata(world);
            lock (_gate)
            {
                EnsureDirectories();
                WorldRecord worldRecord = ReadWorld(world.WorldId);
                WorldlineRecord line = ReadWorldline(worldRecord.ActiveWorldlineId);
                if (!string.Equals(world.WorldlineId, line.WorldlineId, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        "世界状态所属世界线与当前活动世界线不一致: " + world.WorldlineId + " != " + line.WorldlineId);
                if (!string.Equals(world.Seed, line.Seed, StringComparison.Ordinal))
                    throw new InvalidOperationException("世界状态 Seed 与世界线记录不一致，不能保存");

                DateTime now = NowUtc();
                string snapshotId = NextSnapshotId();
                WorldSnapshot snapshot = SnapshotSerializer.CreateSnapshot(
                    world, snapshotId, reason, line.LatestSnapshotId, line.WorldlineId, now,
                    line.WorldlineId);
                WriteSnapshot(snapshot);
                line.LatestSnapshotId = snapshotId;
                WriteWorldline(line);
                return snapshot;
            }
        }

        // ---------- 读档 / 另存新世界线 ----------

        public WorldlineLoadResult ContinueFromSnapshot(string snapshotId, string newSeed = null,
            string reason = "LOAD", string newWorldlineId = null)
        {
            return ContinueFromSnapshot(LoadSnapshot(snapshotId), newSeed, reason, newWorldlineId);
        }

        /// <summary>
        /// 从给定快照开新世界线：仅替换 Seed 与 WorldlineId，年份、词库、规则、历史等全部继承。
        /// 生成并写入新世界线的初始快照，父节点指向被读取快照；旧快照文件不改动。
        /// </summary>
        public WorldlineLoadResult ContinueFromSnapshot(WorldSnapshot source, string newSeed = null,
            string reason = "LOAD", string newWorldlineId = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            SnapshotSerializer.ValidateSnapshot(source);
            lock (_gate)
            {
                EnsureDirectories();
                if (source.State == null) throw new InvalidOperationException("快照缺少 WorldState");
                string seed = string.IsNullOrWhiteSpace(newSeed) ? GenerateSeed() : newSeed;
                string worldId = source.WorldId ?? source.State.WorldId;
                if (string.IsNullOrWhiteSpace(worldId)) throw new InvalidOperationException("快照缺少 WorldId");
                EnsureSafeId(worldId, "WorldId");
                string parentSnapshotId = source.SnapshotId;
                string parentWorldlineId = source.WorldlineId ?? source.State.WorldlineId;
                if (!string.IsNullOrWhiteSpace(parentWorldlineId))
                    EnsureSafeId(parentWorldlineId, "ParentWorldlineId");

                string lineId = string.IsNullOrWhiteSpace(newWorldlineId)
                    ? NextWorldlineId(worldId, seed)
                    : newWorldlineId;
                EnsureSafeId(lineId, "WorldlineId");
                if (File.Exists(WorldlinePath(lineId)))
                    throw new InvalidOperationException("目标世界线已存在: " + lineId);

                WorldlineRecord parentLine = null;
                if (!string.IsNullOrWhiteSpace(parentWorldlineId)
                    && File.Exists(WorldlinePath(parentWorldlineId)))
                    parentLine = ReadWorldline(parentWorldlineId);

                DateTime now = NowUtc();
                WorldState state = SnapshotSerializer.CloneState(source.State);
                state.WorldId = worldId;
                state.WorldlineId = lineId;
                state.Seed = seed;
                state.SchemaVersion = SnapshotSerializer.CurrentSchemaVersion;

                string snapshotId = NextSnapshotId();
                WorldSnapshot snapshot = SnapshotSerializer.CreateSnapshot(
                    state, snapshotId, reason, parentSnapshotId, parentWorldlineId, now, lineId);

                var line = new WorldlineRecord
                {
                    WorldlineId = lineId,
                    WorldId = worldId,
                    Seed = seed,
                    ParentWorldlineId = parentWorldlineId,
                    ParentSnapshotId = parentSnapshotId,
                    StartYear = source.Year,
                    Reason = reason,
                    LineageDepth = parentLine != null ? parentLine.LineageDepth + 1 : 1,
                    InitialSnapshotId = snapshotId,
                    LatestSnapshotId = snapshotId,
                    CreatedAtUtc = now
                };

                WorldRecord world = File.Exists(WorldPath(worldId)) ? ReadWorld(worldId) : null;
                if (world == null)
                {
                    world = new WorldRecord
                    {
                        WorldId = worldId,
                        InitialWorldlineId = parentWorldlineId,
                        CreatedAtUtc = now
                    };
                }
                world.ActiveWorldlineId = lineId;

                WriteSnapshot(snapshot);
                WriteWorldline(line);
                WriteWorld(world);

                return new WorldlineLoadResult
                {
                    State = SnapshotSerializer.CloneState(state),
                    Snapshot = snapshot,
                    Worldline = line,
                    World = world
                };
            }
        }

        // ---------- 查询 ----------

        public WorldSnapshot LoadSnapshot(string snapshotId)
        {
            if (string.IsNullOrWhiteSpace(snapshotId))
                throw new ArgumentException("必须提供 SnapshotId", nameof(snapshotId));
            EnsureSafeId(snapshotId, "SnapshotId");
            string path = SnapshotPath(snapshotId);
            if (!File.Exists(path)) throw new FileNotFoundException("找不到快照: " + snapshotId, path);
            return SnapshotSerializer.DeserializeSnapshot(File.ReadAllText(path, new UTF8Encoding(false)));
        }

        public WorldSnapshot LoadSnapshotFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("必须提供快照文件路径", nameof(path));
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new FileNotFoundException("找不到快照文件", full);
            return SnapshotSerializer.DeserializeSnapshot(File.ReadAllText(full, new UTF8Encoding(false)));
        }

        public WorldRecord GetWorld(string worldId)
        {
            EnsureSafeId(worldId, "WorldId");
            return ReadWorld(worldId);
        }

        public WorldlineRecord GetWorldline(string worldlineId)
        {
            EnsureSafeId(worldlineId, "WorldlineId");
            return ReadWorldline(worldlineId);
        }

        public WorldlineRecord GetActiveWorldline(string worldId)
        {
            WorldRecord world = GetWorld(worldId);
            return GetWorldline(world.ActiveWorldlineId);
        }

        public IReadOnlyList<WorldlineRecord> ListWorldlines(string worldId = null)
        {
            lock (_gate)
            {
                if (!Directory.Exists(WorldlinesDirectory)) return new List<WorldlineRecord>();
                var result = new List<WorldlineRecord>();
                foreach (string file in Directory.GetFiles(WorldlinesDirectory, "*.json")
                    .OrderBy(f => f, StringComparer.Ordinal))
                {
                    var line = SnapshotSerializer.DeserializeDocument<WorldlineRecord>(
                        File.ReadAllText(file, new UTF8Encoding(false)));
                    if (worldId == null || string.Equals(line.WorldId, worldId, StringComparison.Ordinal))
                        result.Add(line);
                }
                return result;
            }
        }

        public IReadOnlyList<WorldSnapshot> ListSnapshots(string worldId = null)
        {
            lock (_gate)
            {
                if (!Directory.Exists(SnapshotsDirectory)) return new List<WorldSnapshot>();
                var result = new List<WorldSnapshot>();
                foreach (string file in Directory.GetFiles(SnapshotsDirectory, "*.json")
                    .OrderBy(f => f, StringComparer.Ordinal))
                {
                    var snapshot = SnapshotSerializer.DeserializeSnapshot(
                        File.ReadAllText(file, new UTF8Encoding(false)));
                    if (worldId == null || string.Equals(snapshot.WorldId, worldId, StringComparison.Ordinal))
                        result.Add(snapshot);
                }
                return result;
            }
        }

        public string GetSnapshotFile(string snapshotId)
        {
            EnsureSafeId(snapshotId, "SnapshotId");
            return SnapshotPath(snapshotId);
        }

        // ---------- 可复现重放辅助 ----------

        /// <summary>
        /// 从给定快照重放指定年数。调用方决定 seed 与起始快照，用于测试/开发宿主复核；
        /// 不创建世界线、不落盘。正式玩家读档不得走此入口。
        /// </summary>
        public WorldState Replay(SimulationEngine engine, WorldSnapshot start, string seed, int years,
            Language.LanguageModifiers modifiers = null)
        {
            if (engine == null) throw new ArgumentNullException(nameof(engine));
            if (start == null) throw new ArgumentNullException(nameof(start));
            if (years < 0) throw new ArgumentOutOfRangeException(nameof(years));
            if (string.IsNullOrWhiteSpace(seed)) throw new ArgumentException("必须提供重放 Seed", nameof(seed));
            WorldState state = SnapshotSerializer.CloneState(start.State);
            state.Seed = seed;
            engine.AdvanceYears(state, years, modifiers);
            return state;
        }

        // ---------- 文件与 ID ----------

        private void EnsureDirectories()
        {
            Directory.CreateDirectory(_root);
            Directory.CreateDirectory(SnapshotsDirectory);
            Directory.CreateDirectory(WorldlinesDirectory);
            Directory.CreateDirectory(WorldsDirectory);
        }

        private static void ValidateWorldMetadata(WorldState world)
        {
            if (string.IsNullOrWhiteSpace(world.WorldId))
                throw new InvalidOperationException("世界缺少 WorldId");
            if (string.IsNullOrWhiteSpace(world.Seed))
                throw new InvalidOperationException("世界缺少 Seed");
            EnsureSafeId(world.WorldId, "WorldId");
        }

        private static void EnsureSafeId(string id, string label)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 160)
                throw new ArgumentException(label + " 非法");
            if (id == "." || id == ".." || id.IndexOf("..", StringComparison.Ordinal) >= 0)
                throw new ArgumentException(label + " 非法");
            foreach (char c in id)
            {
                if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.'))
                    throw new ArgumentException(label + " 含非法字符");
            }
        }

        private string SnapshotPath(string snapshotId)
        {
            return Path.Combine(SnapshotsDirectory, snapshotId + ".json");
        }

        private string WorldlinePath(string worldlineId)
        {
            return Path.Combine(WorldlinesDirectory, worldlineId + ".json");
        }

        private string WorldPath(string worldId)
        {
            return Path.Combine(WorldsDirectory, worldId + ".json");
        }

        private WorldRecord ReadWorld(string worldId)
        {
            string path = WorldPath(worldId);
            if (!File.Exists(path)) throw new FileNotFoundException("找不到世界: " + worldId, path);
            return SnapshotSerializer.DeserializeDocument<WorldRecord>(
                File.ReadAllText(path, new UTF8Encoding(false)));
        }

        private WorldlineRecord ReadWorldline(string worldlineId)
        {
            string path = WorldlinePath(worldlineId);
            if (!File.Exists(path)) throw new FileNotFoundException("找不到世界线: " + worldlineId, path);
            return SnapshotSerializer.DeserializeDocument<WorldlineRecord>(
                File.ReadAllText(path, new UTF8Encoding(false)));
        }

        private void WriteSnapshot(WorldSnapshot snapshot)
        {
            ValidateSnapshotTarget(snapshot);
            WriteAtomic(SnapshotPath(snapshot.SnapshotId),
                SnapshotSerializer.SerializeSnapshot(snapshot, true));
        }

        private static void ValidateSnapshotTarget(WorldSnapshot snapshot)
        {
            if (string.IsNullOrWhiteSpace(snapshot.SnapshotId)) throw new InvalidOperationException("快照缺少 SnapshotId");
            EnsureSafeId(snapshot.SnapshotId, "SnapshotId");
            if (string.IsNullOrWhiteSpace(snapshot.WorldId)) throw new InvalidOperationException("快照缺少 WorldId");
            if (string.IsNullOrWhiteSpace(snapshot.WorldlineId)) throw new InvalidOperationException("快照缺少 WorldlineId");
        }

        private void WriteWorldline(WorldlineRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (string.IsNullOrWhiteSpace(record.WorldlineId)) throw new InvalidOperationException("世界线缺少 WorldlineId");
            EnsureSafeId(record.WorldlineId, "WorldlineId");
            WriteAtomic(WorldlinePath(record.WorldlineId),
                SnapshotSerializer.SerializeDocument(record, true));
        }

        private void WriteWorld(WorldRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (string.IsNullOrWhiteSpace(record.WorldId)) throw new InvalidOperationException("世界缺少 WorldId");
            EnsureSafeId(record.WorldId, "WorldId");
            WriteAtomic(WorldPath(record.WorldId),
                SnapshotSerializer.SerializeDocument(record, true));
        }

        private static void WriteAtomic(string path, string content)
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                File.Replace(temp, path, null);
            }
            else
            {
                File.Move(temp, path);
            }
        }

        private string NextSnapshotId()
        {
            int max = 0;
            if (Directory.Exists(SnapshotsDirectory))
            {
                foreach (string file in Directory.GetFiles(SnapshotsDirectory, "snap-*.json"))
                {
                    int value;
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (name.Length > 5
                        && int.TryParse(name.Substring(5), out value) && value > max)
                        max = value;
                }
            }
            return "snap-" + (max + 1).ToString("D6");
        }

        private string NextWorldlineId(string worldId, string seed)
        {
            string prefix = "wl-" + ShortSeed(seed) + "-";
            int index = 0;
            while (File.Exists(WorldlinePath(prefix + index)))
                index++;
            return prefix + index;
        }

        private string GenerateSeed()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            var builder = new StringBuilder("auto-");
            for (int i = 0; i < bytes.Length; i++)
                builder.Append(bytes[i].ToString("x2"));
            return builder.ToString();
        }

        private static string ShortSeed(string seed)
        {
            if (string.IsNullOrEmpty(seed)) return "seed";
            string cleaned = new string(seed.Where(char.IsLetterOrDigit).ToArray());
            if (cleaned.Length == 0)
            {
                using (var sha = SHA256.Create())
                {
                    byte[] bytes = sha.ComputeHash(new UTF8Encoding(false).GetBytes(seed));
                    cleaned = string.Concat(bytes.Take(8).Select(b => b.ToString("x2")));
                }
            }
            return cleaned.Length <= 8 ? cleaned : cleaned.Substring(0, 8);
        }

        private DateTime NowUtc()
        {
            DateTime value = _utcNow();
            return DateTime.SpecifyKind(value.ToUniversalTime(), DateTimeKind.Utc);
        }
    }
}
