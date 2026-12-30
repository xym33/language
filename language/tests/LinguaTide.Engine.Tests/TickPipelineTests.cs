using System;
using System.Linq;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Persistence;
using LinguaTide.Engine.Time;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class TickPipelineTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static string Canonical(WorldState world)
        {
            return SnapshotSerializer.SerializeState(world, false);
        }

        [Fact]
        public void TickTrace_HasElevenFixedStepsInOrder()
        {
            var world = Engine.NewWorld("p3-tick-order");
            var pipeline = new TickPipeline(Engine.Config);
            TickTrace trace = pipeline.AdvanceYear(world);

            Assert.Equal(1, world.Year);
            Assert.Equal(1, trace.Year);
            Assert.Equal(Enumerable.Range(1, 12), trace.Steps.Select(s => s.Step));
            Assert.Equal(
                new[]
                {
                    "ERA_AND_TIMERS", "INFRASTRUCTURE", "WAR", "SETTLEMENT_AND_POLITY",
                    "CULTURE", "ACTIONS_AND_ADMIN", "LANGUAGE", "INTELLIGIBILITY_AND_AGGREGATES",
                    "GOVERNANCE_AND_RELATIONS", "REVIEW_WINDOWS", "POPULATION_AND_SETTLEMENTS",
                    "SCHOOL_PENDING"
                },
                trace.Steps.Select(s => s.Code));
            Assert.True(trace.Steps[0].Implemented);
            Assert.True(trace.Steps[2].Implemented);
            Assert.True(trace.Steps[3].Implemented);
            Assert.True(trace.Steps[4].Implemented);
            Assert.True(trace.Steps[5].Implemented);
            Assert.True(trace.Steps[6].Implemented);
            Assert.True(trace.Steps[7].Implemented);
            Assert.True(trace.Steps[8].Implemented);
            Assert.True(trace.Steps[9].Implemented);
            Assert.True(trace.Steps[10].Implemented);
            Assert.True(trace.Steps[11].Implemented);
            Assert.All(trace.Steps.Where(s => s.Step == 2),
                s => Assert.False(s.Implemented));
        }

        [Fact]
        public void EraAndConcepts_AreUnlockedInStepOne_NotLanguageStep()
        {
            var world = Engine.NewWorld("p3-tick-era");
            // v1.13：概念按聚落院舍条件解锁，给聚落补书院才会生成文字时代概念。
            for (int i = 0; i < world.Settlements.Count; i++)
            {
                world.Houses.Add(new House
                {
                    Id = world.NextHouseId++,
                    SchoolId = 1,
                    SettlementId = world.Settlements[i].Id,
                    Type = HouseType.Academy,
                    State = HouseState.Active,
                    StartYear = 0,
                    CompleteYear = 0
                });
            }
            var pipeline = new TickPipeline(Engine.Config);
            for (int i = 0; i < 59; i++) pipeline.AdvanceYear(world);

            TickTrace trace = pipeline.AdvanceYear(world);
            Assert.Equal(60, world.Year);
            Assert.Equal(Era.Script, world.Era);
            Assert.Equal(7, world.Meanings.Count(m => !m.IsCore && m.EraUnlocked == (int)Era.Script));
            // 第 1 步应包含 ERA 与 3 个 NEW_CONCEPT 事件；第 8 步不掷语言骰也不写事件。
            Assert.True(trace.Steps[0].EventCountDelta >= 4);
            Assert.True(trace.Steps[6].FormHistoryDelta > 0);
            Assert.Equal(0, trace.Steps[7].EventCountDelta);
            Assert.Equal(0, trace.Steps[7].FormHistoryDelta);
        }

        [Fact]
        public void Pipeline_EqualsDirectLanguageYearService()
        {
            var pipelineWorld = Engine.NewWorld("p3-tick-equal");
            var directWorld = Engine.NewWorld("p3-tick-equal");
            Engine.AdvanceYears(pipelineWorld, 80);

            var language = new LanguageEngine(Engine.Config);
            // v1.11：A0（未启用政治层）不执行第 11 步人口/聚落服务，纯语言推进与管线一致。
            for (int i = 0; i < 80; i++)
                language.AdvanceYear(directWorld);

            // P10 的章节摘要由管线在年末写入；直接调用语言引擎不会生成摘要，语言状态仍须逐字一致。
            pipelineWorld.Summaries.Clear();
            pipelineWorld.Ending = null;
            Assert.Equal(Canonical(pipelineWorld), Canonical(directWorld));
        }

        [Fact]
        public void Advance_IsDeterministic_AndSplitInvariant()
        {
            var a = Engine.NewWorld("p3-tick-det");
            var b = Engine.NewWorld("p3-tick-det");
            Engine.AdvanceYears(a, 120);
            Engine.AdvanceYears(b, 47);
            Engine.AdvanceYears(b, 73);
            Assert.Equal(Canonical(a), Canonical(b));
        }

        [Fact]
        public void SnapshotRestore_WithSameSeed_ContinuesIdentically()
        {
            var continuous = Engine.NewWorld("p3-tick-restore");
            Engine.AdvanceYears(continuous, 90);

            var interrupted = Engine.NewWorld("p3-tick-restore");
            Engine.AdvanceYears(interrupted, 40);
            WorldSnapshot snapshot = Engine.Snapshot(interrupted);
            WorldState restored = Engine.Restore(snapshot, "p3-tick-restore");
            Engine.AdvanceYears(restored, 50);

            Assert.Equal(Canonical(continuous), Canonical(restored));
        }
    }
}
