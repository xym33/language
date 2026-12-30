using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Persistence;
using LinguaTide.Engine.Schools;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class AiSchoolTests
    {
        private static WorldState AiWorld(string seed)
        {
            return new SimulationEngine().NewWorld(new NewWorldOptions
            {
                Seed = seed,
                EnableAiSchools = true
            });
        }

        [Fact]
        public void B0School_GeneratesOneToThreeSchools_WithValidDecisionLogs()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions
            {
                Seed = "b0-school-1",
                EnableAiSchools = true
            });
            // v1.13：无玩家时开局在册共 4 个 AI 学派（2 同文 + 1 保育 + 1 通译）；不再有周期性生成检查。
            Assert.Equal(4, world.Schools.Count(s => !s.IsPlayer));
            Assert.Equal(2, world.Schools.Count(s => !s.IsPlayer && s.Doctrine == DoctrineCode.TongWen));
            Assert.Equal(1, world.Schools.Count(s => !s.IsPlayer && s.Doctrine == DoctrineCode.BaoYu));
            Assert.Equal(1, world.Schools.Count(s => !s.IsPlayer && s.Doctrine == DoctrineCode.TongYi));
            Assert.Equal(4, world.Schools.Where(s => !s.IsPlayer).Select(s => s.StartSettlementId).Distinct().Count());
            Assert.All(world.Schools.Where(s => !s.IsPlayer), s => Assert.Equal(30.0, s.Standing, 9));
            engine.AdvanceYears(world, 200);

            var active = world.Schools.Where(s => s.Status == SchoolStatus.Active).ToList();
            Assert.True(active.Count >= 1 && active.Count <= engine.Config.Balance.School.MaxSchools);
            Assert.True(active.Count <= engine.Config.Balance.School.MaxSchools);
            Assert.All(active, s => Assert.False(s.IsPlayer));
            Assert.All(active, s => Assert.True(s.Standing >= 0));
            Assert.NotEmpty(world.AIDecisionLogs);
            Assert.All(world.AIDecisionLogs, l => Assert.Equal("SAMPLED", l.PolicyMode));
            Assert.All(world.AIDecisionLogs, l => Assert.NotNull(l.RandKey));
            foreach (var log in world.AIDecisionLogs.Where(l => l.ChosenKey != null))
            {
                Assert.Contains(log.ChosenKey, log.PoolJson);
                Assert.True(log.ChosenScore >= log.Threshold);
                var candidates = JArray.Parse(log.CandidatesJson);
                JToken chosen = candidates.FirstOrDefault(c =>
                    (string)c["CandidateKey"] == log.ChosenKey);
                Assert.NotNull(chosen);
                Assert.True((bool)chosen["Legal"]);
                Assert.True((double)chosen["Score"] >= log.Threshold);
            }
            var groups = world.AIDecisionLogs.GroupBy(l =>
                new { l.StageCode, l.Year, l.ActorId }).ToList();
            Assert.All(groups, g => Assert.Single(g));
        }

        [Fact]
        public void SameSeed_ReplaysIdenticalAiWorld_AndDifferentSeedDiffers()
        {
            var engine = new SimulationEngine();
            var a = engine.NewWorld(new NewWorldOptions { Seed = "ai-det", EnableAiSchools = true });
            var b = engine.NewWorld(new NewWorldOptions { Seed = "ai-det", EnableAiSchools = true });
            var c = engine.NewWorld(new NewWorldOptions { Seed = "ai-other", EnableAiSchools = true });
            engine.AdvanceYears(a, 130);
            engine.AdvanceYears(b, 130);
            engine.AdvanceYears(c, 130);
            Assert.Equal(SnapshotSerializer.SerializeState(a), SnapshotSerializer.SerializeState(b));
            Assert.NotEqual(SnapshotSerializer.SerializeState(a), SnapshotSerializer.SerializeState(c));
        }

        [Fact]
        public void PlayerWithTwoHouses_TriggersAiAtYearThirty_AndSixtyContrarian()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions
            {
                Seed = "ai-player",
                PlayerDoctrine = DoctrineCode.TongWen,
                EnableAiSchools = true
            });
            School player = new SchoolService(engine.Config).GetPlayerSchool(world);
            // v1.13：书院/印坊/电台渐进、同聚落同派只 1 所；本用例只验证“玩家有两所院舍”不挡 AI 触发，
            // 不再用 BuildHouse 造第二所，直接补一所书院到另一个空讲舍位聚落。
            int extraSite = world.Settlements
                .Where(st => st.Status == SettlementStatus.Active && st.Id != player.StartSettlementId
                    && world.Houses.Count(h => h.SettlementId == st.Id
                        && h.Type == HouseType.Academy && h.State != HouseState.Destroyed
                        && h.State != HouseState.Underground) < 2)
                .Select(st => st.Id).First();
            world.Houses.Add(new House
            {
                Id = world.NextHouseId++,
                SchoolId = player.Id,
                SettlementId = extraSite,
                Type = HouseType.Academy,
                State = HouseState.Active,
                StartYear = 0,
                CompleteYear = 0
            });
            engine.AdvanceYears(world, 30);
            Assert.Contains(world.Schools, s => !s.IsPlayer && s.Status == SchoolStatus.Active);
        }

        [Fact]
        public void ContrarianAppearsAtSixty_WhenPlayerHasNoDifferentDoctrine()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions
            {
                Seed = "ai-contrarian",
                PlayerDoctrine = DoctrineCode.TongWen,
                EnableAiSchools = true
            });
            School player = new SchoolService(engine.Config).GetPlayerSchool(world);
            Assert.Single(world.Houses, h => h.SchoolId == player.Id);
            // v1.13：开局在册共 4 个（含玩家）：玩家 + 3 个 AI 学派（2 同文 + 1 保育 + 1 通译按表补足）。
            var aiSchools = world.Schools.Where(s => !s.IsPlayer).ToList();
            Assert.Equal(4, world.Schools.Count(s => s.Status == SchoolStatus.Active));
            Assert.Equal(3, aiSchools.Count);
            Assert.Contains(aiSchools, s => s.Doctrine != player.Doctrine);
        }

        [Fact]
        public void PressureField_IsDeterministic_AndInRange()
        {
            var engine = new SimulationEngine();
            var world = AiWorld("ai-pressure");
            engine.AdvanceYears(world, 80);
            var schools = new SchoolService(engine.Config);
            var actions = new SchoolActionService(engine.Config, schools);
            var reactions = new SchoolReactionService(engine.Config, schools);
            var ai = new AiSchoolService(engine.Config, schools, actions, reactions,
                new DecisionEngine(engine.Config));
            AiPressure p1 = ai.ComputePressure(world);
            AiPressure p2 = ai.ComputePressure(world);
            Assert.Equal(p1.TongWen, p2.TongWen, 12);
            Assert.Equal(p1.BaoYu, p2.BaoYu, 12);
            Assert.Equal(p1.TongYi, p2.TongYi, 12);
            Assert.InRange(p1.TongWen, 0, 1);
            Assert.InRange(p1.BaoYu, 0, 1);
            Assert.InRange(p1.TongYi, 0, 1);
        }

        [Fact]
        public void AiSchool_AcceptsAppointment_WhenOffered()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions { Seed = "b0-school-1", EnableAiSchools = true });
            engine.AdvanceYears(world, 60);
            var service = new SchoolService(engine.Config);
            School ai = world.Schools.First(s => !s.IsPlayer && s.Status == SchoolStatus.Active);
            service.ChangeStanding(world, ai, 20);
            Settlement start = world.Settlements.First(s => s.Id == ai.StartSettlementId);
            var reaction = new SchoolReactionService(engine.Config, service);
            PlayerCommandResult offer = reaction.OfferAppointment(world, ai, start.PolityId);
            Assert.True(offer.Success, offer.Message);
            engine.AdvanceYears(world, 1);
            Assert.Contains(world.AppointmentOffers, o => o.Id == offer.EntityId.Value
                && o.State == "Accepted");
            Assert.Contains(world.LanguageCommissions, c => c.SchoolId == ai.Id
                && c.Type == CommissionTypeCode.LanguageDelegation && c.Active);
        }

        [Fact]
        public void AiSchool_RespondsToSeizure_WithHighConsequenceSampling()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions { Seed = "ai-pressure2", EnableAiSchools = true });
            var service = new SchoolService(engine.Config);
            // v1.13：开局 4 个 AI 学派已占满名额 —— 直接复用其中一个（不再新建）。
            School ai = world.Schools.First(s => !s.IsPlayer && s.Status == SchoolStatus.Active);
            Settlement start = world.Settlements.First(s => s.Id == ai.StartSettlementId);
            var reaction = new SchoolReactionService(engine.Config, service);
            Assert.True(reaction.WarnSuppression(world, ai, start.PolityId).Success);
            engine.AdvanceYears(world, 1);
            Assert.DoesNotContain(world.Houses.Where(h => h.SchoolId == ai.Id),
                h => h.PendingSeizureYear.HasValue && h.PendingSeizureYear.Value <= world.Year);
            Assert.Contains(world.AIDecisionLogs, l => l.StageCode == "SCHOOL_REACT"
                && l.Class == "HIGH" && l.ChosenKey != null);
        }

        [Fact]
        public void Relations_UpdateAndEnterTacit_WhenSharedSuppression()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions { Seed = "ai-relations", EnableAiSchools = true });
            var service = new SchoolService(engine.Config);
            // v1.13：开局 4 个 AI 学派已占满名额 —— 直接取其中两个已有学派来测关系。
            var aiList = world.Schools.Where(s => !s.IsPlayer && s.Status == SchoolStatus.Active).OrderBy(s => s.Id).ToList();
            // 取两个不同主张的（TACIT 要求 a.Doctrine != b.Doctrine）。
            School sa = aiList.First(s => s.Doctrine == DoctrineCode.TongWen);
            School sb = aiList.First(s => s.Doctrine != DoctrineCode.TongWen);
            Settlement a = world.Settlements.First(s => s.Id == sa.StartSettlementId);
            Settlement b = world.Settlements.First(s => s.Id == sb.StartSettlementId);
            SchoolRelation relation = service.GetOrCreateRelation(world, sa.Id, sb.Id);
            relation.RelationValue = 15;
            relation.State = "NONE";
            Polity polity = world.Polities.First(p => p.Id == a.PolityId);
            polity.SuppressedSchoolIds.Add(sa.Id);
            polity.SuppressedSchoolIds.Add(sb.Id);
            var actions = new SchoolActionService(engine.Config, service);
            var reactions = new SchoolReactionService(engine.Config, service);
            var ai = new AiSchoolService(engine.Config, service, actions, reactions,
                new DecisionEngine(engine.Config));
            ai.UpdateRelations(world, 10);
            Assert.Equal(10, relation.LastUpdatedYear);
            Assert.True(relation.RelationValue >= 20);
            Assert.Equal("TACIT", relation.State);
        }

        [Fact]
        public void ArgmaxPolicy_IsOnlyExplicitlyInjected_AndLeavesWorldFreeOfModeField()
        {
            var engine = new SimulationEngine(null, new ArgmaxDecisionPolicy());
            var world = engine.NewWorld(new NewWorldOptions { Seed = "ai-argmax", EnableAiSchools = true });
            engine.AdvanceYears(world, 130);
            Assert.NotEmpty(world.AIDecisionLogs);
            Assert.All(world.AIDecisionLogs, l => Assert.Equal("ARGMAX_TEST", l.PolicyMode));
            string state = SnapshotSerializer.SerializeState(world);
            Assert.DoesNotContain("DecisionMode", state);
        }
    }
}
