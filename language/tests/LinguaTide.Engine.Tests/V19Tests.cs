using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    /// <summary>
    /// v1.9 规则测试：时间轴 60/150/240（300 年主验收）、战时海路封锁、
    /// 正统性恢复与政变 3 年、疲惫惩罚落地、忠诚压低（独立第一步）、
    /// 同化（向本地主文化）与官方推广逆转。
    /// </summary>
    public class V19Tests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static PoliticsYearService Service()
        {
            return new PoliticsYearService(Engine.Config, new ArgmaxDecisionPolicy());
        }

        private static WorldState FindWorld(string prefix, int minPolities, int maxSettlementsOfFirst = 99)
        {
            for (int i = 1; i <= 120; i++)
            {
                var candidate = Engine.NewWorld(prefix + "-" + i);
                if (candidate.Polities.Count < minPolities) continue;
                Polity first = candidate.Polities.OrderBy(p => p.Id).First();
                if (candidate.Settlements.Count(p => p.PolityId == first.Id) > maxSettlementsOfFirst) continue;
                return candidate;
            }
            return null;
        }

        // ---------- 时间轴 ----------

        [Fact]
        public void Timeline_EraAndCapacityTrend_AnchorsAt60_150_240_AndStopsAt240()
        {
            Assert.Equal(Era.Oral, Timeline.EraAt(59));
            Assert.Equal(Era.Script, Timeline.EraAt(60));
            Assert.Equal(Era.Script, Timeline.EraAt(149));
            Assert.Equal(Era.Print, Timeline.EraAt(150));
            Assert.Equal(Era.Print, Timeline.EraAt(239));
            Assert.Equal(Era.Broadcast, Timeline.EraAt(240));
            Assert.Equal(Era.Broadcast, Timeline.EraAt(300));

            Assert.Equal(1.00, Timeline.CapacityTrend(0), 9);
            Assert.Equal(1.10, Timeline.CapacityTrend(60), 9);
            Assert.Equal(1.20, Timeline.CapacityTrend(150), 9);
            Assert.Equal(1.30, Timeline.CapacityTrend(240), 9);
            Assert.Equal(1.30, Timeline.CapacityTrend(300), 9);
            Assert.Equal(1.30, Timeline.CapacityTrend(500), 9);
        }

        [Fact]
        public void Population_KEff_UsesCapacityTrend_At300()
        {
            WorldState world = null;
            Settlement s = null;
            for (int i = 1; i <= 80 && s == null; i++)
            {
                var w = Engine.NewWorld("v19-keff-" + i);
                // v1.10：首都有承载力加成，K_eff 基础公式测试需选非首都聚落。
                s = w.Settlements.FirstOrDefault(x => x.Status == SettlementStatus.Active
                    && !w.Polities.Any(p => p.CapitalSettlementId == x.Id));
                if (s != null) world = w;
            }
            Assert.NotNull(world);
            Assert.NotNull(s);
            s.Terrain = TerrainCode.Plain; // K_base = 270
            foreach (var r in world.Routes.Where(r => r.FromSettlementId == s.Id || r.ToSettlementId == s.Id))
                r.InfraBonus = 0;
            foreach (var rel in world.PolityRelations) { rel.TradeAgreement = false; }
            var population = new PopulationService(Engine.Config, new LanguageEngine(Engine.Config));
            // 300 年：270 × 1.30 = 351（互市/基建均无）
            Assert.Equal(270 * 1.30, population.ComputeKEff(world, s, 300), 6);
            // 60 年：270 × 1.10 = 297
            Assert.Equal(270 * 1.10, population.ComputeKEff(world, s, 60), 6);
        }

        // ---------- 封锁 ----------

        [Fact]
        public void Blockade_CoastalWarRoute_BlocksBothPorts_AndEndsWithPeace()
        {
            var world = FindWorld("v19-blockade", 2);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity a = world.Polities.OrderBy(p => p.Id).First();
            Polity b = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            Settlement sa = world.Settlements.First(s => s.PolityId == a.Id && s.Status == SettlementStatus.Active);
            Settlement sb = world.Settlements.First(s => s.PolityId == b.Id && s.Status == SettlementStatus.Active);
            sa.Terrain = TerrainCode.Coast;
            sb.Terrain = TerrainCode.Island;
            Route route = world.Routes.First();
            route.FromSettlementId = sa.Id;
            route.ToSettlementId = sb.Id;
            route.DisabledUntilYear = null;

            svc.DeclareWar(world, a, b, 1, "TEST");
            War war = world.Wars.Last();
            svc.UpdateBlockades(world, 2);

            Assert.True(sa.IsBlockaded);
            Assert.True(sb.IsBlockaded);
            Assert.Contains(world.Events, e => e.EventType == "BLOCKADE_START" && e.SettlementId == sa.Id);
            Assert.Contains(world.Events, e => e.EventType == "BLOCKADE_START" && e.SettlementId == sb.Id);

            war.State = WarState.EndedByPeace;
            svc.UpdateBlockades(world, 3);
            Assert.False(sa.IsBlockaded);
            Assert.False(sb.IsBlockaded);
            Assert.Contains(world.Events, e => e.EventType == "BLOCKADE_END" && e.SettlementId == sa.Id);
        }

        [Fact]
        public void Blockade_RequiresBothEndpointsCoastal_PlainEnemyPortDoesNotBlock()
        {
            var world = FindWorld("v19-blockade-plain", 2);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity a = world.Polities.OrderBy(p => p.Id).First();
            Polity b = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            Settlement sa = world.Settlements.First(s => s.PolityId == a.Id && s.Status == SettlementStatus.Active);
            Settlement sb = world.Settlements.First(s => s.PolityId == b.Id && s.Status == SettlementStatus.Active);
            // 全部改为内陆，只有 sa 是海岸、敌方端点 sb 是平原（不是港口）
            foreach (var s in world.Settlements) s.Terrain = TerrainCode.Plain;
            sa.Terrain = TerrainCode.Coast;
            Route route = world.Routes.First();
            route.FromSettlementId = sa.Id;
            route.ToSettlementId = sb.Id;
            route.DisabledUntilYear = null;

            svc.DeclareWar(world, a, b, 1, "TEST");
            svc.UpdateBlockades(world, 2);

            Assert.False(sa.IsBlockaded);
            Assert.False(sb.IsBlockaded);
            Assert.DoesNotContain(world.Events, e => e.EventType == "BLOCKADE_START");
        }

        // ---------- 正统性恢复 / 政变 3 年 ----------

        [Fact]
        public void Legitimacy_RecoversInPeace_CappedAt70_AndWarBlocksRecovery()
        {
            var world = FindWorld("v19-legit", 2, 4);
            Assert.NotNull(world);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity p = world.Polities.OrderBy(x => x.Id).First();
            foreach (var st in world.Settlements.Where(x => x.PolityId == p.Id))
            {
                st.LowLinguisticYears = 0;
                st.LinguisticIntegration = 1.0;
            }
            p.Legitimacy = 30;
            svc.UpdateSettlements(world, 1);
            Assert.Equal(31.0, p.Legitimacy, 9);

            // 上限 70
            p.Legitimacy = 69.5;
            svc.UpdateSettlements(world, 2);
            Assert.Equal(70.0, p.Legitimacy, 9);

            // 战时停止恢复
            Polity other = world.Polities.OrderBy(x => x.Id).Skip(1).First();
            svc.DeclareWar(world, p, other, 3, "TEST");
            p.Legitimacy = 30;
            svc.UpdateSettlements(world, 3);
            Assert.Equal(30.0, p.Legitimacy, 9);
        }

        [Fact]
        public void Exhaustion_High_ReducesLegitimacyAndLoyalty()
        {
            var world = FindWorld("v19-exhaust", 2, 4);
            Assert.NotNull(world);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity p = world.Polities.OrderBy(x => x.Id).First();
            foreach (var st in world.Settlements.Where(x => x.PolityId == p.Id))
            {
                st.LowLinguisticYears = 0;
                st.LinguisticIntegration = 1.0;
            }
            foreach (var s in world.Settlements.Where(x => x.PolityId == p.Id)) s.PoliticalLoyalty = 60;
            p.IsAtWar = true;             // 战时无恢复
            p.WarExhaustion = 70;         // ≥70：正统性 −1/年；未占领聚落忠诚 −0.1/年
            p.Legitimacy = 60;

            svc.UpdateSettlements(world, 1);
            Assert.Equal(59.0, p.Legitimacy, 9);
            svc.UpdateCulture(world, 1);
            Settlement s0 = world.Settlements.First(x => x.PolityId == p.Id);
            // 战时 −0.2、疲惫 −0.1 → 60 − 0.3 = 59.7（忠诚 59.7 ≥40 不再触发低正统性惩罚）
            Assert.Equal(59.7, s0.PoliticalLoyalty, 6);
        }

        // ---------- 忠诚压低（独立第一步） ----------

        [Fact]
        public void Loyalty_LowLegitimacy_War_AndOccupation_ReduceFaster()
        {
            var world = FindWorld("v19-loyalty", 2);
            Assert.NotNull(world);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity p = world.Polities.OrderBy(x => x.Id).First();
            Settlement s = world.Settlements.First(x => x.PolityId == p.Id && x.AutonomyLevel <= 1);

            // 低正统性 <25：−0.4，和平恢复 +0.2 → 净 −0.2
            p.Legitimacy = 20;
            p.IsAtWar = false;
            s.PoliticalLoyalty = 60;
            svc.UpdateCulture(world, 1);
            Assert.Equal(59.8, s.PoliticalLoyalty, 6);

            // 低正统性 <40（−0.2）+ 战时（−0.2）= −0.4
            p.Legitimacy = 30;
            p.IsAtWar = true;
            s.PoliticalLoyalty = 60;
            svc.UpdateCulture(world, 2);
            Assert.Equal(59.6, s.PoliticalLoyalty, 6);

            // 被占领（−0.3）+ 低正统性 <25（−0.4）→ −0.7，且不领自治/和平恢复
            Polity other = world.Polities.OrderBy(x => x.Id).Skip(1).First();
            s.OccupiedByPolityId = other.Id;
            s.AutonomyLevel = 2;
            p.Legitimacy = 20;
            p.IsAtWar = true;
            s.PoliticalLoyalty = 60;
            svc.UpdateCulture(world, 3);
            Assert.Equal(59.3, s.PoliticalLoyalty, 6);
        }

        // ---------- 同化方向与官方逆转 ----------

        private static void SetTwoCultures(Settlement s, int primary, double primaryAffinity,
            int other, double otherAffinity)
        {
            s.CultureId = primary;
            s.CulturalAffinities = new Dictionary<int, double>();
            s.CulturalAffinities[primary] = primaryAffinity;
            s.CulturalAffinities[other] = otherAffinity;
            s.MixedCulture = false;
        }

        [Fact]
        public void Assimilation_LocalDirection_AbsorbsMinorityIntoPrimary_PrimaryNeverFlips()
        {
            var world = FindWorld("v19-assim-local", 2);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity p = world.Polities.OrderBy(x => x.Id).First();
            Settlement s = world.Settlements.First(x => x.PolityId == p.Id);
            int local = p.StateCultureId;
            int foreign = world.Cultures.Select(c => c.Id).First(id => id != local);
            p.CulturalPolicy = CulturalPolicy.Neutral;
            SetTwoCultures(s, local, 80, foreign, 20);

            svc.UpdateCulture(world, 1);
            Assert.Equal(local, s.CultureId);
            Assert.True(s.CulturalAffinities[local] > 80.2, "本地主文化应吸收少数文化");
            Assert.True(s.CulturalAffinities[foreign] < 19.8, "少数文化亲和度应下降");

            // 继续演化 100 年：外来文化被吸收殆尽，主文化不变
            for (int y = 2; y <= 101; y++) svc.UpdateCulture(world, y);
            Assert.Equal(local, s.CultureId);
            Assert.True(s.CulturalAffinities[foreign] < 0.01);
        }

        [Fact]
        public void OfficialPromotion_WithPolicyAndActions_ReversesShare_AndFlipsPrimary()
        {
            var world = FindWorld("v19-assim-official", 2);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity p = world.Polities.OrderBy(x => x.Id).First();
            Settlement s = world.Settlements.First(x => x.PolityId == p.Id && x.AutonomyLevel <= 1);
            int official = world.Cultures.Select(c => c.Id).First(id => id != s.CultureId);
            int local = s.CultureId;
            p.StateCultureId = official;
            p.CulturalPolicy = CulturalPolicy.Assimilate;
            p.Legitimacy = 80;
            SetTwoCultures(s, local, 55, official, 45);
            // 官方传播能力：官学 + 正字法 + 官方电台（全部 Active）
            world.PolityLanguageActions.Add(new PolityLanguageAction
            {
                Id = 9001, PolityId = p.Id, Type = PolityLanguageActionType.OfficialSchool,
                TargetSettlementId = s.Id, State = PolityLanguageActionState.Active, StartYear = 0
            });
            world.PolityLanguageActions.Add(new PolityLanguageAction
            {
                Id = 9002, PolityId = p.Id, Type = PolityLanguageActionType.Orthography,
                State = PolityLanguageActionState.Active, StartYear = 0
            });
            world.PolityLanguageActions.Add(new PolityLanguageAction
            {
                Id = 9003, PolityId = p.Id, Type = PolityLanguageActionType.StateMedia,
                State = PolityLanguageActionState.Active, StartYear = 0
            });

            double initialOfficial = s.CulturalAffinities[official];
            for (int y = 1; y <= 180; y++) svc.UpdateCulture(world, y);

            // 官方文化占比增加并最终翻转主文化（事件为官方推广型 CULTURE_SHIFT）
            Assert.Equal(official, s.CultureId);
            Assert.True(s.CulturalAffinities[official] > initialOfficial + 20);
            Assert.Contains(world.Events, e => e.EventType == "CULTURE_SHIFT" && e.SettlementId == s.Id
                && e.Description != null && e.Description.Contains("官方推广"));
        }

        [Fact]
        public void OfficialPromotion_WithoutPolicyOrActions_DoesNotReverse()
        {
            var world = FindWorld("v19-assim-norev", 2);
            world.PoliticsEnabled = true;
            var svc = Service();
            Polity p = world.Polities.OrderBy(x => x.Id).First();
            Settlement s = world.Settlements.First(x => x.PolityId == p.Id && x.AutonomyLevel <= 1);
            int official = world.Cultures.Select(c => c.Id).First(id => id != s.CultureId);
            int local = s.CultureId;
            p.StateCultureId = official;
            p.CulturalPolicy = CulturalPolicy.Neutral;
            SetTwoCultures(s, local, 55, official, 45);

            for (int y = 1; y <= 60; y++) svc.UpdateCulture(world, y);

            // 不投入官方推广：外来官方文化被本地吸收，主文化不变、官方占比下降
            Assert.Equal(local, s.CultureId);
            Assert.True(s.CulturalAffinities[official] < 45);
            Assert.DoesNotContain(world.Events, e => e.EventType == "CULTURE_SHIFT" && e.SettlementId == s.Id);
        }
    }
}
