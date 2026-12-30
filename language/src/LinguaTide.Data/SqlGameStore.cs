using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Persistence;

namespace LinguaTide.Data
{
    /// <summary>
    /// P8 SQL Server 仓储与快照边界。世界运行态以 Snapshots.SnapshotJson 为权威，
    /// Events/AIDecisionLogs 追加，核心投影表只供查询。
    /// </summary>
    public sealed class SqlGameStore
    {
        private readonly string _connectionString;

        public SqlGameStore(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentException("必须提供 SQL Server 连接串", nameof(connectionString));
            _connectionString = connectionString;
        }

        public string ConnectionString { get { return _connectionString; } }

        // ---------- 初始化 ----------

        public static void InitializeDatabase(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentException("必须提供 SQL Server 连接串", nameof(connectionString));
            var builder = new SqlConnectionStringBuilder(connectionString);
            if (string.IsNullOrWhiteSpace(builder.InitialCatalog))
                throw new InvalidOperationException("连接串必须指定数据库名 Initial Catalog");
            string database = builder.InitialCatalog;
            var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
            using (var connection = new SqlConnection(master.ConnectionString))
            {
                connection.Open();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"IF DB_ID(@name) IS NULL
                    BEGIN
                        DECLARE @sql NVARCHAR(MAX) = N'CREATE DATABASE ' + QUOTENAME(@name);
                        EXEC sp_executesql @sql;
                    END";
                    command.Parameters.AddWithValue("@name", database);
                    command.ExecuteNonQuery();
                }
            }
            using (var connection = new SqlConnection(connectionString))
            {
                connection.Open();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT OBJECT_ID('dbo.Worlds', 'U')";
                    if (command.ExecuteScalar() != null && command.ExecuteScalar() != DBNull.Value)
                    {
                        // v1.12：旧库已存在时不重建，但必须执行幂等的行省删除/列改名迁移，
                        // 否则写入 Polities.LastGovernanceReviewYear 等新列会报“列名无效”。
                        ExecuteEmbeddedScript(connection, "04_migrate_v112.sql");
                        return;
                    }
                }
                ExecuteEmbeddedScript(connection, "01_schema.sql");
                ExecuteEmbeddedScript(connection, "02_seed.sql");
                ExecuteEmbeddedScript(connection, "03_indexes.sql");
            }
        }

        private static void ExecuteEmbeddedScript(SqlConnection connection, string suffix)
        {
            string resource = typeof(SqlGameStore).Assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase));
            if (resource == null) throw new InvalidOperationException("缺少内嵌 SQL 脚本: " + suffix);
            string script;
            using (var stream = typeof(SqlGameStore).Assembly.GetManifestResourceStream(resource))
            using (var reader = new StreamReader(stream))
                script = reader.ReadToEnd();
            foreach (string batch in Regex.Split(script, @"^\s*GO\s*$",
                RegexOptions.Multiline | RegexOptions.IgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(batch)) continue;
                using (var command = connection.CreateCommand())
                {
                    command.CommandTimeout = 120;
                    command.CommandText = batch;
                    command.ExecuteNonQuery();
                }
            }
        }

        // ---------- 世界、快照与世界线 ----------

        public WorldRecord CreateWorld(WorldState world, string reason = "NEW_WORLD", string name = null)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            string snapshotId = NewId("snap");
            string worldlineId = string.IsNullOrWhiteSpace(world.WorldlineId)
                ? NewId("wl") : world.WorldlineId;
            string worldName = string.IsNullOrWhiteSpace(name) ? world.WorldId : name.Trim();
            // 世界 ID 必须在库内唯一（另存为/新开局可能复用同一 WorldState.WorldId）
            if (WorldExists(world.WorldId))
            {
                world.WorldId = NewId("world");
                if (string.IsNullOrWhiteSpace(world.WorldlineId) || WorldlineExists(worldlineId))
                    world.WorldlineId = NewId("wl");
                worldlineId = world.WorldlineId;
            }
            DateTime now = DateTime.UtcNow;
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction())
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.Worlds(WorldId,Name,ActiveWorldlineId,CurrentYear,Era,IsPaused,CreatedAt)
                        VALUES(@world,@name,@line,@year,@era,0,@now)";
                    command.Parameters.AddWithValue("@world", world.WorldId);
                    command.Parameters.AddWithValue("@name", (object)worldName ?? DBNull.Value);
                    command.Parameters.AddWithValue("@line", worldlineId);
                    command.Parameters.AddWithValue("@year", world.Year);
                    command.Parameters.AddWithValue("@era", world.Era.ToString());
                    command.Parameters.AddWithValue("@now", now);
                    command.ExecuteNonQuery();
                }
                InsertWorldline(connection, transaction, worldlineId, world.WorldId, null, null,
                    InsertLineSeed(world.WorldId, worldlineId, world.Seed), world.Year, now, reason, 0, snapshotId);
                WorldSnapshot snapshot = SnapshotSerializer.CreateSnapshot(world, snapshotId, reason,
                    null, null, now, worldlineId);
                InsertSnapshot(connection, transaction, snapshot, null, false);
                AppendHistory(connection, transaction, snapshot);
                WriteCoreProjections(connection, transaction, snapshot.State);
                transaction.Commit();
                return new WorldRecord
                {
                    WorldId = world.WorldId,
                    ActiveWorldlineId = worldlineId,
                    InitialWorldlineId = worldlineId,
                    CreatedAtUtc = now
                };
            }
        }

        /// <summary>返回开局菜单所需的存档摘要，按最近保存时间倒序。</summary>
        public IReadOnlyList<SavedWorldSummary> ListWorlds(int limit = 100)
        {
            if (limit <= 0) limit = 100;
            var result = new List<SavedWorldSummary>();
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"SELECT TOP (@limit) w.WorldId, w.Name, w.CurrentYear, w.Era, wl.Seed,
                        (SELECT COUNT(*) FROM dbo.Snapshots s WHERE s.WorldId = w.WorldId) AS SnapshotCount,
                        (SELECT MAX(s.CreatedAt) FROM dbo.Snapshots s WHERE s.WorldId = w.WorldId) AS LastSavedAt
                    FROM dbo.Worlds w
                    LEFT JOIN dbo.Worldlines wl ON wl.WorldlineId = w.ActiveWorldlineId
                    ORDER BY LastSavedAt DESC, w.CreatedAt DESC";
                command.Parameters.AddWithValue("@limit", limit);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string worldId = reader.GetString(0);
                        string name = reader.IsDBNull(1) ? null : reader.GetString(1);
                        result.Add(new SavedWorldSummary
                        {
                            WorldId = worldId,
                            Name = string.IsNullOrWhiteSpace(name) ? null : name,
                            Year = reader.GetInt32(2),
                            Era = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                            Seed = reader.IsDBNull(4) ? null : DecodeLineSeed(reader.GetString(4)),
                            SnapshotCount = reader.GetInt32(5),
                            LastSavedAtUtc = reader.IsDBNull(6)
                                ? (DateTime?)null
                                : DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc)
                        });
                    }
                }
            }
            return result;
        }

        public bool SaveNameExists(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM dbo.Worlds WHERE Name = @name";
                command.Parameters.AddWithValue("@name", name.Trim());
                return Convert.ToInt32(command.ExecuteScalar()) > 0;
            }
        }

        public string GetWorldName(string worldId)
        {
            if (string.IsNullOrWhiteSpace(worldId)) return null;
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT TOP 1 Name FROM dbo.Worlds WHERE WorldId = @world";
                command.Parameters.AddWithValue("@world", worldId);
                object value = command.ExecuteScalar();
                string name = value == null || value == DBNull.Value ? null : Convert.ToString(value);
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
        }

        public bool WorldExists(string worldId)
        {
            if (string.IsNullOrWhiteSpace(worldId)) return false;
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM dbo.Worlds WHERE WorldId = @world";
                command.Parameters.AddWithValue("@world", worldId);
                return Convert.ToInt32(command.ExecuteScalar()) > 0;
            }
        }

        public bool WorldlineExists(string worldlineId)
        {
            if (string.IsNullOrWhiteSpace(worldlineId)) return true;
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM dbo.Worldlines WHERE WorldlineId = @line";
                command.Parameters.AddWithValue("@line", worldlineId);
                return Convert.ToInt32(command.ExecuteScalar()) > 0;
            }
        }

        /// <summary>另存为：把世界复制成新的存档（新 WorldId，最近快照复制为起始快照），返回新 WorldId。</summary>
        public string CreateCopyOfWorld(string sourceWorldId, string newName)
        {
            if (string.IsNullOrWhiteSpace(sourceWorldId))
                throw new ArgumentException("必须提供世界 ID", nameof(sourceWorldId));
            if (string.IsNullOrWhiteSpace(newName))
                throw new ArgumentException("必须提供存档名称", nameof(newName));
            string trimmed = newName.Trim();
            if (trimmed.Length > 80)
                throw new InvalidOperationException("存档名称不能超过 80 个字符");
            if (SaveNameExists(trimmed))
                throw new InvalidOperationException("已有同名存档，请换一个存档名称");
            WorldSnapshot latest = LoadLatestSnapshot(sourceWorldId);
            string newWorldId = NewId("world");
            string newSnapshotId = NewId("snap");
            DateTime now = DateTime.UtcNow;
            string seed = null;
            string sourceLineId = null;
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"SELECT TOP 1 wl.Seed, wl.WorldlineId FROM dbo.Worldlines wl
                    JOIN dbo.Worlds w ON w.ActiveWorldlineId = wl.WorldlineId
                    WHERE w.WorldId = @world";
                command.Parameters.AddWithValue("@world", sourceWorldId);
                using (var reader = command.ExecuteReader())
                {
                    if (reader.Read())
                    {
                        seed = reader.IsDBNull(0) ? null : reader.GetString(0);
                        sourceLineId = reader.IsDBNull(1) ? null : reader.GetString(1);
                    }
                }
            }
            string newWorldlineId = NewId("wl");
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction())
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.Worlds(WorldId,Name,ActiveWorldlineId,CurrentYear,Era,IsPaused,CreatedAt)
                        VALUES(@world,@name,@line,@year,@era,0,@now)";
                    command.Parameters.AddWithValue("@world", newWorldId);
                    command.Parameters.AddWithValue("@name", trimmed);
                    command.Parameters.AddWithValue("@line", newWorldlineId);
                    command.Parameters.AddWithValue("@year", latest.Year);
                    command.Parameters.AddWithValue("@era", latest.State.Era.ToString());
                    command.Parameters.AddWithValue("@now", now);
                    command.ExecuteNonQuery();
                }
                // FM 式另存为：同一世界线、同一 Seed，只复制当前状态为独立世界
                string copySeed = seed ?? latest.State.Seed ?? newWorldId;
                latest.State.WorldId = newWorldId;
                latest.State.WorldlineId = newWorldlineId;
                latest.State.Seed = copySeed;
                WorldSnapshot copySnapshot = SnapshotSerializer.CreateSnapshot(latest.State, newSnapshotId,
                    "SAVE_AS", null, null, now, newWorldlineId);
                InsertWorldline(connection, transaction, newWorldlineId, newWorldId, null, null,
                    LineSeed(newWorldId, newWorldlineId, copySeed), latest.Year, now, "SAVE_AS", 0, newSnapshotId);
                InsertSnapshot(connection, transaction, copySnapshot, null, false);
                AppendHistory(connection, transaction, latest);
                WriteCoreProjections(connection, transaction, latest.State);
                transaction.Commit();
            }
            return newWorldId;
        }

        public string GetWorldIdByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT TOP 1 WorldId FROM dbo.Worlds WHERE Name = @name ORDER BY CreatedAt DESC";
                command.Parameters.AddWithValue("@name", name.Trim());
                object value = command.ExecuteScalar();
                return value == null || value == DBNull.Value ? null : Convert.ToString(value);
            }
        }

        public string GetActiveWorldlineId(string worldId)
        {
            if (string.IsNullOrWhiteSpace(worldId)) return null;
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT TOP 1 ActiveWorldlineId FROM dbo.Worlds WHERE WorldId = @world";
                command.Parameters.AddWithValue("@world", worldId);
                object value = command.ExecuteScalar();
                return value == null || value == DBNull.Value ? null : Convert.ToString(value);
            }
        }

        /// <summary>同名覆盖开局：在已有 Worldwide 下追加新世界线并以其状态作为该存档的新当前状态。</summary>
        public void CreateWorldlineFromState(WorldState state, string worldId, string newLineId, string saveName, string reason = "NEW_WORLD")
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (string.IsNullOrWhiteSpace(worldId)) throw new ArgumentException("必须提供世界 ID", nameof(worldId));
            string snapshotId = NewId("snap");
            DateTime now = DateTime.UtcNow;
            int loadOrdinal = 0;
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"SELECT ISNULL(MAX(LoadOrdinal),0) + 1 FROM dbo.Worldlines WHERE WorldId = @world";
                command.Parameters.AddWithValue("@world", worldId);
                object value = command.ExecuteScalar();
                if (value != null && value != DBNull.Value) loadOrdinal = Convert.ToInt32(value);
            }
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction())
            {
                InsertWorldline(connection, transaction, newLineId, worldId, null, null, LineSeed(worldId, newLineId, state.Seed),
                    state.Year, now, reason, loadOrdinal, snapshotId);
                WorldSnapshot snapshot = SnapshotSerializer.CreateSnapshot(state, snapshotId, reason,
                    null, null, now, newLineId);
                snapshot.State.WorldId = worldId;
                snapshot.State.WorldlineId = newLineId;
                InsertSnapshot(connection, transaction, snapshot, null, false);
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = "UPDATE dbo.Worlds SET ActiveWorldlineId=@line, Name=@name, CurrentYear=@year, Era=@era WHERE WorldId=@world;";
                    command.Parameters.AddWithValue("@line", newLineId);
                    command.Parameters.AddWithValue("@name", (object)(string.IsNullOrWhiteSpace(saveName) ? null : saveName.Trim()) ?? DBNull.Value);
                    command.Parameters.AddWithValue("@year", state.Year);
                    command.Parameters.AddWithValue("@era", state.Era.ToString());
                    command.Parameters.AddWithValue("@world", worldId);
                    command.ExecuteNonQuery();
                }
                AppendHistory(connection, transaction, snapshot);
                WriteCoreProjections(connection, transaction, snapshot.State);
                transaction.Commit();
            }
        }

        /// <summary>
        /// FM 式存档：覆盖写该世界“当前活动世界线”的 LatestSnapshotId 所指快照（原地更新，不新增世界线、不换 Seed）。
        /// 另存为 / 新开局仍走新增世界线；普通保存与退出只调用本方法。
        /// </summary>
        public WorldSnapshot SaveSession(string worldId, WorldState state, string reason = "EXIT_SAVE")
        {
            if (string.IsNullOrWhiteSpace(worldId) || !WorldExists(worldId))
                throw new InvalidOperationException("存档不存在: " + worldId);
            if (state == null) throw new ArgumentNullException(nameof(state));
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction())
            {
                string worldlineId;
                string latestSnapshotId;
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"SELECT w.ActiveWorldlineId, wl.LatestSnapshotId
                        FROM dbo.Worlds w JOIN dbo.Worldlines wl ON wl.WorldlineId = w.ActiveWorldlineId
                        WHERE w.WorldId = @world";
                    command.Parameters.AddWithValue("@world", worldId);
                    using (var reader = command.ExecuteReader())
                    {
                        if (!reader.Read())
                            throw new InvalidOperationException("世界不存在: " + worldId);
                        worldlineId = reader.GetString(0);
                        latestSnapshotId = reader.IsDBNull(1) ? null : reader.GetString(1);
                    }
                }
                DateTime now = DateTime.UtcNow;
                string snapshotId = latestSnapshotId ?? NewId("snap");
                state.WorldId = worldId;
                state.WorldlineId = worldlineId;
                // 覆盖写：保持快照 ID 不变，内容替换为最新状态
                WorldSnapshot snapshot = SnapshotSerializer.CreateSnapshot(state, snapshotId, reason,
                    null, null, now, worldlineId);
                if (latestSnapshotId == null)
                {
                    InsertSnapshot(connection, transaction, snapshot, null, false);
                }
                else
                {
                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = @"UPDATE dbo.Snapshots SET SnapshotJson=@json, SavedYear=@year,
                            IsAuto=@auto, CreatedAt=@now, Name=@name WHERE SnapshotId=@id";
                        command.Parameters.AddWithValue("@json", SnapshotSerializer.SerializeSnapshot(snapshot, true));
                        command.Parameters.AddWithValue("@year", state.Year);
                        command.Parameters.AddWithValue("@auto", reason == "EXIT_SAVE" || reason == "AUTO_SAVE");
                        command.Parameters.AddWithValue("@now", now);
                        command.Parameters.AddWithValue("@name", (object)null ?? DBNull.Value);
                        command.Parameters.AddWithValue("@id", snapshotId);
                        command.ExecuteNonQuery();
                    }
                }
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = "UPDATE dbo.Worldlines SET LatestSnapshotId=@snap WHERE WorldlineId=@line;"
                        + "UPDATE dbo.Worlds SET CurrentYear=@year, Era=@era WHERE WorldId=@world;";
                    command.Parameters.AddWithValue("@snap", snapshotId);
                    command.Parameters.AddWithValue("@line", worldlineId);
                    command.Parameters.AddWithValue("@year", state.Year);
                    command.Parameters.AddWithValue("@era", state.Era.ToString());
                    command.Parameters.AddWithValue("@world", worldId);
                    command.ExecuteNonQuery();
                }
                // 投影表按当前状态重建；Events/AIDecisionLogs 为追加日志，不在此重写
                WriteCoreProjections(connection, transaction, snapshot.State);
                transaction.Commit();
                return snapshot;
            }
        }


        // ---------- 读档 / 快照查询 ----------

        public WorldSnapshot LoadSnapshot(string snapshotId)
        {
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT SnapshotJson FROM dbo.Snapshots WHERE SnapshotId=@id";
                command.Parameters.AddWithValue("@id", snapshotId);
                object value = command.ExecuteScalar();
                if (value == null) throw new InvalidOperationException("读取快照失败: " + snapshotId);
                return SnapshotSerializer.DeserializeSnapshot((string)value);
            }
        }

        /// <summary>取该世界“当前活动世界线”的最新快照（FM 式：后续覆盖写都落在这一份上）。</summary>
        public WorldSnapshot LoadLatestSnapshot(string worldId)
        {
            using (var connection = Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"SELECT TOP 1 s.SnapshotJson FROM dbo.Snapshots s
                    JOIN dbo.Worlds w ON w.ActiveWorldlineId = s.WorldlineId AND w.WorldId = s.WorldId
                    JOIN dbo.Worldlines wl ON wl.WorldlineId = s.WorldlineId
                    WHERE w.WorldId=@world AND wl.LatestSnapshotId = s.SnapshotId
                    ORDER BY s.CreatedAt DESC";
                command.Parameters.AddWithValue("@world", worldId);
                object value = command.ExecuteScalar();
                if (value == null) throw new InvalidOperationException("世界没有快照: " + worldId);
                return SnapshotSerializer.DeserializeSnapshot((string)value);
            }
        }

        public WorldSnapshot SaveSnapshot(WorldState world, string reason = "MANUAL_SAVE", bool isAuto = false)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction())
            {
                string worldlineId;
                string parentSnapshotId;
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"SELECT w.ActiveWorldlineId, wl.LatestSnapshotId
                        FROM dbo.Worlds w JOIN dbo.Worldlines wl ON wl.WorldlineId = w.ActiveWorldlineId
                        WHERE w.WorldId = @world";
                    command.Parameters.AddWithValue("@world", world.WorldId);
                    using (var reader = command.ExecuteReader())
                    {
                        if (!reader.Read())
                            throw new InvalidOperationException("世界不存在: " + world.WorldId);
                        worldlineId = reader.GetString(0);
                        parentSnapshotId = reader.IsDBNull(1) ? null : reader.GetString(1);
                    }
                }
                string snapshotId = parentSnapshotId ?? NewId("snap");
                DateTime now = DateTime.UtcNow;
                WorldSnapshot snapshot = SnapshotSerializer.CreateSnapshot(world, snapshotId, reason,
                    null, null, now, worldlineId);
                if (parentSnapshotId == null)
                {
                    InsertSnapshot(connection, transaction, snapshot, null, isAuto);
                }
                else
                {
                    // FM 式覆盖写：原地更新该世界线最新快照，不保留历史批次
                    using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = @"UPDATE dbo.Snapshots SET SnapshotJson=@json, SavedYear=@year,
                            IsAuto=@auto, CreatedAt=@now WHERE SnapshotId=@id";
                        command.Parameters.AddWithValue("@json", SnapshotSerializer.SerializeSnapshot(snapshot, true));
                        command.Parameters.AddWithValue("@year", world.Year);
                        command.Parameters.AddWithValue("@auto", isAuto);
                        command.Parameters.AddWithValue("@now", now);
                        command.Parameters.AddWithValue("@id", snapshotId);
                        command.ExecuteNonQuery();
                    }
                }
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = "UPDATE dbo.Worldlines SET LatestSnapshotId=@snap WHERE WorldlineId=@line;"
                        + "UPDATE dbo.Worlds SET CurrentYear=@year, Era=@era WHERE WorldId=@world;";
                    command.Parameters.AddWithValue("@snap", snapshotId);
                    command.Parameters.AddWithValue("@line", worldlineId);
                    command.Parameters.AddWithValue("@year", world.Year);
                    command.Parameters.AddWithValue("@era", world.Era.ToString());
                    command.Parameters.AddWithValue("@world", world.WorldId);
                    command.ExecuteNonQuery();
                }
                WriteCoreProjections(connection, transaction, snapshot.State);
                transaction.Commit();
                return snapshot;
            }
        }

        /// <summary>
        /// FM 式读档：以最新快照为源，开一条新世界线并设为该世界活动世界线；
        /// 状态原样继承（Seed 不变，随机流连续），新世界线只是分支记录。
        /// </summary>
        public WorldlineLoadResult ContinueFromSnapshot(string snapshotId, string newSeed = null,
            string reason = "LOAD")
        {
            WorldSnapshot source = LoadSnapshot(snapshotId);
            string lineId = NewId("wl");
            DateTime now = DateTime.UtcNow;
            using (var connection = Open())
            using (var transaction = connection.BeginTransaction())
            {
                int loadOrdinal = 0;
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"SELECT ISNULL(LoadOrdinal,0) FROM dbo.Worldlines
                        WHERE WorldlineId=@line";
                    command.Parameters.AddWithValue("@line", source.WorldlineId);
                    object value = command.ExecuteScalar();
                    if (value != null && value != DBNull.Value) loadOrdinal = Convert.ToInt32(value) + 1;
                }
                WorldState state = SnapshotSerializer.CloneState(source.State);
                state.WorldlineId = lineId;
                // FM 式：默认不换 Seed（随机流连续）；调用方显式给出 newSeed 时才使用（用于测试/分支）
                if (!string.IsNullOrWhiteSpace(newSeed)) state.Seed = newSeed;
                string newSnapshotId = NewId("snap");
                WorldSnapshot child = SnapshotSerializer.CreateSnapshot(state, newSnapshotId, reason,
                    source.SnapshotId, source.WorldlineId, now, lineId);
                InsertWorldline(connection, transaction, lineId, source.WorldId,
                    source.SnapshotId, source.WorldlineId, LineSeed(source.WorldId, lineId, state.Seed), source.Year, now, reason, loadOrdinal,
                    newSnapshotId);
                InsertSnapshot(connection, transaction, child, null, false);
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"UPDATE dbo.Worlds SET ActiveWorldlineId=@line,
                        CurrentYear=@year, Era=@era WHERE WorldId=@world;";
                    command.Parameters.AddWithValue("@line", lineId);
                    command.Parameters.AddWithValue("@year", source.Year);
                    command.Parameters.AddWithValue("@era", state.Era.ToString());
                    command.Parameters.AddWithValue("@world", source.WorldId);
                    command.ExecuteNonQuery();
                }
                AppendHistory(connection, transaction, child);
                WriteCoreProjections(connection, transaction, child.State);
                transaction.Commit();
                return new WorldlineLoadResult
                {
                    State = state,
                    Snapshot = child,
                    Worldline = new WorldlineRecord
                    {
                        WorldlineId = lineId,
                        WorldId = source.WorldId,
                        Seed = state.Seed,
                        ParentSnapshotId = source.SnapshotId,
                        ParentWorldlineId = source.WorldlineId,
                        StartYear = source.Year,
                        Reason = reason,
                        LineageDepth = loadOrdinal,
                        InitialSnapshotId = newSnapshotId,
                        LatestSnapshotId = newSnapshotId,
                        CreatedAtUtc = now
                    },
                    World = new WorldRecord
                    {
                        WorldId = source.WorldId,
                        ActiveWorldlineId = lineId,
                        InitialWorldlineId = null,
                        CreatedAtUtc = now
                    }
                };
            }
        }

        // ---------- 持久化辅助 ----------

        private SqlConnection Open()
        {
            var connection = new SqlConnection(_connectionString);
            connection.Open();
            return connection;
        }

        /// <summary>世界线记录里的 Seed 只用于唯一约束（Worldlines.Seed 全库唯一）；状态内的 Seed 不变。
        /// 规则：优先使用原始 Seed；若已被其它世界线占用，则用 "worldId|worldlineId|seed"。</summary>
        private static string InsertLineSeed(string worldId, string worldlineId, string stateSeed)
        {
            if (string.IsNullOrWhiteSpace(stateSeed)) return worldlineId + "|" + worldId;
            return LineSeed(worldId, worldlineId, stateSeed);
        }

        private static string LineSeed(string worldId, string worldlineId, string stateSeed)
        {
            return worldlineId + "|" + worldId + "|" + (stateSeed ?? string.Empty);
        }

        private static string DecodeLineSeed(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return stored;
            // 形如 "<lineId>|<worldId>|<seed>"：取最后一个分隔段作为原始 Seed
            string[] parts = stored.Split('|');
            if (parts.Length >= 3 && (parts[0].StartsWith("wl", StringComparison.OrdinalIgnoreCase)
                || parts[0].StartsWith("wl-", StringComparison.OrdinalIgnoreCase)))
                return parts[parts.Length - 1];
            return stored;
        }

        private static void InsertWorldline(SqlConnection connection, SqlTransaction transaction,
            string lineId, string worldId, string parentSnapshot, string parentLine, string seed,
            int startYear, DateTime now, string reason, int loadOrdinal, string initialSnapshotId)
        {
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = @"INSERT INTO dbo.Worldlines
                    (WorldlineId,WorldId,ParentSnapshotId,ParentWorldlineId,Seed,StartYear,CreatedAt,Reason,
                     LoadOrdinal,InitialSnapshotId,LatestSnapshotId)
                    VALUES(@line,@world,@ps,@pl,@seed,@start,@now,@reason,@ordinal,@initial,@initial)";
                command.Parameters.AddWithValue("@line", lineId);
                command.Parameters.AddWithValue("@world", worldId);
                command.Parameters.AddWithValue("@ps", (object)parentSnapshot ?? DBNull.Value);
                command.Parameters.AddWithValue("@pl", (object)parentLine ?? DBNull.Value);
                command.Parameters.AddWithValue("@seed", seed);
                command.Parameters.AddWithValue("@start", startYear);
                command.Parameters.AddWithValue("@now", now);
                command.Parameters.AddWithValue("@reason", reason);
                command.Parameters.AddWithValue("@ordinal", loadOrdinal);
                command.Parameters.AddWithValue("@initial", initialSnapshotId);
                command.ExecuteNonQuery();
            }
        }

        private static void InsertSnapshot(SqlConnection connection, SqlTransaction transaction,
            WorldSnapshot snapshot, string name, bool isAuto)
        {
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = @"INSERT INTO dbo.Snapshots
                    (SnapshotId,WorldId,WorldlineId,Name,SavedYear,SnapshotJson,IsAuto,CreatedAt)
                    VALUES(@id,@world,@line,@name,@year,@json,@auto,@now)";
                command.Parameters.AddWithValue("@id", snapshot.SnapshotId);
                command.Parameters.AddWithValue("@world", snapshot.WorldId);
                command.Parameters.AddWithValue("@line", snapshot.WorldlineId);
                command.Parameters.AddWithValue("@name", (object)name ?? DBNull.Value);
                command.Parameters.AddWithValue("@year", snapshot.Year);
                command.Parameters.AddWithValue("@json", SnapshotSerializer.SerializeSnapshot(snapshot, true));
                command.Parameters.AddWithValue("@auto", isAuto);
                command.Parameters.AddWithValue("@now", snapshot.CreatedAtUtc ?? DateTime.UtcNow);
                command.ExecuteNonQuery();
            }
        }

        private static void AppendHistory(SqlConnection connection, SqlTransaction transaction,
            WorldSnapshot snapshot)
        {
            foreach (var item in snapshot.State.Events.OrderBy(e => e.Id))
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.Events
                        (WorldId,WorldlineId,EventId,Year,EventType,PolityId,SettlementId,SchoolId,Title,Description,PayloadJson)
                        SELECT @world,@line,@id,@year,@type,@polity,@settlement,NULL,@title,@desc,@payload
                        WHERE NOT EXISTS (SELECT 1 FROM dbo.Events WHERE WorldId=@world AND WorldlineId=@line AND EventId=@id)";
                    Add(command, "@world", snapshot.WorldId);
                    Add(command, "@line", snapshot.WorldlineId);
                    Add(command, "@id", item.Id);
                    Add(command, "@year", item.Year);
                    Add(command, "@type", item.EventType);
                    Add(command, "@polity", item.PolityId.HasValue ? (object)item.PolityId.Value : DBNull.Value);
                    Add(command, "@settlement", item.SettlementId.HasValue ? (object)item.SettlementId.Value : DBNull.Value);
                    Add(command, "@title", item.Title ?? string.Empty);
                    Add(command, "@desc", item.Description ?? string.Empty);
                    Add(command, "@payload", item.PayloadJson ?? (object)DBNull.Value);
                    command.ExecuteNonQuery();
                }
            }
            foreach (var log in snapshot.State.AIDecisionLogs.OrderBy(l => l.Id))
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.AIDecisionLogs
                        (WorldId,WorldlineId,LogId,Year,StageCode,DecisionCode,ActorType,ActorId,DecisionClass,
                         PolicyMode,Threshold,CandidatesJson,PoolJson,BestScore,ChosenKey,ChosenScore,
                         NearOptimalRatio,RandKey,RandValue,ConflictVoided,Reason)
                        SELECT @world,@line,@id,@year,@stage,@dec,@actorType,@actor,@class,@mode,@threshold,
                               @candidates,@pool,@best,@chosen,@chosenScore,@near,@randKey,@randValue,@conflict,@reason
                        WHERE NOT EXISTS (SELECT 1 FROM dbo.AIDecisionLogs
                            WHERE WorldId=@world AND WorldlineId=@line AND LogId=@id)";
                    Add(command, "@world", snapshot.WorldId);
                    Add(command, "@line", snapshot.WorldlineId);
                    Add(command, "@id", log.Id);
                    Add(command, "@year", log.Year);
                    Add(command, "@stage", log.StageCode ?? string.Empty);
                    Add(command, "@dec", log.DecisionCode ?? string.Empty);
                    Add(command, "@actorType", log.StageCode != null && log.StageCode.StartsWith("SCHOOL") ? "SCHOOL" : "POLITY");
                    Add(command, "@actor", log.ActorId);
                    Add(command, "@class", (object)log.Class ?? DBNull.Value);
                    Add(command, "@mode", log.PolicyMode ?? "SAMPLED");
                    Add(command, "@threshold", log.Threshold);
                    Add(command, "@candidates", log.CandidatesJson ?? "[]");
                    Add(command, "@pool", log.PoolJson ?? "[]");
                    Add(command, "@best", log.BestScore.HasValue ? (object)log.BestScore.Value : DBNull.Value);
                    Add(command, "@chosen", (object)log.ChosenKey ?? DBNull.Value);
                    Add(command, "@chosenScore", log.ChosenScore.HasValue ? (object)log.ChosenScore.Value : DBNull.Value);
                    Add(command, "@near", log.NearOptimalRatio.HasValue ? (object)log.NearOptimalRatio.Value : DBNull.Value);
                    Add(command, "@randKey", (object)log.RandKey ?? DBNull.Value);
                    Add(command, "@randValue", log.RandValue.HasValue ? (object)log.RandValue.Value : DBNull.Value);
                    Add(command, "@conflict", log.ConflictVoided);
                    Add(command, "@reason", (object)log.Reason ?? DBNull.Value);
                    command.ExecuteNonQuery();
                }
            }
        }

        private static void WriteCoreProjections(SqlConnection connection, SqlTransaction transaction,
            WorldState state)
        {
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM dbo.Wars WHERE WorldId=@world; DELETE FROM dbo.Houses WHERE WorldId=@world;" +
                    "DELETE FROM dbo.PolityRelations WHERE WorldId=@world; DELETE FROM dbo.PolityIntel WHERE WorldId=@world;" +
                    "DELETE FROM dbo.Schools WHERE WorldId=@world;" +
                    "DELETE FROM dbo.Settlements WHERE WorldId=@world;" +
                    "DELETE FROM dbo.Polities WHERE WorldId=@world; DELETE FROM dbo.Civilizations WHERE WorldId=@world;";
                command.Parameters.AddWithValue("@world", state.WorldId);
                command.ExecuteNonQuery();
            }
            foreach (var culture in state.Cultures)
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.Civilizations(WorldId,CivId,Name,CoreTradition,TraitCode1,TraitCode2,Status)
                        VALUES(@world,@id,@name,NULL,@t1,@t2,@status)";
                    Add(command, "@world", state.WorldId);
                    Add(command, "@id", culture.Id);
                    Add(command, "@name", culture.Name);
                    Add(command, "@t1", culture.Trait1.ToString());
                    Add(command, "@t2", culture.Trait2.ToString());
                    Add(command, "@status", culture.Status.ToString());
                    command.ExecuteNonQuery();
                }
            }
            foreach (var polity in state.Polities)
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.Polities(WorldId,PolityId,Name,StateCultureId,CulturalPolicy,
                        CapitalSettlementId,OfficialStandardSettlementId,AdoptedCanonId,AdoptedCanonSchoolId,Legitimacy,
                        WarExhaustion,IsActive,LastDiplomacyYear,LastGovernanceReviewYear,LastCoupYear,LowLegitimacyYears,
                        LastWarEndYear,CapitalLostYears,ZeroLegitimacyYears,LastDefeatYear,OverlordPolityId,
                        ProtectionBroken,SameCultureYears)
                        VALUES(@world,@id,@name,@culture,@policy,@capital,@standard,@canon,@school,@legit,@exhaustion,@active,
                        @dip,@review,@coup,@low,@warEnd,@capitalLost,@zeroLegit,@defeat,@overlord,@protection,@sameCulture)";
                    Add(command, "@world", state.WorldId);
                    Add(command, "@id", polity.Id);
                    Add(command, "@name", polity.Name);
                    Add(command, "@culture", polity.StateCultureId);
                    Add(command, "@policy", polity.CulturalPolicy.ToString());
                    Add(command, "@capital", polity.CapitalSettlementId);
                    Add(command, "@standard", polity.OfficialStandardSettlementId);
                    Add(command, "@canon", polity.AdoptedCanonVersion.HasValue ? (object)polity.AdoptedCanonVersion.Value : DBNull.Value);
                    Add(command, "@school", polity.AdoptedSchoolId.HasValue ? (object)polity.AdoptedSchoolId.Value : DBNull.Value);
                    Add(command, "@legit", polity.Legitimacy);
                    Add(command, "@exhaustion", polity.WarExhaustion);
                    Add(command, "@active", polity.Status == PolityStatus.Active);
                    Add(command, "@dip", polity.LastDiplomacyYear);
                    Add(command, "@review", polity.LastGovernanceReviewYear);
                    Add(command, "@coup", polity.LastCoupYear.HasValue ? (object)polity.LastCoupYear.Value : DBNull.Value);
                    Add(command, "@low", polity.LowLegitimacyYears);
                    Add(command, "@warEnd", polity.LastWarEndYear.HasValue ? (object)polity.LastWarEndYear.Value : DBNull.Value);
                    Add(command, "@capitalLost", polity.CapitalLostYears);
                    Add(command, "@zeroLegit", polity.ZeroLegitimacyYears);
                    Add(command, "@defeat", polity.LastDefeatYear.HasValue ? (object)polity.LastDefeatYear.Value : DBNull.Value);
                    Add(command, "@overlord", polity.OverlordPolityId.HasValue ? (object)polity.OverlordPolityId.Value : DBNull.Value);
                    Add(command, "@protection", polity.ProtectionBroken);
                    Add(command, "@sameCulture", polity.SameCultureYears);
                    command.ExecuteNonQuery();
                }
            }
            foreach (var settlement in state.Settlements)
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.Settlements(WorldId,SettlementId,PrimaryCultureId,PolityId,
                        AutonomyLevel,AutonomyBufferUntilYear,OccupiedByPolityId,OccupiedSinceYear,LinguisticIntegration,
                        Tension,LowLinguisticYears,HighLoyaltyYears,IndependenceYears,
                        TerrainCode,Name,Population,LanguageIdentity,Prestige,PoliticalLoyalty,MixedCulture,X,Y,FoundedYear,
                        ParentSettlementId,Status,LastRevivalYear,PopRemainderPermille,CultureLeadYears,CultureShiftYears,
                        LanguageCasusYears,LowPopYears,LastPlagueYear,LastFamineYear,LastFloodYear)
                        VALUES(@world,@id,@culture,@polity,@autonomy,@buffer,@occupier,@occupiedSince,@linguistic,
                        @tension,@lowLinguistic,@highLoyalty,@independence,
                        @terrain,@name,@pop,@identity,@prestige,@loyalty,@mixed,
                        @x,@y,0,NULL,@status,@revival,@remainder,@lead,@shift,@casus,@lowPop,@plague,@famine,@flood)";
                    Add(command, "@world", state.WorldId);
                    Add(command, "@id", settlement.Id);
                    Add(command, "@culture", settlement.CultureId);
                    Add(command, "@polity", settlement.PolityId);
                    Add(command, "@autonomy", settlement.AutonomyLevel);
                    Add(command, "@buffer", settlement.AutonomyBufferUntilYear);
                    Add(command, "@occupier", settlement.OccupiedByPolityId.HasValue ? (object)settlement.OccupiedByPolityId.Value : DBNull.Value);
                    Add(command, "@occupiedSince", settlement.OccupiedSinceYear.HasValue ? (object)settlement.OccupiedSinceYear.Value : DBNull.Value);
                    Add(command, "@linguistic", settlement.LinguisticIntegration);
                    Add(command, "@tension", settlement.Tension);
                    Add(command, "@lowLinguistic", settlement.LowLinguisticYears);
                    Add(command, "@highLoyalty", settlement.HighLoyaltyYears);
                    Add(command, "@independence", settlement.IndependenceYears);
                    Add(command, "@terrain", settlement.Terrain.ToString());
                    Add(command, "@name", settlement.Name);
                    Add(command, "@pop", settlement.Population);
                    Add(command, "@identity", settlement.LanguageIdentity);
                    Add(command, "@prestige", settlement.Prestige);
                    Add(command, "@loyalty", settlement.PoliticalLoyalty);
                    Add(command, "@mixed", settlement.MixedCulture);
                    Add(command, "@x", settlement.X);
                    Add(command, "@y", settlement.Y);
                    Add(command, "@status", settlement.Status.ToString());
                    Add(command, "@revival", settlement.LastRevivalYear.HasValue ? (object)settlement.LastRevivalYear.Value : DBNull.Value);
                    Add(command, "@remainder", settlement.PopRemainderPermille);
                    Add(command, "@lead", settlement.CultureLeadYears);
                    Add(command, "@shift", settlement.CultureShiftYears);
                    Add(command, "@casus", settlement.LanguageCasusYears);
                    Add(command, "@lowPop", settlement.LowPopYears);
                    Add(command, "@plague", settlement.LastPlagueYear.HasValue ? (object)settlement.LastPlagueYear.Value : DBNull.Value);
                    Add(command, "@famine", settlement.LastFamineYear.HasValue ? (object)settlement.LastFamineYear.Value : DBNull.Value);
                    Add(command, "@flood", settlement.LastFloodYear.HasValue ? (object)settlement.LastFloodYear.Value : DBNull.Value);
                    command.ExecuteNonQuery();
                }
            }
            foreach (var intel in state.PolityIntel)
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.PolityIntel(WorldId,PolityId,TargetPolityId,ObservedYear,
                        ObservedStrength) VALUES(@world,@polity,@target,@year,@strength)";
                    Add(command, "@world", state.WorldId);
                    Add(command, "@polity", intel.PolityId);
                    Add(command, "@target", intel.TargetPolityId);
                    Add(command, "@year", intel.ObservedYear);
                    Add(command, "@strength", intel.ObservedStrength);
                    command.ExecuteNonQuery();
                }
            }
            foreach (var school in state.Schools)
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.Schools(WorldId,SchoolId,DoctrineCode,Name,StartSettlementId,Standing,
                        IsPlayer,Origin,Status,NoHouseYears,LastDoctrineChangeYear,FoundedYear)
                        VALUES(@world,@id,@doctrine,@name,@start,@standing,@player,'PLAYER_OR_AI',@status,@noHouse,@lastChange,0)";
                    Add(command, "@world", state.WorldId);
                    Add(command, "@id", school.Id);
                    Add(command, "@doctrine", school.Doctrine.ToString());
                    Add(command, "@name", school.Name);
                    Add(command, "@start", school.StartSettlementId);
                    Add(command, "@standing", school.Standing);
                    Add(command, "@player", school.IsPlayer);
                    Add(command, "@status", school.Status.ToString());
                    Add(command, "@noHouse", school.NoHouseYears);
                    // 学派改宗在 v1.13 已去除；LastDoctrineChangeYear 列保留（兼容旧库），一律写入 NULL。
                    Add(command, "@lastChange", DBNull.Value);
                    command.ExecuteNonQuery();
                }
            }
            foreach (var house in state.Houses)
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.Houses(WorldId,HouseId,SettlementId,SchoolId,HouseType,State,BuiltYear,
                        CompletedYear,PendingSeizureYear,WarningYear)
                        VALUES(@world,@id,@settlement,@school,@type,@state,0,0,@pending,@warning)";
                    Add(command, "@world", state.WorldId);
                    Add(command, "@id", house.Id);
                    Add(command, "@settlement", house.SettlementId);
                    Add(command, "@school", house.SchoolId);
                    Add(command, "@type", house.Type.ToString());
                    Add(command, "@state", house.State.ToString());
                    Add(command, "@pending", house.PendingSeizureYear.HasValue ? (object)house.PendingSeizureYear.Value : DBNull.Value);
                    Add(command, "@warning", house.WarningYear.HasValue ? (object)house.WarningYear.Value : DBNull.Value);
                    command.ExecuteNonQuery();
                }
            }
            foreach (var relation in state.PolityRelations)
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.PolityRelations(WorldId,PolityAId,PolityBId,Value,TradeAgreement,
                        CultureAgreement,Alliance,UpdatedYear) VALUES(@world,@a,@b,@value,@trade,@culture,@alliance,@year)";
                    Add(command, "@world", state.WorldId);
                    Add(command, "@a", relation.PolityAId);
                    Add(command, "@b", relation.PolityBId);
                    Add(command, "@value", relation.Value);
                    Add(command, "@trade", relation.TradeAgreement);
                    Add(command, "@culture", relation.CultureAgreement);
                    Add(command, "@alliance", relation.Alliance);
                    Add(command, "@year", relation.LastUpdatedYear.HasValue ? (object)relation.LastUpdatedYear.Value : DBNull.Value);
                    command.ExecuteNonQuery();
                }
            }
            foreach (var war in state.Wars)
            {
                using (var command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"INSERT INTO dbo.Wars(WorldId,WarId,AttackerLeaderId,DefenderLeaderId,StartYear,EndYear,
                        State,WarScore,InitiativeSide,LastBattleYear,CasusBelli)
                        VALUES(@world,@id,@a,@d,@start,@end,@state,@score,@initiative,@last,@casus)";
                    Add(command, "@world", state.WorldId);
                    Add(command, "@id", war.Id);
                    Add(command, "@a", war.AttackerLeaderId);
                    Add(command, "@d", war.DefenderLeaderId);
                    Add(command, "@start", war.StartYear);
                    Add(command, "@end", war.EndYear.HasValue ? (object)war.EndYear.Value : DBNull.Value);
                    Add(command, "@state", war.State.ToString());
                    Add(command, "@score", war.WarScore);
                    Add(command, "@initiative", war.InitiativeSide ?? "Attacker");
                    Add(command, "@last", war.LastBattleYear.HasValue ? (object)war.LastBattleYear.Value : DBNull.Value);
                    Add(command, "@casus", (object)war.CasusBelli ?? DBNull.Value);
                    command.ExecuteNonQuery();
                }
            }
        }

        private static void Add(SqlCommand command, string name, object value)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        private static string NewId(string prefix)
        {
            return prefix + "-" + Guid.NewGuid().ToString("N");
        }
    }
}
