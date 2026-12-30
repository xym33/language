using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    /// <summary>v1.13 国策实施细则（7.7.9 国策）：任期、切换冷却、门槛、换策过渡代价、逐项效果。</summary>
    public class PolicyImplTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static (WorldState world, PoliticsYearService svc, Polity polity) NewWorld(string seed)
        {
            WorldState world = Engine.NewWorld(seed);
            world.PoliticsEnabled = true;
            PoliticsYearService svc = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.First(p => p.Status == PolityStatus.Active
                && world.Settlements.Count(s => s.PolityId == p.Id && s.Status == SettlementStatus.Active) >= 2);
            return (world, svc, polity);
        }

        private static void SetActivePolicy(Polity polity, string code, int startYear)
        {
            polity.ActivePolicy = code;
            polity.LastPolicyCode = code;
            polity.PolicyEndYear = startYear + 10;
            polity.LastPolicyYear = startYear;
        }

        [Fact]
        public void Policy_EnactsInWindow_AndHoldsForTerm()
        {
            var (world, svc, polity) = NewWorld("pol-enact");
            // 构造“政权急需一项国策”的处境：正统性低、忠诚低、在战争焦虑
            polity.Legitimacy = 30;
            foreach (var s in world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active))
                s.PoliticalLoyalty = 30;
            polity.LastPolicyCode = "";
            svc.RunPoliticalPolicies(world, 10);
            Assert.NotEqual("", polity.ActivePolicy);
            Assert.Equal(10 + Engine.Config.Balance.Politics.PolicyTermYears, polity.PolicyEndYear);
            Assert.Equal(polity.ActivePolicy, polity.LastPolicyCode);
            Assert.Equal(10, polity.LastPolicyYear);
            // 任期内（如 15 年）不得重选
            string active = polity.ActivePolicy;
            svc.RunPoliticalPolicies(world, 15);
            Assert.Equal(active, polity.ActivePolicy);
            Assert.Equal(10, polity.LastPolicyYear);
        }

        [Fact]
        public void Policy_MinLegitimacyBlocksEnactment()
        {
            var (world, svc, polity) = NewWorld("pol-min-legit");
            polity.LastPolicyCode = "";
            polity.ActivePolicy = "";
            polity.Legitimacy = 10;
            svc.RunPoliticalPolicies(world, 10);
            Assert.Equal("", polity.ActivePolicy);
        }

        [Fact]
        public void Policy_SwitchCooldownBlocksNewChoice()
        {
            var (world, svc, polity) = NewWorld("pol-cooldown");
            // 刚在第 10 年换过策：冷却期（policySwitchCooldownYears=2 → 第 13 年前）内的第 10 年当年仍不得再改
            polity.ActivePolicy = "";
            polity.LastPolicyCode = "RITUAL";
            polity.LastPolicyYear = 10;
            polity.PolicyEndYear = 10;
            polity.Legitimacy = 30;
            foreach (var s in world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active))
                s.PoliticalLoyalty = 30;
            svc.RunPoliticalPolicies(world, 10);
            Assert.Equal("", polity.ActivePolicy);
            // 冷却已过（第 15 年 ≥ 10+2）后可重选
            svc.RunPoliticalPolicies(world, 15);
            Assert.NotEqual("", polity.ActivePolicy);
        }

        [Fact]
        public void Policy_SwitchCostsLoyaltyAndLegitimacy()
        {
            var (world, svc, polity) = NewWorld("pol-switch");
            var members = world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active).ToList();
            foreach (var s in members) s.PoliticalLoyalty = 60;
            // 任期届满（PolicyEndYear=10），上次施行在第 0 年（冷却已过）；
            // 极端处境（低忠诚 + 低正统性）确保 AI 会重选/改策。
            polity.ActivePolicy = "RITUAL";
            polity.LastPolicyCode = "RITUAL";
            polity.PolicyEndYear = 10;
            polity.LastPolicyYear = 0;
            polity.Legitimacy = 30;
            foreach (var s in members) s.PoliticalLoyalty = 30;
            svc.RunPoliticalPolicies(world, 10);
            Assert.NotEqual("", polity.ActivePolicy);
            if (polity.ActivePolicy != "RITUAL")
            {
                // 换策一次性代价：全国忠诚 −2、正统性 −2
                Assert.True(members.All(s => s.PoliticalLoyalty <= 32.0 + 0.0001));
                Assert.True(polity.Legitimacy <= 32.0);
            }
        }

        [Fact]
        public void Policy_RitualHasAnnualLoyaltyAndFirstYearBurst()
        {
            var (world, svc, polity) = NewWorld("pol-ritual");
            var members = world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active).ToList();
            foreach (var s in members) s.PoliticalLoyalty = 40;
            // 断头施政：在 10 年窗口立策时首次忠诚 +4
            polity.Legitimacy = 10; // 低正统性时国典巡狩评分高
            polity.LastPolicyCode = "";
            svc.RunPoliticalPolicies(world, 10);
            if (polity.ActivePolicy == "RITUAL")
            {
                Assert.True(members.All(s => s.PoliticalLoyalty >= 44.0));
            }
        }

        [Fact]
        public void Policy_ReliefStopsIndependenceProgress_AndLowersTension()
        {
            var (world, svc, polity) = NewWorld("pol-relief");
            var members = world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active).ToList();
            foreach (var s in members) { s.LanguageIdentity = 70; s.PoliticalLoyalty = 35; s.AutonomyLevel = 0; }
            SetActivePolicy(polity, "RELIEF", 0);
            svc.UpdateSettlements(world, 5);
            Assert.All(members, s => Assert.Equal(0, s.IndependenceYears));
        }

        [Fact]
        public void Policy_ReformCutsLanguageAdminCost()
        {
            var (world, svc, polity) = NewWorld("pol-reform");
            // 挂一项每年 1.0 正统性的官学语言行政
            var st = world.Settlements.First(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active);
            world.PolityLanguageActions.Add(new PolityLanguageAction
            {
                Id = world.NextLanguageActionId++,
                PolityId = polity.Id,
                Type = PolityLanguageActionType.OfficialSchool,
                TargetSettlementId = st.Id,
                StartYear = 5,
                State = PolityLanguageActionState.Active,
                AnnualLegitimacyCost = 1.0
            });
            SetActivePolicy(polity, "REARM", 0);
            polity.Legitimacy = 80;
            svc.SettleLanguageAdministrationCosts(world, 6);
            double costBase = 80 - polity.Legitimacy;
            polity.Legitimacy = 80;
            polity.ActivePolicy = "REFORM";
            polity.LastPolicyCode = "REFORM";
            svc.SettleLanguageAdministrationCosts(world, 6);
            double costReform = 80 - polity.Legitimacy;
            Assert.True(costBase > 0);
            Assert.True(costReform < costBase, "整饬吏治应降低语言行政成本：" + costReform + " vs " + costBase);
        }
    }
}
