using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    /// <summary>
    /// v1.12 补丁和约灭国（7.5.4 / 7.5.9）：
    /// 全境被占 → 直接灭国（不设继承政权、不再在附庸/灭国间抽样）；
    /// ≥75 且控制败方首都但未全境被占 → 按占领割地、败方迁都、附庸化；
    /// ≥75 但未控首都 → 归入 55–74 档（按占领割地 + 1 项语言/文化条款）。
    /// </summary>
    public class V18Tests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static PoliticsYearService Service()
        {
            return new PoliticsYearService(Engine.Config);
        }

        private static bool PrepareWar(WorldState world, out PoliticsYearService svc, out Polity winner,
            out Polity loser, out War war)
        {
            svc = Service();
            winner = world.Polities.OrderBy(p => p.Id).First();
            loser = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            svc.DeclareWar(world, winner, loser, 1, "TEST");
            war = world.Wars.Last();
            winner.WarExhaustion = 20;
            loser.WarExhaustion = 70;
            war.WarScore = 80;
            int loserId = loser.Id;
            return world.Settlements.Any(s => s.PolityId == loserId);
        }

        [Fact]
        public void Peace_FullOccupation_AnnexesDirectly_NoSuccessor()
        {
            var world = Engine.NewWorld("v18-annex-full");
            world.PoliticsEnabled = true;
            Assert.True(PrepareWar(world, out var svc, out var winner, out var loser, out var war));
            var members = world.Settlements.Where(s => s.PolityId == loser.Id).OrderBy(s => s.Id).ToList();
            foreach (var s in members)
            {
                s.OccupiedByPolityId = winner.Id;
                s.OccupiedSinceYear = 1;
            }
            int activeBefore = world.Polities.Count(p => p.Status == PolityStatus.Active);

            svc.CheckPeace(world, war, 2, winner, loser);

            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(PolityStatus.Historical, loser.Status);
            Assert.DoesNotContain(world.Settlements, s => s.PolityId == loser.Id);
            Assert.All(members, m => Assert.Equal(winner.Id, world.Settlements.First(x => x.Id == m.Id).PolityId));
            Assert.Contains(world.Events, e => e.EventType == "POLITY_ANNEXED" && e.PolityId == winner.Id);
            Assert.DoesNotContain(world.Events, e => e.EventType == "VASSALIZED");
            Assert.DoesNotContain(world.AIDecisionLogs, l => l.StageCode == "PEACE_ANNEX");
            Assert.Equal(activeBefore - 1, world.Polities.Count(p => p.Status == PolityStatus.Active));
        }

        [Fact]
        public void Peace_CapitalOccupiedNotFull_Vassalizes_CedesOccupied_AndRelocatesCapital()
        {
            var world = Engine.NewWorld("v18-annex-capital");
            world.PoliticsEnabled = true;
            Assert.True(PrepareWar(world, out var svc, out var winner, out var loser, out var war));
            var members = world.Settlements.Where(s => s.PolityId == loser.Id).OrderBy(s => s.Id).ToList();
            Assert.True(members.Count >= 2, "初始政权至少 2 聚落");
            Settlement capital = members.First(s => s.Id == loser.CapitalSettlementId);
            int origCapitalId = capital.Id;
            capital.OccupiedByPolityId = winner.Id;
            capital.OccupiedSinceYear = 1;

            svc.CheckPeace(world, war, 2, winner, loser);

            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(winner.Id, capital.PolityId);
            Assert.Null(capital.OccupiedByPolityId);
            Assert.Equal(PolityStatus.Active, loser.Status);
            Assert.Equal(winner.Id, loser.OverlordPolityId);
            Assert.NotEqual(origCapitalId, loser.CapitalSettlementId);
            Assert.Equal(loser.Id, world.Settlements.First(s => s.Id == loser.CapitalSettlementId).PolityId);
            Assert.Contains(world.Events, e => e.EventType == "VASSALIZED" && e.PolityId == winner.Id);
            Assert.Contains(world.Events, e => e.EventType == "SETTLEMENT_CEDED" && e.SettlementId == origCapitalId);
            Assert.DoesNotContain(world.Events, e => e.EventType == "POLITY_ANNEXED");
            Assert.DoesNotContain(world.AIDecisionLogs, l => l.StageCode == "PEACE_ANNEX");
        }

        [Fact]
        public void Peace_HighScoreWithoutCapital_CedesOccupiedWithClause_NoVassalize()
        {
            var world = Engine.NewWorld("v18-annex-nocap");
            world.PoliticsEnabled = true;
            Assert.True(PrepareWar(world, out var svc, out var winner, out var loser, out var war));
            var members = world.Settlements.Where(s => s.PolityId == loser.Id).OrderBy(s => s.Id).ToList();
            Settlement target = members.First(s => s.Id != loser.CapitalSettlementId);
            target.OccupiedByPolityId = winner.Id;
            target.OccupiedSinceYear = 1;
            // 领先方疲惫 ≥50 → 不得拒绝求和，按 s=80 但未控首都的档位结算（55–74 档）
            winner.WarExhaustion = 55;

            svc.CheckPeace(world, war, 2, winner, loser);

            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(winner.Id, target.PolityId);
            Assert.Equal(PolityStatus.Active, loser.Status);
            Assert.Null(loser.OverlordPolityId);
            Assert.DoesNotContain(world.Events, e => e.EventType == "VASSALIZED");
            Assert.DoesNotContain(world.Events, e => e.EventType == "POLITY_ANNEXED");
            Assert.Contains(world.Treaties, t => t.Type == TreatyType.PeaceClause && t.Active);
        }
    }
}
