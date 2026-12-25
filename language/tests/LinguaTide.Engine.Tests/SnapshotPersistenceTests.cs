using System;
using System.IO;
using System.Linq;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Persistence;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class SnapshotPersistenceTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();
        private static readonly DateTime FixedNow = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);

        private static string Canonical(WorldState world)
        {
            return SnapshotSerializer.SerializeState(world, false);
        }

        [Fact]
        public void Snapshot_IsDeepCopy_Serializable_AndHashProtected()
        {
            var world = Engine.NewWorld("p3-snapshot-roundtrip");
            Engine.AdvanceYears(world, 80);
            string before = Canonical(world);

            WorldSnapshot snapshot = SnapshotSerializer.CreateSnapshot(
                world, "snap-test", "TEST", null, null, FixedNow);
            Assert.Equal(before, Canonical(snapshot.State));
            Assert.Equal(snapshot.StateHash, SnapshotSerializer.ComputeStateHash(snapshot.State));
            Assert.NotSame(world.Settlements[0], snapshot.State.Settlements[0]);
            Assert.NotSame(world.Settlements[0].Rules, snapshot.State.Settlements[0].Rules);
            Assert.NotSame(world.Lexicon[0], snapshot.State.Lexicon[0]);

            string json = SnapshotSerializer.SerializeSnapshot(snapshot, true);
            WorldSnapshot loaded = SnapshotSerializer.DeserializeSnapshot(json);
            Assert.Equal(before, Canonical(loaded.State));
            Assert.Equal(snapshot.StateHash, loaded.StateHash);
            Assert.Equal(FixedNow, loaded.CreatedAtUtc);
            Assert.NotSame(snapshot.State.Settlements[0], loaded.State.Settlements[0]);

            // 读出的快照与原快照、原世界全部隔离。
            loaded.State.Settlements[0].Name = "被修改的聚落";
            loaded.State.Lexicon[0].FormTokens.Add("a");
            Assert.NotEqual("被修改的聚落", world.Settlements[0].Name);
            Assert.NotEqual("被修改的聚落", snapshot.State.Settlements[0].Name);
            Assert.False(world.Lexicon[0].FormTokens.Count == loaded.State.Lexicon[0].FormTokens.Count);

            // 篡改后完整性校验必须失败（年份/哈希不再匹配）。
            loaded.State.Year = loaded.State.Year + 1;
            Assert.Throws<InvalidDataException>(() => SnapshotSerializer.ValidateSnapshot(loaded));
        }

        [Fact]
        public void Replay_SameSeed_IsIdentical_ToContinuousRun()
        {
            var world = Engine.NewWorld("p3-replay");
            Engine.AdvanceYears(world, 60);
            WorldSnapshot start = Engine.Snapshot(world);
            var service = new WorldlineService(
                Path.Combine(Path.GetTempPath(), "LinguaTide-p3-replay-unused"), () => FixedNow);
            var engine = new SimulationEngine();

            WorldState a = service.Replay(engine, start, "p3-replay", 20);
            WorldState b = service.Replay(engine, start, "p3-replay", 20);
            var direct = Engine.NewWorld("p3-replay");
            Engine.AdvanceYears(direct, 80);

            Assert.Equal(Canonical(a), Canonical(b));
            Assert.Equal(Canonical(direct), Canonical(a));
        }

        [Fact]
        public void Continue_CreatesNewWorldlineAndSeed_ButPreservesHistoryAndOldSnapshot()
        {
            using (var repo = new TempRepo())
            {
                var engine = new SimulationEngine();
                var world = engine.NewWorld("p3-worldline");
                WorldRecord created = repo.Service.CreateWorld(world);
                engine.AdvanceYears(world, 40);
                WorldSnapshot saved = repo.Service.SaveSnapshot(world, "SAVE_40");
                WorldlineRecord oldLine = repo.Service.GetWorldline(created.ActiveWorldlineId);
                string savedPath = repo.Service.GetSnapshotFile(saved.SnapshotId);
                string savedText = File.ReadAllText(savedPath);

                WorldlineLoadResult loaded = repo.Service.ContinueFromSnapshot(
                    saved.SnapshotId, "branch-seed", "LOAD");

                Assert.Equal(40, loaded.State.Year);
                Assert.Equal("branch-seed", loaded.State.Seed);
                Assert.Equal("branch-seed", loaded.Worldline.Seed);
                Assert.Equal(40, loaded.Worldline.StartYear);
                Assert.Equal(1, loaded.Worldline.LineageDepth);
                Assert.Equal(saved.SnapshotId, loaded.Worldline.ParentSnapshotId);
                Assert.Equal(saved.SnapshotId, loaded.Snapshot.ParentSnapshotId);
                Assert.Equal(saved.WorldlineId, loaded.Worldline.ParentWorldlineId);
                Assert.Equal(world.WorldId, loaded.World.WorldId);
                Assert.Equal(loaded.Worldline.WorldlineId, loaded.World.ActiveWorldlineId);
                Assert.Equal(loaded.Worldline.WorldlineId, repo.Service.GetActiveWorldline(world.WorldId).WorldlineId);

                // 除 Seed/WorldlineId 外，读档瞬间的所有状态逐项等于快照。
                WorldState expected = SnapshotSerializer.CloneState(saved.State);
                expected.Seed = "branch-seed";
                expected.WorldlineId = loaded.Worldline.WorldlineId;
                Assert.Equal(Canonical(expected), Canonical(loaded.State));

                // 旧快照与旧世界线记录不被改写。
                Assert.Equal(savedText, File.ReadAllText(savedPath));
                WorldlineRecord oldAfter = repo.Service.GetWorldline(oldLine.WorldlineId);
                Assert.Equal(oldLine.LatestSnapshotId, oldAfter.LatestSnapshotId);
                Assert.Equal(oldLine.Seed, oldAfter.Seed);
                Assert.Equal(oldLine.InitialSnapshotId, oldAfter.InitialSnapshotId);

                // 新世界线有独立初始快照，旧线与新线同时存在。
                Assert.NotEqual(saved.SnapshotId, loaded.Snapshot.SnapshotId);
                Assert.Equal(3, repo.Service.ListSnapshots(world.WorldId).Count);
                Assert.Equal(2, repo.Service.ListWorldlines(world.WorldId).Count);
            }
        }

        [Fact]
        public void Continue_SameSeedReplaysSameFuture_DifferentSeedRerollsFuture()
        {
            var engine = new SimulationEngine();
            var baseWorld = engine.NewWorld("p3-reroll");
            Engine.AdvanceYears(baseWorld, 40);
            WorldSnapshot source = Engine.Snapshot(baseWorld);
            source.SnapshotId = "snap-source";

            using (var repoA = new TempRepo())
            using (var repoB = new TempRepo())
            using (var repoC = new TempRepo())
            {
                WorldlineLoadResult sameA = repoA.Service.ContinueFromSnapshot(source, "same-seed", "BRANCH");
                WorldlineLoadResult sameB = repoB.Service.ContinueFromSnapshot(source, "same-seed", "BRANCH");
                WorldlineLoadResult other = repoC.Service.ContinueFromSnapshot(source, "other-seed", "BRANCH");

                engine.AdvanceYears(sameA.State, 40);
                engine.AdvanceYears(sameB.State, 40);
                engine.AdvanceYears(other.State, 40);

                Assert.Equal(Canonical(sameA.State), Canonical(sameB.State));
                Assert.Equal(sameA.State.WorldlineId, sameB.State.WorldlineId);

                WorldState normalizedA = SnapshotSerializer.CloneState(sameA.State);
                WorldState normalizedOther = SnapshotSerializer.CloneState(other.State);
                normalizedA.Seed = "seed";
                normalizedA.WorldlineId = "line";
                normalizedOther.Seed = "seed";
                normalizedOther.WorldlineId = "line";
                Assert.NotEqual(Canonical(normalizedA), Canonical(normalizedOther));
            }
        }

        [Fact]
        public void SaveSnapshot_BuildsParentChain_AndAdvancesLatestPointer()
        {
            using (var repo = new TempRepo())
            {
                var engine = new SimulationEngine();
                var world = engine.NewWorld("p3-chain");
                repo.Service.CreateWorld(world);
                engine.AdvanceYears(world, 25);
                WorldSnapshot first = repo.Service.SaveSnapshot(world, "SAVE_25");
                engine.AdvanceYears(world, 25);
                WorldSnapshot second = repo.Service.SaveSnapshot(world, "SAVE_50");

                Assert.Equal(first.SnapshotId, second.ParentSnapshotId);
                Assert.Equal(world.WorldlineId, second.ParentWorldlineId);
                Assert.Equal(world.Year, second.Year);
                Assert.Equal(second.SnapshotId, repo.Service.GetActiveWorldline(world.WorldId).LatestSnapshotId);
                Assert.Equal(3, repo.Service.ListSnapshots(world.WorldId).Count);
                Assert.Equal(first.StateHash, repo.Service.LoadSnapshot(first.SnapshotId).StateHash);
            }
        }

        private sealed class TempRepo : IDisposable
        {
            public TempRepo()
            {
                Root = Path.Combine(Path.GetTempPath(), "LinguaTide-p3-" + Guid.NewGuid().ToString("N"));
                Service = new WorldlineService(Root, () => FixedNow);
            }

            public string Root { get; }
            public WorldlineService Service { get; }

            public void Dispose()
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, true);
            }
        }
    }
}
