using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    /// <summary>v1.12 修订：和约条款（合格被占聚落、55–69 条款、70–74 无占不强附庸）与政变首都规则。</summary>
    public class V112RevisionTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static bool Connected(WorldState world, List<int> ids)
        {
            if (ids.Count <= 1) return true;
            var set = new HashSet<int>(ids);
            var seen = new HashSet<int>();
            var q = new Queue<int>();
            q.Enqueue(ids[0]);
            seen.Add(ids[0]);
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                foreach (var r in world.Routes)
                {
                    int other = r.FromSettlementId == cur ? r.ToSettlementId
                        : r.ToSettlementId == cur ? r.FromSettlementId : 0;
                    if (other != 0 && set.Contains(other) && seen.Add(other)) q.Enqueue(other);
                }
            }
            return seen.Count == set.Count;
        }

        private static bool IsOwned(WorldState world, int settlementId, int polityId)
        {
            return world.Settlements.Any(s => s.Id == settlementId && s.PolityId == polityId);
        }

        private static Settlement FindBoundaryCandidate(WorldState world, Polity attacker, Polity defender)
        {
            List<int> members = world.Settlements.Where(s => s.PolityId == defender.Id)
                .Select(s => s.Id).ToList();
            foreach (var target in world.Settlements.Where(s => s.PolityId == defender.Id
                && s.Status == SettlementStatus.Active && s.Id != defender.CapitalSettlementId)
                .OrderBy(s => s.Id))
            {
                bool adjacent = world.Routes.Any(r =>
                    (r.FromSettlementId == target.Id && IsOwned(world, r.ToSettlementId, attacker.Id))
                    || (r.ToSettlementId == target.Id && IsOwned(world, r.FromSettlementId, attacker.Id)));
                if (!adjacent) continue;
                List<int> remain = members.Where(id => id != target.Id).ToList();
                if (remain.Count == 0 || !Connected(world, remain)) continue;
                return target;
            }
            return null;
        }

        [Fact]
        public void Peace_Tier45_CedesOccupiedWithoutClause()
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                var world = Engine.NewWorld("v112-peace-40-" + attempt);
                world.PoliticsEnabled = true;
                var svc = new PoliticsYearService(Engine.Config);
                foreach (var attacker in world.Polities.OrderBy(p => p.Id))
                {
                    foreach (var defender in world.Polities.OrderBy(p => p.Id).Where(p => p.Id != attacker.Id))
                    {
                        Settlement target = FindBoundaryCandidate(world, attacker, defender);
                        if (target == null) continue;
                        svc.DeclareWar(world, attacker, defender, 1, "TEST");
                        War war = world.Wars.Last();
                        target.OccupiedByPolityId = attacker.Id;
                        target.OccupiedSinceYear = 1;
                        war.WarScore = 45;
                        attacker.WarExhaustion = 55;
                        defender.WarExhaustion = 70;
                        double legitBefore = defender.Legitimacy;
                        svc.CheckPeace(world, war, 2, attacker, defender);

                        Assert.Equal(WarState.EndedByPeace, war.State);
                        Assert.Equal(attacker.Id, target.PolityId);
                        Assert.Null(target.OccupiedByPolityId);
                        Assert.Equal(PolityStatus.Active, defender.Status);
                        Assert.Equal(legitBefore - 10.0, defender.Legitimacy, 6);
                        Assert.DoesNotContain(world.Treaties, t => t.Type == TreatyType.PeaceClause && t.Active);
                        Assert.Contains(world.Events, e => e.EventType == "SETTLEMENT_CEDED"
                            && e.SettlementId == target.Id);
                        return;
                    }
                }
            }
            Assert.True(false, "未找到符合条件的种子/政权对");
        }

        [Fact]
        public void Peace_Tier55_CedesOneSettlement_AndSignsClause()
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                var world = Engine.NewWorld("v112-peace-55-" + attempt);
                world.PoliticsEnabled = true;
                var svc = new PoliticsYearService(Engine.Config);
                foreach (var attacker in world.Polities.OrderBy(p => p.Id))
                {
                    foreach (var defender in world.Polities.OrderBy(p => p.Id).Where(p => p.Id != attacker.Id))
                    {
                        Settlement target = FindBoundaryCandidate(world, attacker, defender);
                        if (target == null) continue;
                        svc.DeclareWar(world, attacker, defender, 1, "TEST");
                        War war = world.Wars.Last();
                        target.OccupiedByPolityId = attacker.Id;
                        target.OccupiedSinceYear = 1;
                        war.WarScore = 60;
                        attacker.WarExhaustion = 55;
                        defender.WarExhaustion = 70;
                        svc.CheckPeace(world, war, 2, attacker, defender);

                        Assert.Equal(WarState.EndedByPeace, war.State);
                        Assert.Equal(attacker.Id, target.PolityId);
                        Assert.Contains(world.Treaties, t => t.Type == TreatyType.PeaceClause && t.Active);
                        Assert.Contains(world.Events, e => e.EventType == "PEACE_TERMS_SIGNED");
                        return;
                    }
                }
            }
            Assert.True(false, "未找到符合 55–69 档条件的种子/政权对");
        }

        [Fact]
        public void Peace_Tier72_NoOccupation_DoesNotVassalize()
        {
            var world = Engine.NewWorld("v112-peace-72");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity attacker = world.Polities.OrderBy(p => p.Id).First();
            Polity defender = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            svc.DeclareWar(world, attacker, defender, 1, "TEST");
            War war = world.Wars.Last();
            Assert.DoesNotContain(world.Settlements,
                s => s.PolityId == defender.Id && s.OccupiedByPolityId.HasValue);
            war.WarScore = 72;
            attacker.WarExhaustion = 55;
            defender.WarExhaustion = 70;
            svc.CheckPeace(world, war, 2, attacker, defender);

            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(PolityStatus.Active, defender.Status);
            Assert.Null(defender.OverlordPolityId);
            Assert.DoesNotContain(world.Events, e => e.EventType == "VASSALIZED");
        }

        [Fact]
        public void Coup_SplitsState_AndCapitalsFollowSettlementScore_NotOriginalCapital()
        {
            for (int attempt = 0; attempt < 30; attempt++)
            {
                var world = Engine.NewWorld("v112-coup-" + attempt);
                world.PoliticsEnabled = true;
                var svc = new PoliticsYearService(Engine.Config);
                foreach (var polity in world.Polities.OrderBy(p => p.Id))
                {
                    var members = world.Settlements.Where(s => s.PolityId == polity.Id
                        && s.Status == SettlementStatus.Active).OrderBy(s => s.Id).ToList();
                    if (members.Count < 4) continue;
                    int origCapitalId = polity.CapitalSettlementId;
                    int origCulture = polity.StateCultureId;
                    int coupCulture = world.Cultures.Select(c => c.Id).FirstOrDefault(id => id != origCulture);
                    if (coupCulture == 0) continue;
                    Settlement target = null;
                    foreach (var cand in members.Where(s => s.Id != origCapitalId))
                    {
                        List<int> remain = members.Where(s => s.Id != cand.Id).Select(s => s.Id).ToList();
                        if (remain.Count >= 1 && Connected(world, remain)) { target = cand; break; }
                    }
                    if (target == null) continue;
                    foreach (var s in members)
                    {
                        s.CultureId = origCulture;
                        s.LanguageIdentity = 60;
                        s.PoliticalLoyalty = 60;
                    }
                    target.CultureId = coupCulture;
                    int before = world.Polities.Count;
                    polity.Legitimacy = 4;
                    polity.IsAtWar = true;
                    svc.UpdateSettlements(world, 1);
                    svc.UpdateSettlements(world, 2);
                    svc.UpdateSettlements(world, 3);
                    svc.UpdateSettlements(world, 4);
                    for (int yr = 5; yr <= 9; yr++) svc.UpdateSettlements(world, yr);
                    Assert.Equal(before, world.Polities.Count);
                    svc.UpdateSettlements(world, 10);

                    Assert.Equal(before + 1, world.Polities.Count);
                    Polity newPolity = world.Polities.OrderBy(p => p.Id).Last();
                    Assert.Equal(coupCulture, newPolity.StateCultureId);
                    Assert.Equal(target.Id, newPolity.CapitalSettlementId);
                    Assert.Equal(origCapitalId, polity.CapitalSettlementId);
                    Assert.NotEqual(origCapitalId, newPolity.CapitalSettlementId);
                    Assert.Contains(world.Events, e => e.EventType == "COUP" && e.PolityId == polity.Id);
                    return;
                }
            }
            Assert.True(false, "未找到可用于政变分裂的 4+ 聚落政权");
        }

        private static List<List<int>> ComponentsOf(WorldState world, List<int> ids)
        {
            var set = new HashSet<int>(ids);
            var seen = new HashSet<int>();
            var comps = new List<List<int>>();
            foreach (int start in ids)
            {
                if (seen.Contains(start)) continue;
                var comp = new List<int>();
                var q = new Queue<int>();
                q.Enqueue(start); seen.Add(start);
                while (q.Count > 0)
                {
                    int cur = q.Dequeue(); comp.Add(cur);
                    foreach (var r in world.Routes)
                    {
                        int other = r.FromSettlementId == cur ? r.ToSettlementId
                            : r.ToSettlementId == cur ? r.FromSettlementId : 0;
                        if (other != 0 && set.Contains(other) && seen.Add(other)) q.Enqueue(other);
                    }
                }
                comps.Add(comp);
            }
            return comps;
        }

        [Fact]
        public void Peace_LowScore_WhitePeaceReturnsOccupiedAndSignsClause()
        {
            var world = Engine.NewWorld("v112-peace-low");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity attacker = world.Polities.OrderBy(p => p.Id).First();
            Polity defender = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            Settlement target = world.Settlements.First(s => s.PolityId == defender.Id);
            svc.DeclareWar(world, attacker, defender, 1, "TEST");
            War war = world.Wars.Last();
            target.OccupiedByPolityId = attacker.Id;
            target.OccupiedSinceYear = 1;
            war.WarScore = 10;
            attacker.WarExhaustion = 72; // 领先方自身求和 → 按 <30 档成交
            defender.WarExhaustion = 30;

            svc.CheckPeace(world, war, 2, attacker, defender);

            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(defender.Id, target.PolityId);
            Assert.Null(target.OccupiedByPolityId);
            Assert.DoesNotContain(world.Events, e => e.EventType == "SETTLEMENT_CEDED");
            Assert.Contains(world.Events, e => e.EventType == "PEACE_TERMS_SIGNED");
            Assert.Contains(world.Treaties, t => t.Type == TreatyType.PeaceClause && t.Active);
        }

        [Fact]
        public void Peace_FullOccupation_AnnexesDirectly()
        {
            var world = Engine.NewWorld("v112-peace-annex");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity attacker = world.Polities.OrderBy(p => p.Id).First();
            Polity defender = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            svc.DeclareWar(world, attacker, defender, 1, "TEST");
            War war = world.Wars.Last();
            var members = world.Settlements.Where(s => s.PolityId == defender.Id).OrderBy(s => s.Id).ToList();
            foreach (var s in members)
            {
                s.OccupiedByPolityId = attacker.Id;
                s.OccupiedSinceYear = 1;
            }
            war.WarScore = 80;
            attacker.WarExhaustion = 20;
            defender.WarExhaustion = 70;
            int activeBefore = world.Polities.Count(p => p.Status == PolityStatus.Active);

            svc.CheckPeace(world, war, 2, attacker, defender);

            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(PolityStatus.Historical, defender.Status);
            Assert.Contains(world.Events, e => e.EventType == "POLITY_ANNEXED");
            Assert.DoesNotContain(world.Events, e => e.EventType == "VASSALIZED");
            Assert.DoesNotContain(world.AIDecisionLogs, l => l.StageCode == "PEACE_ANNEX");
            Assert.Equal(activeBefore - 1, world.Polities.Count(p => p.Status == PolityStatus.Active));
            Assert.DoesNotContain(world.Settlements, s => s.PolityId == defender.Id);
        }

        [Fact]
        public void Peace_Tier80_CapitalOccupied_VassalizesCedesOccupiedAndRelocatesCapital()
        {
            for (int attempt = 0; attempt < 30; attempt++)
            {
                var world = Engine.NewWorld("v112-peace-80-" + attempt);
                world.PoliticsEnabled = true;
                var svc = new PoliticsYearService(Engine.Config);
                foreach (var attacker in world.Polities.OrderBy(p => p.Id))
                {
                    foreach (var defender in world.Polities.OrderBy(p => p.Id).Where(p => p.Id != attacker.Id))
                    {
                        var members = world.Settlements.Where(s => s.PolityId == defender.Id).OrderBy(s => s.Id).ToList();
                        if (members.Count < 2) continue;
                        Settlement cap = members.First(s => s.Id == defender.CapitalSettlementId);
                        svc.DeclareWar(world, attacker, defender, 1, "TEST");
                        War war = world.Wars.Last();
                        cap.OccupiedByPolityId = attacker.Id;
                        cap.OccupiedSinceYear = 1;
                        war.WarScore = 80;
                        attacker.WarExhaustion = 20;
                        defender.WarExhaustion = 70;
                        int origCapital = cap.Id;

                        svc.CheckPeace(world, war, 2, attacker, defender);
                        if (war.State != WarState.EndedByPeace) continue;

                        Assert.Equal(attacker.Id, cap.PolityId);
                        Assert.Equal(PolityStatus.Active, defender.Status);
                        Assert.Equal(attacker.Id, defender.OverlordPolityId);
                        Assert.NotEqual(origCapital, defender.CapitalSettlementId);
                        Assert.Equal(defender.Id,
                            world.Settlements.First(s => s.Id == defender.CapitalSettlementId).PolityId);
                        Assert.Contains(world.Events, e => e.EventType == "VASSALIZED" && e.PolityId == attacker.Id);
                        Assert.DoesNotContain(world.Events, e => e.EventType == "POLITY_ANNEXED");
                        return;
                    }
                }
            }
            Assert.True(false, "未找到可用于 80 档附庸化的政权对");
        }

        [Fact]
        public void Peace_Tier45_OccupiedCuttingLoser_TransfersCutOffBlockToo()
        {
            for (int attempt = 0; attempt < 40; attempt++)
            {
                var world = Engine.NewWorld("v112-peace-cut-" + attempt);
                world.PoliticsEnabled = true;
                foreach (var attacker in world.Polities.OrderBy(p => p.Id))
                {
                    foreach (var defender in world.Polities.OrderBy(p => p.Id).Where(p => p.Id != attacker.Id))
                    {
                        var members = world.Settlements.Where(s => s.PolityId == defender.Id).OrderBy(s => s.Id).ToList();
                        if (members.Count < 3) continue;
                        Settlement cut = null;
                        foreach (var m in members)
                        {
                            bool adj = world.Routes.Any(r =>
                                (r.FromSettlementId == m.Id && IsOwned(world, r.ToSettlementId, attacker.Id))
                                || (r.ToSettlementId == m.Id && IsOwned(world, r.FromSettlementId, attacker.Id)));
                            if (!adj) continue;
                            var remain = members.Where(x => x.Id != m.Id).Select(x => x.Id).ToList();
                            if (ComponentsOf(world, remain).Count > 1) { cut = m; break; }
                        }
                        if (cut == null) continue;

                        var svc = new PoliticsYearService(Engine.Config);
                        svc.DeclareWar(world, attacker, defender, 1, "TEST");
                        War war = world.Wars.Last();
                        cut.OccupiedByPolityId = attacker.Id;
                        cut.OccupiedSinceYear = 1;
                        war.WarScore = 45;
                        attacker.WarExhaustion = 55;
                        defender.WarExhaustion = 70;
                        int membersBefore = members.Count;

                        svc.CheckPeace(world, war, 2, attacker, defender);

                        var defendersAfter = world.Settlements
                            .Where(s => s.PolityId == defender.Id && s.Status == SettlementStatus.Active)
                            .Select(s => s.Id).ToList();
                        Assert.Equal(PolityStatus.Active, defender.Status);
                        Assert.Equal(attacker.Id, cut.PolityId);
                        Assert.True(world.Settlements.Count(s => s.PolityId == attacker.Id
                            && members.Any(m => m.Id == s.Id)) > 1, "被切断的碎块应一并归胜方");
                        Assert.True(defendersAfter.Count < membersBefore);
                        Assert.True(Connected(world, defendersAfter));
                        return;
                    }
                }
            }
            Assert.True(false, "未找到被占领地切断的种子/政权对");
        }

        [Fact]
        public void OccupiedOriginalCapital_KeepsLegalCapital_AndSetsTemporarySeat()
        {
            var world = Engine.NewWorld("v112-tempcap");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity attacker = world.Polities.OrderBy(p => p.Id).First();
            Polity defender = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            var members = world.Settlements.Where(s => s.PolityId == defender.Id).OrderBy(s => s.Id).ToList();
            Settlement original = members.First(s => s.Id == defender.CapitalSettlementId);
            svc.DeclareWar(world, attacker, defender, 1, "TEST");
            original.OccupiedByPolityId = attacker.Id;
            original.OccupiedSinceYear = 1;
            svc.UpdateSettlements(world, 2);

            Assert.Equal(original.Id, defender.CapitalSettlementId); // 法理原都不变
            Assert.True(defender.TemporaryCapitalSettlementId.HasValue);
            int tempId = defender.TemporaryCapitalSettlementId.Value;
            Assert.NotEqual(original.Id, tempId);
            Assert.Equal(defender.Id, world.Settlements.First(s => s.Id == tempId).PolityId);
            Assert.Equal(tempId, PoliticsYearService.EffectiveCapitalId(world, defender));
            Assert.Contains(world.Events, e => e.EventType == "TEMPORARY_CAPITAL_SET" && e.PolityId == defender.Id);

            // 原都恢复后撤销临时首都
            original.OccupiedByPolityId = null;
            original.OccupiedSinceYear = null;
            svc.UpdateSettlements(world, 3);
            Assert.False(defender.TemporaryCapitalSettlementId.HasValue);
            Assert.Equal(original.Id, PoliticsYearService.EffectiveCapitalId(world, defender));
        }

        [Fact]
        public void CapitalAutonomy_CapitalZero_OccupiedOne_TempZero_AndNotChangedByReviews()
        {
            var world = Engine.NewWorld("v112-capital-autonomy");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity attacker = world.Polities.OrderBy(p => p.Id).First();
            Polity defender = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            var members = world.Settlements.Where(s => s.PolityId == defender.Id).OrderBy(s => s.Id).ToList();
            Settlement capital = members.First(s => s.Id == defender.CapitalSettlementId);

            // 初始：首都 0，其余 1
            Assert.Equal(0, capital.AutonomyLevel);
            Assert.All(members.Where(s => s.Id != capital.Id), s => Assert.Equal(1, s.AutonomyLevel));

            // 被占领：首都降为 1，并设临时首都（临时首都为 0）
            svc.DeclareWar(world, attacker, defender, 1, "TEST");
            capital.OccupiedByPolityId = attacker.Id;
            capital.OccupiedSinceYear = 1;
            svc.UpdateSettlements(world, 2);
            Assert.Equal(1, capital.AutonomyLevel);
            Assert.True(defender.TemporaryCapitalSettlementId.HasValue);
            Settlement temp = world.Settlements.First(s => s.Id == defender.TemporaryCapitalSettlementId.Value);
            Assert.Equal(0, temp.AutonomyLevel);

            // 原都光复：原都回到 0，撤销临时首都后其回到 1
            capital.OccupiedByPolityId = null;
            capital.OccupiedSinceYear = null;
            svc.UpdateSettlements(world, 3);
            Assert.Equal(0, capital.AutonomyLevel);
            Assert.False(defender.TemporaryCapitalSettlementId.HasValue);
            Assert.Equal(1, world.Settlements.First(s => s.Id == temp.Id).AutonomyLevel);

            // 自治复核即使把首都满足安抚条件，也不能改变首都的 0 级
            defender.Legitimacy = 50;
            defender.LastGovernanceReviewYear = -100;
            capital.PoliticalLoyalty = 10;
            capital.LanguageIdentity = 80;
            capital.AutonomyBufferUntilYear = 0;
            svc.RunAutonomyReviews(world, 4);
            Assert.Equal(0, capital.AutonomyLevel);

            // 和约割让首都：败方迁都，新首都 0；被割让的原都归胜方后为普通 1 级
            svc.CedeSettlement(world, capital, attacker, 5);
            Assert.NotEqual(capital.Id, defender.CapitalSettlementId);
            Assert.Equal(0, world.Settlements.First(s => s.Id == defender.CapitalSettlementId).AutonomyLevel);
            Assert.Equal(1, capital.AutonomyLevel);
        }

        [Fact]
        public void Coup_HomogeneousLowLegitimacy_DoesNotCoupOrReset()
        {
            var world = Engine.NewWorld("v112-coup-homo");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id)
                .First(p => world.Settlements.Count(s => s.PolityId == p.Id) >= 4);
            foreach (var s in world.Settlements.Where(s => s.PolityId == polity.Id))
            {
                s.CultureId = polity.StateCultureId;
                s.LanguageIdentity = 60;
                s.PoliticalLoyalty = 60;
            }
            int before = world.Polities.Count;
            polity.Legitimacy = 4;
            polity.IsAtWar = true;
            svc.UpdateSettlements(world, 1);
            svc.UpdateSettlements(world, 2);
            svc.UpdateSettlements(world, 3);
            svc.UpdateSettlements(world, 4);
            for (int yr = 5; yr <= 10; yr++) svc.UpdateSettlements(world, yr);

            Assert.Equal(before, world.Polities.Count);
            Assert.DoesNotContain(world.Events, e => e.EventType == "COUP" && e.PolityId == polity.Id);
            Assert.True(polity.Legitimacy < 50.0);
        }
    }
}
