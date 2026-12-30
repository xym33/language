using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using LinguaTide.Engine.Time;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    /// <summary>v1.6 人口、战争评估/分级和约、政权灭亡、同化分摊与反霸权规则测试。</summary>
    public class V16Tests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        [Fact]
        public void Population_GrowsAndStaysWithinHardCap()
        {
            var world = Engine.NewWorld("v16-pop-1");
            // v1.11：人口/聚落步骤只在启用政治层的世界运行；本测试直接调用人口服务验证增长与硬上限。
            var population = new PopulationService(Engine.Config);
            var initial = world.Settlements.ToDictionary(s => s.Id, s => s.Population);
            for (int year = 1; year <= 150; year++) population.RunYear(world, year);

            Assert.Empty(world.PendingMigrations);
            Assert.True(world.Settlements.Where(s => initial.ContainsKey(s.Id))
                .Any(s => s.Population > initial[s.Id]), "人口应随时间增长");
            foreach (var s in world.Settlements.Where(x => x.Status == SettlementStatus.Active))
            {
                Assert.InRange(s.PopRemainderPermille, 0, 999);
                Assert.True(s.Population >= 0);
                double hardCap = 2.0 * PopulationService.KBase(s.Terrain);
                Assert.True(s.Population <= hardCap + 1, "人口不应超过 2×K_base");
            }
        }

        [Fact]
        public void MilitaryStrength_ReflectsEraTrainingAndLanguage()
        {
            var world = Engine.NewWorld("v16-mil-1");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            // v1.13：政权大小 2–6 浮动，取"聚落最多"的政权，避免小政权因取整看不出差别
            Polity polity = world.Polities.OrderByDescending(p => world.Settlements.Count(s => s.PolityId == p.Id)).ThenBy(p => p.Id).First();
            foreach (var st in world.Settlements.Where(p => p.PolityId == polity.Id))
                st.LinguisticIntegration = 1.0;
            world.Era = Era.Oral;
            double oral = svc.MilitaryStrength(world, polity.Id);
            world.Era = Era.Broadcast;
            double broadcast = svc.MilitaryStrength(world, polity.Id);
            Assert.True(broadcast > oral, "时代系数应提高兵源");
            world.Era = Era.Oral;
            // v1.12b：语言整合度降低兵源（1.0 → 0.0），不再依赖 0.5 的随机取整边界
            foreach (var st in world.Settlements.Where(p => p.PolityId == polity.Id))
                st.LinguisticIntegration = 0.0;
            double lowLi = svc.MilitaryStrength(world, polity.Id);
            Assert.True(lowLi < oral, "语言整合度低应降低兵源");
        }

        [Fact]
        public void WarEvaluation_IsDeterministic_AndAssumesLoyalty60()
        {
            var w1 = Engine.NewWorld("v16-eval-1");
            var w2 = Engine.NewWorld("v16-eval-1");
            w1.PoliticsEnabled = true;
            w2.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity a = w1.Polities.OrderBy(p => p.Id).First();
            Polity b = w1.Polities.OrderBy(p => p.Id).Skip(1).First();
            double r1 = svc.EstimateWarRatio(w1, a, b, 10);
            double r1Again = new PoliticsYearService(Engine.Config).EstimateWarRatio(w1, a, b, 10);
            Assert.Equal(r1, r1Again, 9);

            // 改变目标聚落真实忠诚：估算按“假设忠诚 60”，比值不变
            foreach (var s in w2.Settlements.Where(s => s.PolityId == b.Id)) s.PoliticalLoyalty = 5;
            Polity a2 = w2.Polities.First(p => p.Id == a.Id);
            Polity b2 = w2.Polities.First(p => p.Id == b.Id);
            double r2 = new PoliticsYearService(Engine.Config).EstimateWarRatio(w2, a2, b2, 10);
            Assert.Equal(r1, r2, 9);
        }

        [Fact]
        public void Peace_Tier45_CedesAllOccupied_WithoutClause()
        {
            var world = Engine.NewWorld("v16-peace-40");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity attacker = null, defender = null;
            Settlement target = null;
            foreach (var a in world.Polities.OrderBy(p => p.Id))
            {
                foreach (var d in world.Polities.OrderBy(p => p.Id).Where(p => p.Id != a.Id))
                {
                    var members = world.Settlements.Where(s => s.PolityId == d.Id).OrderBy(s => s.Id).ToList();
                    foreach (var st in members.Where(x => x.Id != d.CapitalSettlementId))
                    {
                        bool boundary = world.Routes.Any(r =>
                            (r.FromSettlementId == st.Id && w2(world, r.ToSettlementId, a.Id))
                            || (r.ToSettlementId == st.Id && w2(world, r.FromSettlementId, a.Id)));
                        if (!boundary) continue;
                        var remain = members.Where(x => x.Id != st.Id).Select(x => x.Id).ToList();
                        if (remain.Count == 0 || !IsConnected(world, remain)) continue;
                        attacker = a; defender = d; target = st;
                        break;
                    }
                    if (target != null) break;
                }
                if (target != null) break;
            }
            Assert.NotNull(target);

            svc.DeclareWar(world, attacker, defender, 1, "TEST");
            War war = world.Wars.Last();
            target.OccupiedByPolityId = attacker.Id;
            target.OccupiedSinceYear = 1;
            war.WarScore = 45;
            // 领先方疲惫 ≥50 时不得拒绝求和，强制按当前档成交。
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
            Assert.Contains(world.Events, e => e.EventType == "SETTLEMENT_CEDED" && e.SettlementId == target.Id);
        }

        private static bool IsConnected(WorldState world, List<int> ids)
        {
            if (ids.Count <= 1) return true;
            var set = new HashSet<int>(ids);
            var seen = new HashSet<int> { ids[0] };
            var q = new Queue<int>(); q.Enqueue(ids[0]);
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

        private static bool w2(WorldState world, int settlementId, int polityId)
        {
            Settlement s = world.Settlements.FirstOrDefault(x => x.Id == settlementId);
            return s != null && s.PolityId == polityId;
        }

        [Fact]
        public void Polity_Collapses_WhenLastSettlementCeded()
        {
            var world = Engine.NewWorld("v16-collapse-1");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity loser = world.Polities.OrderBy(p => p.Id).First(p =>
                world.Settlements.Count(x => x.PolityId == p.Id) >= 2);
            Polity winner = world.Polities.First(p => p.Id != loser.Id);
            foreach (var st in world.Settlements.Where(p => p.PolityId == loser.Id)
                .OrderBy(p => p.Id).ToList())
                svc.CedeSettlement(world, st, winner, 1);

            Assert.Equal(PolityStatus.Historical, loser.Status);
            Assert.Contains(world.Events, e => e.EventType == "POLITY_COLLAPSED" && e.PolityId == loser.Id);
            Assert.DoesNotContain(world.Settlements, p => p.PolityId == loser.Id);
        }

        [Fact]
        public void Assimilation_AppliesToAllNonStateCultures_IncludingCoreSettlements()
        {
            var world = Engine.NewWorld("v16-assim-1");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.First(p => world.Settlements.Any(s =>
                s.PolityId == p.Id && s.CultureId == p.StateCultureId));
            Settlement target = world.Settlements.First(s =>
                s.PolityId == polity.Id && s.CultureId == polity.StateCultureId);
            int other = world.Cultures.First(c => c.Id != polity.StateCultureId).Id;
            target.CulturalAffinities = new Dictionary<int, double>
            {
                { polity.StateCultureId, 70.0 },
                { other, 30.0 }
            };
            target.MixedCulture = false;
            svc.UpdateCulture(world, 1);

            Assert.True(target.CulturalAffinities[other] < 30.0, "主文化=国家文化的聚落也应同化少数文化");
            Assert.True(target.CulturalAffinities[polity.StateCultureId] > 70.0);
            Assert.InRange(target.CulturalAffinities.Values.Sum(), 99.9, 100.1);
        }

        [Fact]
        public void Migration_MixesCultureAndDriverLeadShiftWithoutLoyaltyBonus()
        {
            var world = Engine.NewWorld("v16-mix-1");
            world.PoliticsEnabled = true;
            var politics = new PoliticsYearService(Engine.Config);
            var pop = new PopulationService(Engine.Config);
            Settlement dest = world.Settlements.OrderBy(s => s.Id).First();
            Settlement src = world.Settlements.First(s => s.Id != dest.Id && s.CultureId != dest.CultureId);
            int destCulture = dest.CultureId;
            int srcCulture = src.CultureId;
            dest.CulturalAffinities = new Dictionary<int, double> { { destCulture, 100.0 } };
            src.CulturalAffinities = new Dictionary<int, double> { { srcCulture, 100.0 } };

            // 等量迁入 → 约 50/50 混合
            world.PendingMigrations.Add(new MigrationPending
            {
                FromSettlementId = src.Id,
                ToSettlementId = dest.Id,
                Amount = dest.Population,
                Kind = "OVERSPILL"
            });
            pop.RunYear(world, 1);
            Assert.True(dest.CulturalAffinities[srcCulture] > 40.0, "迁入应提高目的地来源文化亲和度");
            Assert.InRange(dest.CulturalAffinities.Values.Sum(), 99.9, 100.1);

            // 迁移型 lead：来源文化领先 ≥10 连续 2 年 → CULTURE_SHIFT(MIGRATION)，不附带忠诚 +10
            dest.CultureId = destCulture;
            dest.CulturalAffinities = new Dictionary<int, double>
            {
                { destCulture, 30.0 },
                { srcCulture, 70.0 }
            };
            dest.CultureLeadYears = 0;
            dest.CultureShiftYears = 0;
            dest.MixedCulture = true;
            double loyaltyBefore = dest.PoliticalLoyalty;
            politics.UpdateCulture(world, 2);
            Assert.Equal(destCulture, dest.CultureId);
            politics.UpdateCulture(world, 3);
            Assert.Equal(srcCulture, dest.CultureId);
            Assert.Contains(world.Events, e => e.EventType == "CULTURE_SHIFT"
                && e.SettlementId == dest.Id && e.Description != null && e.Description.Contains("迁徙"));
            Assert.True(dest.PoliticalLoyalty - loyaltyBefore <= 1.5, "迁移型变迁不得附带 +10 忠诚");
        }

        [Fact]
        public void MigrationForms_AreRecordedAndDeterministic()
        {
            var w1 = Engine.NewWorld("v16-migform-1");
            var w2 = Engine.NewWorld("v16-migform-1");
            Settlement a1 = w1.Settlements.OrderBy(s => s.Id).First();
            Settlement b1 = w1.Settlements.OrderBy(s => s.Id).Last();
            int meaningId = w1.Meanings.OrderBy(m => m.Id).First().Id;
            // v1.12：初始词形按三层互通度生成，两聚落词形本就有差异；迁移测试只关心"选定词形被带到目的地"，
            // 因此统一把来源/目的地的该词改成一对不同词形，且两世界完全一致，保证可复现比较。
            LexiconEntry aEntry = w1.Lexicon.First(e => e.SettlementId == a1.Id && e.MeaningId == meaningId);
            LexiconEntry bEntry = w1.Lexicon.First(e => e.SettlementId == b1.Id && e.MeaningId == meaningId);
            aEntry.FormTokens = new List<string> { "k", "a" }; aEntry.CurrentForm = "ka";
            bEntry.FormTokens = new List<string> { "s", "u" }; bEntry.CurrentForm = "su";

            var a2 = w2.Settlements.First(s => s.Id == a1.Id);
            var b2 = w2.Settlements.First(s => s.Id == b1.Id);
            var aEntry2 = w2.Lexicon.First(e => e.SettlementId == a2.Id && e.MeaningId == meaningId);
            aEntry2.FormTokens = new List<string> { "k", "a" }; aEntry2.CurrentForm = "ka";
            var bEntry2 = w2.Lexicon.First(e => e.SettlementId == b2.Id && e.MeaningId == meaningId);
            bEntry2.FormTokens = new List<string> { "s", "u" }; bEntry2.CurrentForm = "su";

            var lang1 = new LanguageEngine(Engine.Config);
            var lang2 = new LanguageEngine(Engine.Config);
            bool r1 = lang1.ApplyMigrationForms(w1, 5, a1.Id, b1.Id, "MIGRATION");
            bool r2 = lang2.ApplyMigrationForms(w2, 5, a2.Id, b2.Id, "MIGRATION");
            Assert.Equal(r1, r2);
            Assert.True(r1);
            LexiconEntry after1 = w1.Lexicon.First(e => e.SettlementId == b1.Id && e.MeaningId == meaningId);
            LexiconEntry after2 = w2.Lexicon.First(e => e.SettlementId == b2.Id && e.MeaningId == meaningId);
            Assert.Equal(after1.CurrentForm, after2.CurrentForm);
            // v1.12：初始词形不再全图相同，迁移会挑"两聚落第一个词形不同的核心词"（不一定是 meaningId），
            // 故断言改为：迁移历史里有来自 a1 的记录，且对应条目被带入 b1。
            var mig = w1.FormHistory.Where(h => h.SettlementId == b1.Id && h.Cause == "MIGRATION"
                && h.SourceSettlementId == a1.Id).ToList();
            Assert.NotEmpty(mig);
            Assert.Equal(mig[0].NewForm, w1.Lexicon.First(e => e.SettlementId == b1.Id && e.MeaningId == mig[0].MeaningId).CurrentForm);
        }

        [Fact]
        public void Disasters_GlobalCapTwoPerYear_AndCooldown()
        {
            var world = Engine.NewWorld("v16-disaster-1");
            // v1.11：人口/灾害步骤只在启用政治层的世界运行；本测试直接调用人口服务验证灾害上限与冷却。
            var population = new PopulationService(Engine.Config);
            for (int year = 1; year <= 200; year++) population.RunYear(world, year);
            var disasters = world.Events.Where(e => e.EventType == "PLAGUE"
                || e.EventType == "FAMINE" || e.EventType == "FLOOD").ToList();
            Assert.NotEmpty(disasters);
            foreach (var g in disasters.GroupBy(e => e.Year))
                Assert.True(g.Count() <= 2, "全图每年灾害至多 2 起");
            foreach (var s in world.Settlements)
            {
                foreach (string type in new[] { "PLAGUE", "FAMINE", "FLOOD" })
                {
                    var years = disasters.Where(e => e.SettlementId == s.Id && e.EventType == type)
                        .Select(e => e.Year).OrderBy(y => y).ToList();
                    int cooldown = type == "PLAGUE" ? 30 : 15;
                    for (int i = 1; i < years.Count; i++)
                        Assert.True(years[i] - years[i - 1] >= cooldown, "同类灾害冷却未生效");
                }
            }
        }

        [Fact]
        public void Hegemony_ShareAbove30_PenalizesRelationsAnnually()
        {
            var world = Engine.NewWorld("v16-heg-1");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity heg = world.Polities.OrderBy(p => p.Id).First();
            Polity other = world.Polities.First(p => p.Id != heg.Id);
            int total = world.Settlements.Count;
            int need = (int)(total * 0.35) + 1;
            foreach (var st in world.Settlements.OrderBy(s => s.Id).ToList())
            {
                if (world.Settlements.Count(s => s.PolityId == heg.Id) >= need) break;
                if (st.PolityId == heg.Id || st.PolityId == other.Id) continue;
                st.PolityId = heg.Id;
            }
            Assert.True(world.Settlements.Count(s => s.PolityId == heg.Id) / (double)total > 0.30);
            var relation = svc.GetRelation(world, heg.Id, other.Id);
            relation.Value = 0;
            svc.UpdateRelationsAndFriction(world, 5);
            Assert.True(relation.Value <= -2.0, "霸权国（>30% 聚落）应招致每年额外关系惩罚");
        }

        // ---------- v1.6 机制补全：和约条款、附庸、过度扩张、方向性条约倍率 ----------

        [Fact]
        public void PeaceTerms_LowTier_EndsWarWithClauseTreaty_AndHighSamplingLogs()
        {
            var world = Engine.NewWorld("v16-terms-36");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity attacker = world.Polities.OrderBy(p => p.Id).First();
            Polity defender = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            svc.DeclareWar(world, attacker, defender, 1, "TEST");
            War war = world.Wars.Last();
            war.WarScore = 20;
            // <30 档（v1.12 补丁）：双方均未疲惫时不结算；任一方疲惫 ≥70 时归还全部占领 + 1 项语言/文化条款。
            svc.CheckPeace(world, war, 2, attacker, defender);
            Assert.Equal(WarState.Active, war.State);
            attacker.WarExhaustion = 70;
            double legitimacyBefore = attacker.Legitimacy;
            svc.CheckPeace(world, war, 3, attacker, defender);

            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(legitimacyBefore - 5, attacker.Legitimacy, 6); // 白和且疲惫 ≥ 70：正统性 −5
            Treaty treaty = world.Treaties.LastOrDefault(t => t.Type == TreatyType.PeaceClause && t.Active);
            Assert.NotNull(treaty);
            PeaceTerms terms = TreatyMath.Parse(treaty);
            Assert.NotNull(terms);
            Assert.Single(terms.Clauses);
            Assert.Equal(attacker.Id, terms.WinnerPolityId);
            Assert.Equal(defender.Id, terms.LoserPolityId);
            Assert.Equal(3, terms.StartYear);
            Assert.Equal(23, terms.EndYear);
            Assert.Contains(world.Events, e => e.EventType == "PEACE_TERMS_SIGNED");
            Assert.Contains(world.AIDecisionLogs, l => l.StageCode == "PEACE_TERMS"
                && l.Class == "HIGH" && l.ChosenKey != null);
        }

        [Fact]
        public void PeaceClause_CultureAutonomy_HalvesAssimilationPressure()
        {
            var w1 = Engine.NewWorld("v16-cauto-1");
            var w2 = Engine.NewWorld("v16-cauto-1");
            w1.PoliticsEnabled = true;
            w2.PoliticsEnabled = true;
            Polity polity1 = w1.Polities.First();
            Settlement s1 = w1.Settlements.First(s => s.PolityId == polity1.Id
                && s.Status == SettlementStatus.Active);
            int otherCulture = w1.Cultures.First(c => c.Id != polity1.StateCultureId).Id;
            foreach (var w in new[] { w1, w2 })
            {
                Settlement s = w.Settlements.First(x => x.Id == s1.Id);
                s.AutonomyLevel = 1;
                s.CultureId = polity1.StateCultureId;
                s.MixedCulture = false;
                s.CulturalAffinities = new Dictionary<int, double>
                {
                    { polity1.StateCultureId, 70.0 },
                    { otherCulture, 30.0 }
                };
            }
            Polity otherPolity = w2.Polities.First(p => p.Id != polity1.Id);
            w2.Treaties.Add(new Treaty
            {
                Id = w2.NextTreatyId++,
                Type = TreatyType.PeaceClause,
                PolityAId = otherPolity.Id,
                PolityBId = polity1.Id,
                StartYear = 1,
                EndYear = 21,
                Active = true,
                TermsJson = TreatyMath.Serialize(new PeaceTerms
                {
                    WinnerPolityId = otherPolity.Id,
                    LoserPolityId = polity1.Id,
                    StartYear = 1,
                    EndYear = 21,
                    Clauses = new List<PeaceClause>
                    {
                        new PeaceClause { Kind = PeaceClauseKinds.CultureAutonomy, ClauseSettlementId = s1.Id }
                    }
                })
            });
            new PoliticsYearService(Engine.Config).UpdateCulture(w1, 1);
            new PoliticsYearService(Engine.Config).UpdateCulture(w2, 1);
            double drop1 = 30 - w1.Settlements.First(x => x.Id == s1.Id).CulturalAffinities[otherCulture];
            double drop2 = 30 - w2.Settlements.First(x => x.Id == s1.Id).CulturalAffinities[otherCulture];
            Assert.True(drop1 > 0.001);
            Assert.InRange(drop2 / drop1, 0.45, 0.55);

            // 自治 2 级（×0.5）× 文化自治（×0.5）= 0.25，等于总乘数下限 0.25
            w1.Settlements.First(x => x.Id == s1.Id).AutonomyLevel = 2;
            w2.Settlements.First(x => x.Id == s1.Id).AutonomyLevel = 2;
            foreach (var w in new[] { w1, w2 })
            {
                Settlement s = w.Settlements.First(x => x.Id == s1.Id);
                s.CulturalAffinities[otherCulture] = 30.0;
                s.CulturalAffinities[polity1.StateCultureId] = 70.0;
            }
            new PoliticsYearService(Engine.Config).UpdateCulture(w1, 2);
            new PoliticsYearService(Engine.Config).UpdateCulture(w2, 2);
            double drop1b = 30 - w1.Settlements.First(x => x.Id == s1.Id).CulturalAffinities[otherCulture];
            double drop2b = 30 - w2.Settlements.First(x => x.Id == s1.Id).CulturalAffinities[otherCulture];
            Assert.True(drop1b > 0.001);
            Assert.InRange(drop2b / drop1b, 0.45, 0.55);
        }

        [Fact]
        public void PeaceClause_LanguageAutonomy_BlocksIntegration_AndDowngradeBreaches()
        {
            var world = Engine.NewWorld("v16-langauto-1");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity loser = world.Polities.OrderBy(p => p.Id)
                .First(p => world.Settlements.Any(pr => pr.PolityId == p.Id));
            Polity winner = world.Polities.First(p => p.Id != loser.Id);
            Settlement target = world.Settlements.First(p => p.PolityId == loser.Id);
            int year = 5;
            Treaty treaty = svc.SignPeaceTerms(world, winner, loser, year, new List<PeaceClause>
            {
                new PeaceClause { Kind = PeaceClauseKinds.LanguageAutonomy, ClauseSettlementId = target.Id }
            });
            Assert.Equal(2, target.AutonomyLevel);
            Assert.True(target.AutonomyBufferUntilYear >= year + 20);
            Assert.True(TreatyMath.HasLanguageAutonomy(world, target.Id, year + 1));
            svc.UpdatePeaceClauses(world, year + 1);
            Assert.DoesNotContain(world.Events, e => e.EventType == "PEACE_CLAUSE_VIOLATED");

            // 5 年自治复核不得收紧被条款保护的自治聚落
            // v1.12 修订：首都自治恒为 0（不可改变）；受语言自治条款保护的聚落改为选非首都聚落验证
            Assert.Equal(0, world.Settlements.First(s => s.Id == loser.CapitalSettlementId).AutonomyLevel);
            Settlement protectedTarget = world.Settlements.Where(s => s.PolityId == loser.Id
                    && s.Status == SettlementStatus.Active && s.Id != loser.CapitalSettlementId)
                .OrderBy(s => s.Id).FirstOrDefault();
            Assert.NotNull(protectedTarget);
            if (protectedTarget.Id != target.Id)
            {
                world.Treaties.Remove(treaty);
                treaty = svc.SignPeaceTerms(world, winner, loser, year, new List<PeaceClause>
                {
                    new PeaceClause { Kind = PeaceClauseKinds.LanguageAutonomy, ClauseSettlementId = protectedTarget.Id }
                });
                target = protectedTarget;
            }
            Assert.Equal(2, target.AutonomyLevel);
            Assert.True(target.AutonomyBufferUntilYear >= year + 20);
            foreach (var st in world.Settlements.Where(p => p.PolityId == loser.Id))
            {
                st.AutonomyLevel = 1;
                st.AutonomyBufferUntilYear = 0;
                st.HighLoyaltyYears = 0;
                st.PoliticalLoyalty = 60;
            }
            target.AutonomyLevel = 2;
            target.AutonomyBufferUntilYear = 0;
            target.HighLoyaltyYears = 10;
            target.PoliticalLoyalty = 80;
            loser.Legitimacy = 90;
            loser.IsAtWar = false;
            loser.LastGovernanceReviewYear = -100;
            svc.RunAutonomyReviews(world, 20);
            Assert.Equal(2, target.AutonomyLevel);

            // 条款到期后恢复可收紧
            world.Treaties.Remove(treaty);
            loser.LastGovernanceReviewYear = -100;
            svc.RunAutonomyReviews(world, 21);
            Assert.Equal(1, target.AutonomyLevel);

            // 降级即违约：关系 −30、战胜国获宣称、条款终止
            target.AutonomyLevel = 0;
            target.AutonomyBufferUntilYear = 0;
            Treaty second = svc.SignPeaceTerms(world, winner, loser, year + 30, new List<PeaceClause>
            {
                new PeaceClause { Kind = PeaceClauseKinds.LanguageAutonomy, ClauseSettlementId = target.Id }
            });
            target.AutonomyLevel = 1;
            var relation = svc.GetRelation(world, winner.Id, loser.Id);
            relation.Value = 0;
            svc.UpdatePeaceClauses(world, year + 31);
            Assert.False(second.Active);
            Assert.Contains(world.Events, e => e.EventType == "PEACE_CLAUSE_VIOLATED" && e.PolityId == loser.Id);
            Assert.True(relation.Value <= -30 + 1e-6);
            Assert.Contains(world.CasusBellis, c => c.Active && c.ClaimantPolityId == winner.Id
                && c.TargetPolityId == loser.Id && c.Type == "TREATY_BREACH");
        }

        [Fact]
        public void PeaceClause_OpenTradeRoute_SetsTradeCoefficient_AndBlockadeBreaches()
        {
            var world = Engine.NewWorld("v16-open-trade-1");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Route route = null;
            Settlement a = null, b = null;
            foreach (var r in world.Routes.OrderBy(r => r.Id))
            {
                Settlement x = world.Settlements.First(s => s.Id == r.FromSettlementId);
                Settlement y = world.Settlements.First(s => s.Id == r.ToSettlementId);
                if (x.PolityId != y.PolityId) { route = r; a = x; b = y; break; }
            }
            Assert.NotNull(route);
            int year = 10;
            Treaty treaty = svc.SignPeaceTerms(world, world.Polities.First(p => p.Id == a.PolityId),
                world.Polities.First(p => p.Id == b.PolityId), year, new List<PeaceClause>
                {
                    new PeaceClause { Kind = PeaceClauseKinds.OpenTradeRoute, RouteId = route.Id }
                });
            Assert.True(TreatyMath.HasOpenTradeRoute(world, route.Id, year + 1));
            world.Year = year + 1;
            var modifiers = new LanguageModifiers();
            svc.AddLanguageModifiers(world, modifiers);
            Assert.Equal(0.90, modifiers.PoliticalCoefficientFor(world, route), 6);

            b.IsBlockaded = true;
            var relation = svc.GetRelation(world, a.PolityId, b.PolityId);
            relation.Value = 10;
            svc.UpdatePeaceClauses(world, year + 2);
            Assert.False(treaty.Active);
            Assert.Contains(world.Events, e => e.EventType == "PEACE_CLAUSE_VIOLATED");
            Assert.True(relation.Value <= -20 + 1e-6);

            // 战胜国可提前宣告违约
            var w2 = Engine.NewWorld("v16-open-trade-2");
            w2.PoliticsEnabled = true;
            Polity p0 = w2.Polities.OrderBy(p => p.Id).First();
            Polity p1 = w2.Polities.OrderBy(p => p.Id).Skip(1).First();
            Settlement clauseTarget = w2.Settlements.First(p => p.PolityId == p1.Id);
            svc.SignPeaceTerms(w2, p0, p1, 3, new List<PeaceClause>
            {
                new PeaceClause { Kind = PeaceClauseKinds.LanguageAutonomy, ClauseSettlementId = clauseTarget.Id }
            });
            var rel2 = svc.GetRelation(w2, p0.Id, p1.Id);
            rel2.Value = 5;
            Assert.True(svc.DeclareTreatyBreach(w2, p0.Id, p1.Id, 4));
            Assert.True(rel2.Value <= -25 + 1e-6);
            Assert.False(svc.DeclareTreatyBreach(w2, p0.Id, p1.Id, 5));
        }

        [Fact]
        public void PeaceClause_OpenSchool_CreatesPermit_AndCancellationBreaches()
        {
            var world = Engine.NewWorld(new NewWorldOptions
            {
                Seed = "v16-open-school-1",
                PlayerDoctrine = DoctrineCode.TongWen
            });
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity winner = world.Polities.OrderBy(p => p.Id).First();
            Polity loser = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            Settlement clauseTarget = world.Settlements.First(p => p.PolityId == loser.Id);
            School school = world.Schools.First();
            int year = 20;
            Treaty treaty = svc.SignPeaceTerms(world, winner, loser, year, new List<PeaceClause>
            {
                new PeaceClause { Kind = PeaceClauseKinds.OpenSchool, ClauseSettlementId = clauseTarget.Id, SchoolId = school.Id }
            });
            LanguageCommission commission = world.LanguageCommissions.FirstOrDefault(c => c.TreatyId == treaty.Id);
            Assert.NotNull(commission);
            Assert.Equal(CommissionTypeCode.LecturingPermit, commission.Type);
            Assert.Equal(loser.Id, commission.PolityId);
            Assert.Equal(clauseTarget.Id, commission.SettlementId);
            Assert.Equal(school.Id, commission.SchoolId);
            Assert.Equal(year + 20, commission.EndYear);
            Assert.True(commission.Active);
            Assert.True(TreatyMath.HasOpenSchoolObligation(world, loser.Id, school.Id, year + 1));
            svc.UpdatePeaceClauses(world, year + 1);
            Assert.DoesNotContain(world.Events, e => e.EventType == "PEACE_CLAUSE_VIOLATED");

            // 取消许可即违约
            commission.Active = false;
            commission.EndYear = year + 3;
            svc.UpdatePeaceClauses(world, year + 2);
            Assert.False(treaty.Active);
            Assert.Contains(world.Events, e => e.EventType == "PEACE_CLAUSE_VIOLATED" && e.PolityId == loser.Id);
        }

        [Fact]
        public void PoliticalCoefficient_WarIs020_AndBlockadeIsZero()
        {
            var world = Engine.NewWorld("v16-coef-war-1");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Route route = null;
            Polity pa = null, pb = null;
            foreach (var r in world.Routes.OrderBy(r => r.Id))
            {
                Settlement x = world.Settlements.First(s => s.Id == r.FromSettlementId);
                Settlement y = world.Settlements.First(s => s.Id == r.ToSettlementId);
                if (x.PolityId == y.PolityId) continue;
                route = r;
                pa = world.Polities.First(p => p.Id == x.PolityId);
                pb = world.Polities.First(p => p.Id == y.PolityId);
                break;
            }
            Assert.NotNull(route);
            world.Year = 3;
            var modifiers = new LanguageModifiers();
            svc.AddLanguageModifiers(world, modifiers);
            Assert.Equal(0.60, modifiers.PoliticalCoefficientFor(world, route), 6);
            svc.DeclareWar(world, pa, pb, 3, "TEST");
            modifiers = new LanguageModifiers();
            svc.AddLanguageModifiers(world, modifiers);
            Assert.Equal(0.20, modifiers.PoliticalCoefficientFor(world, route), 6);
            world.Settlements.First(s => s.Id == route.FromSettlementId).IsBlockaded = true;
            Assert.Equal(0.0, modifiers.PoliticalCoefficientFor(world, route), 6);
        }

        [Fact]
        public void Vassal_FollowsOverlord_IsNotIndependentDiplomat_AndIsReleasedOnCollapse()
        {
            var world = Engine.NewWorld("v16-vassal-1");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity overlord = world.Polities.OrderBy(p => p.Id).First();
            Polity vassal = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            Polity third = world.Polities.OrderBy(p => p.Id).Skip(2).First();

            // S≥75 且占领对方首都 → 附庸化（异文化使附庸分高于灭国分，Argmax 必选附庸化）
            vassal.StateCultureId = world.Cultures.First(c => c.Id != overlord.StateCultureId).Id;
            svc.DeclareWar(world, overlord, vassal, 1, "TEST");
            War war = world.Wars.Last();
            Settlement capitalSettlement = world.Settlements.First(s => s.Id == vassal.CapitalSettlementId);
            capitalSettlement.OccupiedByPolityId = overlord.Id;
            capitalSettlement.OccupiedSinceYear = 1;
            war.WarScore = 80;
            svc.CheckPeace(world, war, 2, overlord, vassal);
            Assert.Equal(WarState.EndedByPeace, war.State);
            Assert.Equal(overlord.Id, vassal.OverlordPolityId);
            Assert.Contains(world.Events, e => e.EventType == "VASSALIZED" && e.PolityId == overlord.Id);
            Assert.Contains(world.Treaties, t => t.Type == TreatyType.Vassal && t.Active);

            // 宗主→附庸条约倍率 ×1.2；反向不生效
            Assert.Equal(1.2, TreatyMath.RuleSpread(world, overlord.Id, vassal.Id), 6);
            Assert.Equal(1.0, TreatyMath.RuleSpread(world, vassal.Id, overlord.Id), 6);
            Assert.Equal(1.2, TreatyMath.Borrow(world, overlord.Id, vassal.Id), 6);
            Assert.Equal(1.0, TreatyMath.Borrow(world, vassal.Id, overlord.Id), 6);

            // 附庸不独立发起外交
            svc.RunDiplomacy(world, 2);
            Assert.DoesNotContain(world.AIDecisionLogs, l => l.StageCode == "DIPLOMACY" && l.ActorId == vassal.Id);

            // 宗主被攻击：附庸随宗主参战
            svc.DeclareWar(world, third, overlord, 3, "TEST");
            War war2 = world.Wars.Last();
            Assert.Contains(world.WarParticipants, p => p.WarId == war2.Id && p.PolityId == vassal.Id
                && p.Side == "Defender" && p.Active);

            // 宗主灭亡：附庸恢复独立
            foreach (var st in world.Settlements.Where(p => p.PolityId == overlord.Id).OrderBy(p => p.Id).ToList())
                svc.CedeSettlement(world, st, third, 4);
            Assert.Equal(PolityStatus.Historical, overlord.Status);
            Assert.Null(vassal.OverlordPolityId);
            Assert.Contains(world.Events, e => e.EventType == "VASSAL_RELEASED" && e.PolityId == vassal.Id);
        }

        [Fact]
        public void Vassal_Attacked_OverlordJoinsDefenderSide()
        {
            var world = Engine.NewWorld("v16-vassal-2");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity overlord = world.Polities.OrderBy(p => p.Id).First();
            Polity vassal = world.Polities.OrderBy(p => p.Id).Skip(1).First();
            Polity third = world.Polities.OrderBy(p => p.Id).Skip(2).First();
            vassal.StateCultureId = world.Cultures.First(c => c.Id != overlord.StateCultureId).Id;
            svc.DeclareWar(world, overlord, vassal, 1, "TEST");
            War war = world.Wars.Last();
            Settlement capitalSettlement = world.Settlements.First(s => s.Id == vassal.CapitalSettlementId);
            capitalSettlement.OccupiedByPolityId = overlord.Id;
            war.WarScore = 80;
            svc.CheckPeace(world, war, 2, overlord, vassal);
            Assert.Equal(overlord.Id, vassal.OverlordPolityId);

            svc.DeclareWar(world, third, vassal, 3, "TEST");
            War war2 = world.Wars.Last();
            Assert.Contains(world.WarParticipants, p => p.WarId == war2.Id && p.PolityId == overlord.Id
                && p.Side == "Defender" && p.Active);
            Assert.Contains(world.Events, e => e.EventType == "OVERLORD_JOINED" && e.PolityId == overlord.Id);
        }

        [Fact]
        public void Overextension_AddsTensionAndDrainsLegitimacy()
        {
            var world = Engine.NewWorld("v16-oe-1");
            world.PoliticsEnabled = true;
            var svc = new PoliticsYearService(Engine.Config);
            Polity big = world.Polities.OrderBy(p => p.Id).First();
            // 把其他政权的聚落划给 big（给每个原主留至少 1 个），使其聚落数 > 6 触发过度扩张。
            foreach (var donor in world.Polities.Where(p => p.Id != big.Id).OrderBy(p => p.Id).ToList())
            {
                var members = world.Settlements.Where(s => s.PolityId == donor.Id).OrderBy(s => s.Id).ToList();
                while (members.Count > 1 && world.Settlements.Count(s => s.PolityId == big.Id) < 8)
                {
                    var take = members[members.Count - 1];
                    take.PolityId = big.Id;
                    members.RemoveAt(members.Count - 1);
                }
            }
            int owned = world.Settlements.Count(s => s.PolityId == big.Id);
            Assert.True(owned > 6);
            foreach (var st in world.Settlements)
            {
                st.LinguisticIntegration = 1.0;
                st.LowLinguisticYears = 0;
                st.IndependenceYears = 0;
                st.OccupiedByPolityId = null;
            }
            big.Legitimacy = 80;
            big.LowLegitimacyYears = 0;
            big.ZeroLegitimacyYears = 0;
            big.IsAtWar = false;
            svc.UpdateSettlements(world, 1);

            int over = owned - 6;
            double expectedDrain = 0.15 * over;
            Assert.InRange(big.Legitimacy, 80 - expectedDrain - 0.3 - 1e-6, 80 - expectedDrain + 1e-6);
            Settlement bs = world.Settlements.First(p => p.PolityId == big.Id);
            var adjRoutes = world.Routes.Where(r => r.FromSettlementId == bs.Id || r.ToSettlementId == bs.Id).ToList();
            double integration = adjRoutes.Count == 0 ? 0.0
                : Math.Max(0, Math.Min(1, adjRoutes.Average(r => r.Passability + r.InfraBonus)));
            double baseTension = 0.35 * (bs.LanguageIdentity / 100.0)
                + 0.30 * (1 - bs.PoliticalLoyalty / 100.0)
                + 0.10 * (1 - integration)
                + (bs.MixedCulture ? 0.05 : 0.0)
                + 0.15 * (1 - bs.LinguisticIntegration);
            double expectedTension = Math.Min(1.0, baseTension + Math.Min(0.10, 0.02 * over));
            Assert.Equal(expectedTension, bs.Tension, 6);
        }
    }
}
