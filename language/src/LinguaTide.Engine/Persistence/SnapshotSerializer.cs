using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LinguaTide.Engine.Model;
using Newtonsoft.Json;

namespace LinguaTide.Engine.Persistence
{
    /// <summary>
    /// 快照 JSON 的唯一序列化入口。快照与快照之间、以及读档前后都不共享对象引用。
    /// StateHash 只覆盖 WorldState 的规范化 JSON，不包含快照 ID、父节点与时间等元数据。
    /// </summary>
    public static class SnapshotSerializer
    {
        public const string CurrentSchemaVersion = "1.5";

        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            TypeNameHandling = TypeNameHandling.None,
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            NullValueHandling = NullValueHandling.Include,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            DateFormatHandling = DateFormatHandling.IsoDateFormat,
            DateTimeZoneHandling = DateTimeZoneHandling.Utc,
            FloatParseHandling = FloatParseHandling.Double,
            Culture = CultureInfo.InvariantCulture
        };

        /// <summary>用于 Worldline/World 等小型持久化元数据，与快照共用同一套 JSON 设置。</summary>
        public static string SerializeDocument<T>(T value, bool indented = true)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            return JsonConvert.SerializeObject(value,
                indented ? Formatting.Indented : Formatting.None, Settings);
        }

        public static T DeserializeDocument<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidDataException("JSON 文档为空");
            try
            {
                return JsonConvert.DeserializeObject<T>(json, Settings);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("JSON 文档无法解析: " + ex.Message, ex);
            }
        }

        public static string SerializeSnapshot(WorldSnapshot snapshot, bool indented = true)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (snapshot.State == null) throw new InvalidOperationException("快照缺少 WorldState");
            return JsonConvert.SerializeObject(snapshot,
                indented ? Formatting.Indented : Formatting.None, Settings);
        }

        public static WorldSnapshot DeserializeSnapshot(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidDataException("快照 JSON 为空");
            WorldSnapshot snapshot;
            try
            {
                snapshot = JsonConvert.DeserializeObject<WorldSnapshot>(json, Settings);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("快照 JSON 无法解析: " + ex.Message, ex);
            }
            ValidateSnapshot(snapshot);
            return snapshot;
        }

        public static void ValidateSnapshot(WorldSnapshot snapshot)
        {
            if (snapshot == null) throw new InvalidDataException("快照为空");
            if (snapshot.State == null) throw new InvalidDataException("快照缺少 WorldState");
            // v1.12(FM 存档改造)：接受 1.5 / 1.6（旧库既有快照），新写快照统一 1.5
            bool okVersion = string.Equals(snapshot.SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal)
                || string.Equals(snapshot.SchemaVersion, "1.6", StringComparison.Ordinal)
                || string.Equals(snapshot.SchemaVersion, "1.5", StringComparison.Ordinal);
            if (!okVersion)
                throw new InvalidDataException("不支持的快照版本: " + snapshot.SchemaVersion);
            bool okStateVersion = string.Equals(snapshot.State.SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal)
                || string.Equals(snapshot.State.SchemaVersion, "1.6", StringComparison.Ordinal)
                || string.Equals(snapshot.State.SchemaVersion, "1.5", StringComparison.Ordinal);
            if (!okStateVersion)
                throw new InvalidDataException("不支持的 WorldState 版本: " + snapshot.State.SchemaVersion);
            if (snapshot.Year != snapshot.State.Year)
                throw new InvalidDataException("快照年份与 WorldState.Year 不一致");
            if (!string.IsNullOrEmpty(snapshot.WorldId)
                && !string.IsNullOrEmpty(snapshot.State.WorldId)
                && !string.Equals(snapshot.WorldId, snapshot.State.WorldId, StringComparison.Ordinal))
                throw new InvalidDataException("快照 WorldId 与 WorldState.WorldId 不一致");
            if (!string.IsNullOrEmpty(snapshot.WorldlineId)
                && !string.IsNullOrEmpty(snapshot.State.WorldlineId)
                && !string.Equals(snapshot.WorldlineId, snapshot.State.WorldlineId, StringComparison.Ordinal))
                throw new InvalidDataException("快照世界线与 WorldState.WorldlineId 不一致");
            if (!string.IsNullOrEmpty(snapshot.StateHash))
            {
                string actual = ComputeStateHash(snapshot.State);
                if (!string.Equals(snapshot.StateHash, actual, StringComparison.Ordinal))
                    throw new InvalidDataException("快照 StateHash 校验失败（内容可能被修改或损坏）");
            }
        }

        public static WorldSnapshot CreateSnapshot(WorldState world, string snapshotId, string reason,
            string parentSnapshotId, string parentWorldlineId, DateTime? createdAtUtc,
            string worldlineId = null)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            WorldState state = CloneState(world);
            if (!string.IsNullOrEmpty(worldlineId)) state.WorldlineId = worldlineId;

            return new WorldSnapshot
            {
                SchemaVersion = state.SchemaVersion ?? CurrentSchemaVersion,
                SnapshotId = snapshotId,
                WorldId = state.WorldId,
                WorldlineId = state.WorldlineId,
                ParentSnapshotId = parentSnapshotId,
                ParentWorldlineId = parentWorldlineId,
                Year = state.Year,
                Reason = reason,
                CreatedAtUtc = createdAtUtc.HasValue
                    ? (DateTime?)DateTime.SpecifyKind(createdAtUtc.Value.ToUniversalTime(), DateTimeKind.Utc)
                    : null,
                StateHash = ComputeStateHash(state),
                State = state
            };
        }

        public static WorldState CloneState(WorldState world)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            return JsonConvert.DeserializeObject<WorldState>(
                SerializeState(world, false), Settings);
        }

        public static string SerializeState(WorldState world, bool indented = false)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            return JsonConvert.SerializeObject(world,
                indented ? Formatting.Indented : Formatting.None, Settings);
        }

        public static string ComputeStateHash(WorldState world)
        {
            string json = SerializeState(world, false);
            using (var sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(new UTF8Encoding(false).GetBytes(json));
                var builder = new StringBuilder(bytes.Length * 2);
                for (int i = 0; i < bytes.Length; i++)
                    builder.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                return builder.ToString();
            }
        }
    }
}
