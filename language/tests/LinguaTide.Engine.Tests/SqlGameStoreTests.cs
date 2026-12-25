using System;
using System.Data.SqlClient;
using System.Linq;
using LinguaTide.Data;
using LinguaTide.Engine.Persistence;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class SqlGameStoreTests
    {
        private sealed class TempDatabase : IDisposable
        {
            public TempDatabase()
            {
                Database = "LinguaTide_Test_" + Guid.NewGuid().ToString("N").Substring(0, 12);
                ConnectionString = "Data Source=.;Initial Catalog=" + Database +
                    ";Integrated Security=True;TrustServerCertificate=True;Connect Timeout=10";
                SqlGameStore.InitializeDatabase(ConnectionString);
            }

            public string Database { get; private set; }
            public string ConnectionString { get; private set; }
            public SqlGameStore Store { get { return new SqlGameStore(ConnectionString); } }

            public void Dispose()
            {
                SqlConnection.ClearAllPools();
                using (var connection = new SqlConnection(
                    "Data Source=.;Initial Catalog=master;Integrated Security=True;TrustServerCertificate=True;"))
                {
                    connection.Open();
                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = "IF DB_ID(@db) IS NOT NULL BEGIN " +
                            "ALTER DATABASE [" + Database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; " +
                            "DROP DATABASE [" + Database + "]; END";
                        command.Parameters.AddWithValue("@db", Database);
                        command.ExecuteNonQuery();
                    }
                }
            }
        }

        [Fact]
        public void TwentyLoads_CreateDistinctWorldlines_AndKeepParentSnapshotImmutable()
        {
            using (var temp = new TempDatabase())
            {
                var engine = new SimulationEngine();
                var world = engine.NewWorld(new LinguaTide.Engine.Model.NewWorldOptions
                {
                    Seed = "sql-load-20",
                    PlayerDoctrine = LinguaTide.Engine.Model.DoctrineCode.TongWen,
                    EnablePolitics = true
                });
                SqlGameStore store = temp.Store;
                store.CreateWorld(world);
                engine.AdvanceYears(world, 100);
                WorldSnapshot parent = store.SaveSnapshot(world);
                string parentJson = SnapshotSerializer.SerializeSnapshot(parent, true);
                var lines = new System.Collections.Generic.HashSet<string>();
                for (int i = 0; i < 20; i++)
                {
                    // FM 式读档：不换 Seed，状态连续；每次读档只是一条新世界线分支记录
                    var branch = store.ContinueFromSnapshot(parent.SnapshotId);
                    Assert.Equal(parent.State.Seed, branch.State.Seed);
                    Assert.True(lines.Add(branch.Worldline.WorldlineId));
                    Assert.Equal(parent.SnapshotId, branch.Snapshot.ParentSnapshotId);
                    Assert.Equal(parent.WorldlineId, branch.Snapshot.ParentWorldlineId);
                }
                Assert.Equal(20, lines.Count);
                Assert.Equal(parentJson, SnapshotSerializer.SerializeSnapshot(
                    store.LoadSnapshot(parent.SnapshotId), true));
            }
        }

        [Fact]
        public void SaveAsAndExit_CreateIndependentWorldAndPersistSession()
        {
            using (var temp = new TempDatabase())
            {
                var engine = new SimulationEngine();
                var world = engine.NewWorld(new LinguaTide.Engine.Model.NewWorldOptions
                {
                    Seed = "sql-save-as",
                    PlayerDoctrine = LinguaTide.Engine.Model.DoctrineCode.TongWen,
                    EnablePolitics = true
                });
                SqlGameStore store = temp.Store;
                store.CreateWorld(world, "NEW_WORLD", "原存档");
                engine.AdvanceYears(world, 10);
                store.SaveSnapshot(world);
                int snapshotsBefore = store.ListWorlds().First(x => x.WorldId == world.WorldId).SnapshotCount;

                // 另存为：同一世界线同一 Seed，独立世界；不追加新世界线/快照
                string copyId = store.CreateCopyOfWorld(world.WorldId, "副本存档");
                Assert.NotEqual(world.WorldId, copyId);
                Assert.True(store.WorldExists(copyId));
                Assert.Equal("副本存档", store.GetWorldName(copyId));
                Assert.Equal("原存档", store.GetWorldName(world.WorldId));
                var saved = store.LoadLatestSnapshot(copyId);
                Assert.Equal(10, saved.Year);
                // FM 式另存为：复制当前状态，独立世界（Seed 沿用源世界，世界线独立）
                Assert.Equal(10, saved.State.Year);
                var copyList = store.ListWorlds();
                Assert.Equal(2, copyList.Count);
                Assert.Contains(copyList, x => x.WorldId == copyId && x.Name == "副本存档");

                // 存盘覆盖写同一快照：快照数不增长，年份推进
                engine.AdvanceYears(world, 5);
                store.SaveSession(world.WorldId, world, "EXIT_SAVE");
                var latest = store.LoadLatestSnapshot(world.WorldId);
                Assert.Equal(15, latest.Year);
                int snapshotsAfter = store.ListWorlds().First(x => x.WorldId == world.WorldId).SnapshotCount;
                Assert.Equal(snapshotsBefore, snapshotsAfter);
            }
        }

        [Fact]
        public void LoadLatest_ReturnsIdenticalStateAndKeepsSeed()
        {
            using (var temp = new TempDatabase())
            {
                var engine = new SimulationEngine();
                var world = engine.NewWorld(new LinguaTide.Engine.Model.NewWorldOptions
                {
                    Seed = "sql-roundtrip",
                    PlayerDoctrine = LinguaTide.Engine.Model.DoctrineCode.TongWen,
                    EnablePolitics = true,
                    EnableAiSchools = true
                });
                SqlGameStore store = temp.Store;
                store.CreateWorld(world, "NEW_WORLD", "往返测试");
                engine.AdvanceYears(world, 12);
                world.Polities.First().Legitimacy = 42.5;
                world.Settlements.First().PoliticalLoyalty = 37.25;
                world.Settlements.First().LinguisticIntegration = 0.4321;
                world.Polities.Last().ActivePolicy = "RITUAL";
                world.Polities.Last().PolicyEndYear = world.Year + 5;
                store.SaveSession(world.WorldId, world, "MANUAL_SAVE");
                string before = SnapshotSerializer.SerializeState(world, true);

                var snap = store.LoadLatestSnapshot(world.WorldId);
                string after = SnapshotSerializer.SerializeState(snap.State, true);
                Assert.Equal(before, after);
                // 读档（Continue）后仅 WorldlineId 变化：剔除该字段后逐字节一致
                Assert.Equal(StripWorldlineIdLine(before),
                    StripWorldlineIdLine(SnapshotSerializer.SerializeState(
                        store.ContinueFromSnapshot(snap.SnapshotId, null, "LOAD").State, true)));

                // FM 式读档：状态与 Seed 原样继承，仅新增一条世界线记录
                var loaded = store.ContinueFromSnapshot(snap.SnapshotId, null, "LOAD");
                Assert.Equal(world.Seed, loaded.State.Seed);
                Assert.NotEqual(world.WorldlineId, loaded.State.WorldlineId);
                Assert.Equal(world.WorldId, loaded.State.WorldId);
                Assert.Equal(world.Year, loaded.State.Year);
                // 读档后继续推进，与不读档直接推进结果一致（同 Seed 连续随机流）
                var world2 = SnapshotSerializer.CloneState(world);
                engine.AdvanceYears(world2, 4);
                engine.AdvanceYears(loaded.State, 4);
                Assert.Equal(StripWorldlineIdLine(SnapshotSerializer.SerializeState(world2, true)),
                    StripWorldlineIdLine(SnapshotSerializer.SerializeState(loaded.State, true)));
            }
        }

        [Fact]
        public void ListWorlds_ReportsCustomSaveNameAndLatestSnapshot()
        {
            using (var temp = new TempDatabase())
            {
                var engine = new SimulationEngine();
                var world = engine.NewWorld(new LinguaTide.Engine.Model.NewWorldOptions
                {
                    Seed = "sql-save-name",
                    PlayerDoctrine = LinguaTide.Engine.Model.DoctrineCode.TongWen,
                    EnablePolitics = true
                });
                SqlGameStore store = temp.Store;
                store.CreateWorld(world, "NEW_WORLD", "测试存档");
                engine.AdvanceYears(world, 10);
                store.SaveSnapshot(world);

                var item = Assert.Single(store.ListWorlds());
                Assert.Equal(world.WorldId, item.WorldId);
                Assert.Equal("测试存档", item.Name);
                Assert.Equal(10, item.Year);
                Assert.Equal(world.Seed, item.Seed);
                Assert.Equal(1, item.SnapshotCount); // FM 式：保存覆盖写，不追加快照批次
                Assert.NotNull(item.LastSavedAtUtc);
                Assert.Equal(DateTimeKind.Utc, item.LastSavedAtUtc.Value.Kind);
                Assert.True(store.SaveNameExists("测试存档"));
                Assert.Equal("测试存档", store.GetWorldName(world.WorldId));
            }
        }

        private static string StripWorldlineIdLine(string json)
        {
            var lines = json.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            return string.Join("\n", lines.Where(l =>
                !l.TrimStart().StartsWith("\"WorldlineId\"", StringComparison.Ordinal)));
        }

        private static string StripSeedLine(string json)
        {
            var lines = json.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            return string.Join("\n", lines.Where(l =>
                !l.TrimStart().StartsWith("\"Seed\"", StringComparison.Ordinal)
                && !l.TrimStart().StartsWith("\"WorldlineId\"", StringComparison.Ordinal)));
        }
    }
}
