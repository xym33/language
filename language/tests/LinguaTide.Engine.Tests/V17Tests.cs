using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    /// <summary>
    /// v1.7 战争收束与附庸规则测试：结束条件触发后再按档结算、HIGH 拒绝求和、
    /// 占领聚落作跳板、疲惫按年累计、宗主援助抽样、停战覆盖附庸、附庸合并/脱离/独立战争。
    /// 测试宿主统一用 ArgmaxDecisionPolicy 以保证可断言（仅测试侧可注入）。
    /// </summary>
    public class V17Tests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static PoliticsYearService Service()
        {
            return new PoliticsYearService(Engine.Config, new ArgmaxDecisionPolicy());
        }

        [Fact]
        public void Peace_StandoffWhite_WhenBothExhaustedAndScoreLow_NoTimeoutRule()
        {
            var world = Engine.NewWorld("v17-standoff-1");
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity a = world.Polities.OrderBy(p => p.Id).First();
            Polity d = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            svc.DeclareWar(world, a, d, 1, "TEST");
            War war = world.Wars.Last();
            war.WarScore = 10;

            // 未触发求和（S 未到 ±50、双方疲惫 <70）→ 不结算；也不再有 25 年强制停战
            a.WarExhaustion = 20;
            d.WarExhaustion = 20;
            svc.CheckPeace(world, war, 60, a, d);
            Assert.Equal(WarState.Active, war.State);

            // 双方疲惫 ≥60 且 |S| ≤20 → 僵持白和（无条款）
            a.WarExhaustion = 60;
            d.WarExhaustion = 64;
            svc.CheckPeace(world, war, 61, a, d);
            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.DoesNotContain(world.Events, e => e.EventType == "PEACE_TERMS_SIGNED");
        }

        [Fact]
        public void StalledWar_WithoutReachableTarget_SettlesImmediately_AndExhaustionStillAccrues()
        {
            var world = Engine.NewWorld("v17-stall-1");
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity a = world.Polities.OrderBy(p => p.Id).First();
            Polity d = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            svc.DeclareWar(world, a, d, 1, "TEST");
            War war = world.Wars.Last();
            foreach (var route in world.Routes) route.DisabledUntilYear = 99999;

            svc.ProcessWars(world, 2);

            // 无任何可达目标聚落：当年直接按当前分数（0）白和，不再空转到 25 年
            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(0, war.WarScore);
            Assert.DoesNotContain(world.Events, e => e.EventType == "WAR_BATTLE");
            // 无战役年份疲惫仍先 +6（ProcessWars 统一累计），战后恢复 −4 → 净 +2
            Assert.Equal(2, a.WarExhaustion);
            Assert.Equal(2, d.WarExhaustion);
        }

        [Fact]
        public void Peace_PressAllowedWhenLeaderFresh_AndForcedWhenExhausted()
        {
            var world = Engine.NewWorld("v17-press-1");
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity a = world.Polities.OrderBy(p => p.Id).First();
            Polity d = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            svc.DeclareWar(world, a, d, 1, "TEST");
            War war = world.Wars.Last();
            Settlement capital = world.Settlements.First(s => s.Id == d.CapitalSettlementId);
            capital.OccupiedByPolityId = a.Id;
            capital.OccupiedSinceYear = 1;
            war.WarScore = 40;

            // 战败方疲惫求和；领先方仍有余力（疲惫 10 < 50）且占首都 → HIGH 抽样可拒绝
            d.WarExhaustion = 70;
            a.WarExhaustion = 10;
            svc.CheckPeace(world, war, 2, a, d);
            Assert.Equal(WarState.Active, war.State);
            Assert.Contains(world.AIDecisionLogs, l => l.StageCode == "PEACE_SETTLE"
                && l.Class == "HIGH" && l.ChosenKey == "PRESS");

            // 领先方疲惫达到 50 → 不得拒绝，按当前 40–54 档成交
            a.WarExhaustion = 50;
            svc.CheckPeace(world, war, 3, a, d);
            Assert.Equal(WarState.EndedByPeace, war.State);
        }

        [Fact]
        public void Reachability_OccupiedSettlementServesAsStagingGround()
        {
            WorldState world = null;
            Polity attacker = null, defender = null;
            Settlement front = null, back = null;
            for (int i = 1; i <= 80 && world == null; i++)
            {
                var candidate = Engine.NewWorld("v17-reach-" + i);
                candidate.PoliticsEnabled = true;
                foreach (var a in candidate.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id))
                {
                    foreach (var d in candidate.Polities.Where(p => p.Id != a.Id && p.Status == PolityStatus.Active)
                        .OrderBy(p => p.Id))
                    {
                        var aIds = new HashSet<int>(candidate.Settlements.Where(s => s.PolityId == a.Id).Select(s => s.Id));
                        var dMembers = candidate.Settlements.Where(s => s.PolityId == d.Id).OrderBy(s => s.Id).ToList();
                        foreach (var f in dMembers)
                        {
                            bool fAdjA = candidate.Routes.Any(r =>
                                (r.FromSettlementId == f.Id && aIds.Contains(r.ToSettlementId))
                                || (r.ToSettlementId == f.Id && aIds.Contains(r.FromSettlementId)));
                            if (!fAdjA) continue;
                            foreach (var b in dMembers.Where(x => x.Id != f.Id))
                            {
                                bool bAdjF = candidate.Routes.Any(r =>
                                    (r.FromSettlementId == b.Id && r.ToSettlementId == f.Id)
                                    || (r.ToSettlementId == b.Id && r.FromSettlementId == f.Id));
                                if (!bAdjF) continue;
                                bool bAdjA = candidate.Routes.Any(r =>
                                    (r.FromSettlementId == b.Id && aIds.Contains(r.ToSettlementId))
                                    || (r.ToSettlementId == b.Id && aIds.Contains(r.FromSettlementId)));
                                if (bAdjA) continue;
                                world = candidate; attacker = a; defender = d; front = f; back = b;
                                break;
                            }
                            if (world != null) break;
                        }
                        if (world != null) break;
                    }
                    if (world != null) break;
                }
            }
            Assert.NotNull(world);

            var svc = Service();
            svc.DeclareWar(world, attacker, defender, 1, "TEST");
            War war = world.Wars.Last();
            // 占领前沿聚落 front；后方聚落 back 与攻方原有聚落无直接通路，只能经 front 推进
            front.OccupiedByPolityId = attacker.Id;
            front.OccupiedSinceYear = 1;
            svc.ProcessWars(world, 2);

            var targetLog = world.AIDecisionLogs.FirstOrDefault(l => l.StageCode == "WAR_TARGET"
                && l.Year == 2 && l.DecisionCode == "WAR:" + war.Id);
            Assert.NotNull(targetLog);
            Assert.Contains("WAR_TARGET|" + back.Id, targetLog.CandidatesJson);
        }

        [Fact]
        public void OverlordAid_IsSampledDecision_AndTruceCoversVassal()
        {
            WorldState world = null;
            for (int i = 1; i <= 40 && world == null; i++)
            {
                var candidate = Engine.NewWorld("v17-aid-" + i);
                if (candidate.Polities.Count >= 3) world = candidate;
            }
            Assert.NotNull(world);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity overlord = world.Polities.OrderBy(p => p.Id).First();
            Polity vassal = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            Polity attacker = world.Polities.OrderBy(p => p.Id).Skip(2).First();
            vassal.OverlordPolityId = overlord.Id;
            vassal.ProtectionBroken = false;

            // ① 停战覆盖附庸：攻方与宗主有停战 → 不得对附庸宣战
            world.Truces.Add(new Truce
            {
                Id = world.NextTruceId++,
                PolityAId = System.Math.Min(attacker.Id, overlord.Id),
                PolityBId = System.Math.Max(attacker.Id, overlord.Id),
                StartYear = 1,
                EndYear = 11
            });
            svc.DeclareWar(world, attacker, vassal, 2, "TEST");
            Assert.DoesNotContain(world.Wars, w => w.AttackerLeaderId == attacker.Id && w.DefenderLeaderId == vassal.Id);
            world.Truces.Clear();

            // ② 关系好、同文化、宗主未疲惫 → Argmax 选 JOIN
            svc.GetRelation(world, overlord.Id, vassal.Id).Value = 80;
            vassal.StateCultureId = overlord.StateCultureId;
            overlord.WarExhaustion = 0;
            svc.DeclareWar(world, attacker, vassal, 3, "TEST");
            War war = world.Wars.Last();
            Assert.Contains(world.AIDecisionLogs, l => l.StageCode == "OVERLORD_AID" && l.ChosenKey == "JOIN");
            Assert.Contains(world.WarParticipants, p => p.WarId == war.Id && p.PolityId == overlord.Id
                && p.Side == "Defender" && p.Active);
            Assert.Contains(world.Events, e => e.EventType == "OVERLORD_JOINED" && e.PolityId == overlord.Id);

            // ③ 关系差、异文化、宗主疲惫 → Argmax 选 ABSTAIN：不参战、附庸关系 −20、ProtectionBroken
            WorldState w2 = null;
            for (int i = 1; i <= 40 && w2 == null; i++)
            {
                var candidate = Engine.NewWorld("v17-aid-abstain-" + i);
                if (candidate.Polities.Count >= 3) w2 = candidate;
            }
            Assert.NotNull(w2);
            w2.PoliticsEnabled = true;
            var svc2 = Service();
            Polity o2 = w2.Polities.OrderBy(p => p.Id).First();
            Polity v2 = w2.Polities.OrderBy(p => p.Id).Skip(1).First();
            Polity a2 = w2.Polities.OrderBy(p => p.Id).Skip(2).First();
            v2.OverlordPolityId = o2.Id;
            v2.StateCultureId = w2.Cultures.First(c => c.Id != o2.StateCultureId).Id;
            o2.WarExhaustion = 60;
            svc2.GetRelation(w2, o2.Id, v2.Id).Value = -60;
            svc2.DeclareWar(w2, a2, v2, 2, "TEST");
            War war2 = w2.Wars.Last();
            Assert.Contains(w2.AIDecisionLogs, l => l.StageCode == "OVERLORD_AID" && l.ChosenKey == "ABSTAIN");
            Assert.DoesNotContain(w2.WarParticipants, p => p.WarId == war2.Id && p.PolityId == o2.Id);
            Assert.True(v2.ProtectionBroken);
            Assert.True(svc2.GetRelation(w2, o2.Id, v2.Id).Value <= -80 + 1e-6);
            Assert.Contains(w2.Events, e => e.EventType == "OVERLORD_ABANDONED" && e.PolityId == o2.Id);
        }

        [Fact]
        public void VassalReview_MergesSameCultureWeakVassal()
        {
            WorldState world = null;
            Polity overlord = null, vassal = null;
            for (int i = 1; i <= 40 && world == null; i++)
            {
                var candidate = Engine.NewWorld("v17-merge-" + i);
                if (candidate.Polities.Count < 3) continue;
                var polities = candidate.Polities.OrderBy(p => p.Id).ToList();
                Polity o = polities.FirstOrDefault(p => candidate.Settlements.Count(x => x.PolityId == p.Id)
                    <= Engine.Config.Balance.Politics.OverlordMaxSettlements);
                Polity v = polities.FirstOrDefault(p => p.Id != (o != null ? o.Id : 0)
                    && candidate.Settlements.Count(x => x.PolityId == p.Id) <= Engine.Config.Balance.Politics.VassalMaxSettlements);
                if (o == null || v == null) continue;
                world = candidate; overlord = o; vassal = v;
            }
            Assert.NotNull(world);
            world.PoliticsEnabled = true;
            var svc = Service();
            vassal.OverlordPolityId = overlord.Id;
            vassal.StateCultureId = overlord.StateCultureId;
            vassal.SameCultureYears = Engine.Config.Balance.Politics.VassalMergeYears;
            vassal.Legitimacy = 10;
            vassal.IsAtWar = false;
            overlord.IsAtWar = false;
            svc.GetRelation(world, overlord.Id, vassal.Id).Value = 80;
            int vassalSettlements = world.Settlements.Count(p => p.PolityId == vassal.Id);
            int overlordSettlementsBefore = world.Settlements.Count(p => p.PolityId == overlord.Id);
            var vassalSettlementIds = new HashSet<int>(world.Settlements
                .Where(s => s.PolityId == vassal.Id).Select(s => s.Id));

            svc.RunVassalReviews(world, 20);

            Assert.Equal(PolityStatus.Historical, vassal.Status);
            Assert.Contains(world.Events, e => e.EventType == "VASSAL_ANNEXED"
                && e.PolityId == overlord.Id && e.Title.Contains(vassal.Name));
            Assert.Equal(overlordSettlementsBefore + vassalSettlements,
                world.Settlements.Count(p => p.PolityId == overlord.Id));
            Assert.All(world.Settlements.Where(s => vassalSettlementIds.Contains(s.Id)),
                s => Assert.True(s.PoliticalLoyalty <= 20 + 1e-9,
                    "被吞并聚落政治忠诚封顶 20，实际 " + s.PoliticalLoyalty));
        }

        [Fact]
        public void VassalReview_PeacefulIndependence_WhenProtectionBroken()
        {
            WorldState world = null;
            Polity overlord = null, vassal = null;
            for (int i = 1; i <= 40 && world == null; i++)
            {
                var candidate = Engine.NewWorld("v17-pindep-" + i);
                if (candidate.Polities.Count >= 3) { world = candidate; }
            }
            Assert.NotNull(world);
            world.PoliticsEnabled = true;
            var svc = Service();
            overlord = world.Polities.OrderBy(p => p.Id).First();
            vassal = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            vassal.OverlordPolityId = overlord.Id;
            vassal.ProtectionBroken = true;
            vassal.SameCultureYears = 0;
            vassal.Legitimacy = 40;
            vassal.IsAtWar = false;
            overlord.IsAtWar = false;
            overlord.Legitimacy = 60;
            overlord.LastDefeatYear = null;
            svc.GetRelation(world, overlord.Id, vassal.Id).Value = 0;

            svc.RunVassalReviews(world, 20);

            Assert.Null(vassal.OverlordPolityId);
            Assert.False(vassal.ProtectionBroken);
            Assert.Contains(world.Events, e => e.EventType == "VASSAL_INDEPENDENCE" && e.PolityId == vassal.Id);
            Assert.Equal(-20, svc.GetRelation(world, overlord.Id, vassal.Id).Value, 6);
            Assert.Contains(world.Truces, t => t.EndYear == 20 + Engine.Config.Balance.Politics.VassalIndepTruceYears
                && ((t.PolityAId == vassal.Id && t.PolityBId == overlord.Id)
                    || (t.PolityAId == overlord.Id && t.PolityBId == vassal.Id)));
        }

        [Fact]
        public void Vassal_IndependenceWar_DeclaredAndWon_GrantsIndependence()
        {
            WorldState world = null;
            for (int i = 1; i <= 40 && world == null; i++)
            {
                var candidate = Engine.NewWorld("v17-indepwar-" + i);
                if (candidate.Polities.Count >= 3) world = candidate;
            }
            Assert.NotNull(world);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity overlord = world.Polities.OrderBy(p => p.Id).First();
            Polity vassal = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            vassal.OverlordPolityId = overlord.Id;
            vassal.WarExhaustion = 0;
            vassal.Legitimacy = 60;
            overlord.Legitimacy = 45;
            foreach (var s in world.Settlements.Where(s => s.PolityId == vassal.Id))
            {
                s.Population = 300;
                s.PoliticalLoyalty = 100;
            }
            foreach (var s in world.Settlements.Where(s => s.PolityId == overlord.Id))
            {
                s.Population = 50;
                s.PoliticalLoyalty = 50;
            }
            foreach (var p in world.Settlements.Where(p => p.PolityId == vassal.Id)) p.LinguisticIntegration = 1.0;

            svc.RunDiplomacy(world, 2);

            War war = world.Wars.FirstOrDefault(w => w.CasusBelli == "INDEPENDENCE");
            Assert.NotNull(war);
            Assert.Equal(vassal.Id, war.AttackerLeaderId);
            Assert.Equal(overlord.Id, war.DefenderLeaderId);

            // 附庸视角 45 分、宗主疲惫求和、附庸无法拒绝 → 宗主承认独立
            war.WarScore = 45;
            overlord.WarExhaustion = 70;
            vassal.WarExhaustion = 50;
            svc.CheckPeace(world, war, 3, vassal, overlord);
            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Null(vassal.OverlordPolityId);
            Assert.Contains(world.Events, e => e.EventType == "VASSAL_INDEPENDENCE" && e.PolityId == vassal.Id);
        }

        [Fact]
        public void Vassal_IndependenceWar_OverlordWins_AnnexesVassal()
        {
            WorldState world = null;
            for (int i = 1; i <= 40 && world == null; i++)
            {
                var candidate = Engine.NewWorld("v17-indepwar-lose-" + i);
                if (candidate.Polities.Count >= 3) world = candidate;
            }
            Assert.NotNull(world);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity overlord = world.Polities.OrderBy(p => p.Id).First();
            Polity vassal = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            vassal.OverlordPolityId = overlord.Id;
            svc.DeclareWar(world, vassal, overlord, 1, "INDEPENDENCE", true);
            War war = world.Wars.Last();
            Assert.Equal("INDEPENDENCE", war.CasusBelli);

            Settlement capital = world.Settlements.First(s => s.Id == vassal.CapitalSettlementId);
            capital.OccupiedByPolityId = overlord.Id;
            capital.OccupiedSinceYear = 1;
            war.WarScore = -80;
            vassal.WarExhaustion = 70;
            overlord.WarExhaustion = 50;
            int vassalSettlements = world.Settlements.Count(p => p.PolityId == vassal.Id);

            svc.CheckPeace(world, war, 2, vassal, overlord);

            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(PolityStatus.Historical, vassal.Status);
            Assert.Contains(world.Events, e => e.EventType == "VASSAL_ANNEXED" && e.PolityId == overlord.Id);
            Assert.Equal(0, world.Settlements.Count(p => p.PolityId == vassal.Id));
            Assert.True(world.Settlements.Count(p => p.PolityId == overlord.Id) >= vassalSettlements);
        }

        [Fact]
        public void EndWar_ClearsOccupationsOfAllParticipants()
        {
            WorldState world = null;
            for (int i = 1; i <= 40 && world == null; i++)
            {
                var candidate = Engine.NewWorld("v17-endwar-" + i);
                if (candidate.Polities.Count >= 3) world = candidate;
            }
            Assert.NotNull(world);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity attacker = world.Polities.OrderBy(p => p.Id).First();
            Polity vassal = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            Polity defender = world.Polities.OrderBy(p => p.Id).Skip(2).First();
            vassal.OverlordPolityId = attacker.Id;
            svc.DeclareWar(world, attacker, defender, 1, "TEST");
            War war = world.Wars.Last();
            Settlement target = world.Settlements.First(p => p.PolityId == defender.Id);
            target.OccupiedByPolityId = vassal.Id; // 附庸（非领袖）占领
            target.OccupiedSinceYear = 1;
            war.WarScore = 5;
            attacker.WarExhaustion = 60;
            defender.WarExhaustion = 62;

            svc.CheckPeace(world, war, 2, attacker, defender);

            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Null(target.OccupiedByPolityId);
        }
    }
}
