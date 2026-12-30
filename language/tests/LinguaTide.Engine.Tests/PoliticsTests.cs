using System.Linq;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using LinguaTide.Engine.Schools;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class PoliticsTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        [Fact]
        public void SettlementTension_IsComputedPerSettlementAndBounded()
        {
            var world = Engine.NewWorld("p6-settlement");
            world.PoliticsEnabled = true;
            Settlement target = world.Settlements.OrderBy(s => s.Id).First();
            target.PoliticalLoyalty = 20;
            target.LanguageIdentity = 40;
            target.LinguisticIntegration = 1.0;
            new PoliticsYearService(Engine.Config).UpdateSettlements(world, 1);
            Assert.InRange(target.Tension, 0, 1);
            Assert.InRange(target.LinguisticIntegration, 0, 1);
            Assert.All(world.Settlements, s => Assert.InRange(s.Tension, 0, 1));
        }

        [Fact]
        public void BorderFriction_CreatesCasusBelliAndLowersRelation()
        {
            var world = Engine.NewWorld("p6-friction");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            bool saw = false;
            for (int year = 1; year <= 500 && !saw; year++)
            {
                int before = world.CasusBellis.Count;
                service.UpdateRelationsAndFriction(world, year);
                saw = world.CasusBellis.Count > before;
            }
            Assert.True(saw, "500 年内应出现边境摩擦");
            Assert.Contains(world.Events, e => e.EventType == "BORDER_FRICTION");
            Assert.Contains(world.PolityRelations, r => r.Value < 0);
            Assert.Contains(world.CasusBellis, c => c.Type == "BORDER_FRICTION" && c.Active);
        }

        [Fact]
        public void SettlementGroup_CanBecomeIndependent_AfterThreeYears()
        {
            WorldState world = null;
            Polity owner = null;
            Settlement keep = null;
            for (int i = 1; i <= 80 && world == null; i++)
            {
                var candidate = Engine.NewWorld("p6-independent-" + i);
                candidate.PoliticsEnabled = true;
                foreach (var pol in candidate.Polities.OrderBy(p => p.Id))
                {
                    var mem = candidate.Settlements.Where(s => s.PolityId == pol.Id).OrderBy(s => s.Id).ToList();
                    if (mem.Count < 4) continue;
                    foreach (var k in mem)
                    {
                        var rest = mem.Where(x => x.Id != k.Id).Select(x => x.Id).ToList();
                        if (!IsConnected(candidate, rest)) continue;
                        world = candidate; owner = pol; keep = k; break;
                    }
                    if (world != null) break;
                }
            }
            Assert.NotNull(world);
            var service = new PoliticsYearService(Engine.Config);
            owner.Legitimacy = 30; // <40 允许独立（但不 <25，避免政变）
            foreach (var settlement in world.Settlements.Where(s => s.PolityId == owner.Id))
            {
                if (settlement.Id == keep.Id) continue;
                settlement.LanguageIdentity = 80;
                settlement.PoliticalLoyalty = 20;
                settlement.AutonomyLevel = 1;
                settlement.AutonomyBufferUntilYear = 0;
            }
            keep.AutonomyLevel = 2;
            int before = world.Polities.Count;
            service.UpdateSettlements(world, 1);
            service.UpdateSettlements(world, 2);
            service.UpdateSettlements(world, 3);
            Assert.True(world.Polities.Count > before);
            Assert.Contains(world.Events, e => e.EventType == "SETTLEMENT_INDEPENDENCE");
            Assert.NotEqual(owner.Id, world.Settlements.First(s => s.Id != keep.Id && s.PolityId != owner.Id).PolityId);
        }

        private static bool IsConnected(WorldState world, System.Collections.Generic.List<int> ids)
        {
            if (ids.Count <= 1) return true;
            var set = new System.Collections.Generic.HashSet<int>(ids);
            var seen = new System.Collections.Generic.HashSet<int> { ids[0] };
            var q = new System.Collections.Generic.Queue<int>();
            q.Enqueue(ids[0]);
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

        [Fact]
        public void Coup_OccursAfterFourYearsOfVeryLowLegitimacy()
        {
            var world = Engine.NewWorld("p6-coup");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            // v1.12 补丁：政变只在存在异文化聚落且聚落数 ≥4 的政权上触发；
            // 调参后：正统性 <6 连续 10 年才政变（分裂为两国；冷却 200 年）。
            Polity polity = world.Polities.OrderBy(p => p.Id)
                .First(p => world.Settlements.Count(s => s.PolityId == p.Id) >= 4);
            var members = world.Settlements.Where(s => s.PolityId == polity.Id).OrderBy(s => s.Id).ToList();
            foreach (var settlement in members)
            {
                settlement.CultureId = polity.StateCultureId;
                settlement.LanguageIdentity = 60;
                settlement.PoliticalLoyalty = 60;
            }
            int coupCulture = world.Cultures.Select(c => c.Id).First(id => id != polity.StateCultureId);
            members.Last().CultureId = coupCulture;
            int before = world.Polities.Count;
            polity.Legitimacy = 4;
            // v1.12 再调参：正统性 <6 连续 10 年才政变；战时无和平恢复，便于构造
            polity.IsAtWar = true;
            service.UpdateSettlements(world, 1);
            service.UpdateSettlements(world, 2);
            service.UpdateSettlements(world, 3);
            service.UpdateSettlements(world, 4);
            for (int yr = 5; yr <= 9; yr++) service.UpdateSettlements(world, yr);
            Assert.DoesNotContain(world.Events, e => e.EventType == "COUP" && e.PolityId == polity.Id);
            service.UpdateSettlements(world, 10);
            Assert.Equal(before + 1, world.Polities.Count);
            Assert.Equal(50.0, polity.Legitimacy, 9);
            Assert.Contains(world.Events, e => e.EventType == "COUP" && e.PolityId == polity.Id);
        }

        [Fact]
        public void AutonomyReview_IntegratesHighLoyaltySettlement()
        {
            var world = Engine.NewWorld("p6-review");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            polity.Legitimacy = 70;
            Settlement target = world.Settlements.First(s => s.PolityId == polity.Id);
            foreach (var settlement in world.Settlements.Where(s => s.PolityId == polity.Id))
            {
                settlement.AutonomyLevel = 1;
                settlement.AutonomyBufferUntilYear = 0;
                settlement.PoliticalLoyalty = 80;
                settlement.HighLoyaltyYears = 5;
            }
            service.RunAutonomyReviews(world, 5);
            Assert.Contains(world.Events, e => e.EventType == "AUTONOMY_INTEGRATED"
                && e.PolityId == polity.Id);
            Assert.True(service.MilitaryStrength(world, polity.Id) > 0);
        }

        [Fact]
        public void DefenderAlly_JoinsWar()
        {
            var world = Engine.NewWorld("p6-ally");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            var polities = world.Polities.OrderBy(p => p.Id).Take(3).ToList();
            Polity attacker = polities[0], defender = polities[1], ally = polities[2];
            service.GetRelation(world, defender.Id, ally.Id).Alliance = true;
            service.GetRelation(world, defender.Id, ally.Id).Value = 70;
            service.DeclareWar(world, attacker, defender, 1, "TEST");
            War war = world.Wars.Single();
            Assert.Contains(world.WarParticipants, p => p.WarId == war.Id
                && p.PolityId == ally.Id && p.Side == "Defender" && p.Active);
        }

        [Fact]
        public void LanguageCasusBelli_RequiresTwoYearsOfPressureAndEstrangement()
        {
            var world = Engine.NewWorld(new NewWorldOptions
            {
                Seed = "p7-language-casus",
                EnablePolitics = true
            });
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            Polity ruler = world.Polities.OrderBy(p => p.Id).First();
            Polity claimant = world.Polities.First(p => p.Id != ruler.Id
                && p.StateCultureId != ruler.StateCultureId);
            Settlement settlement = world.Settlements.First(s => s.PolityId == ruler.Id);
            settlement.CultureId = claimant.StateCultureId;
            settlement.LanguageIdentity = 70;
            settlement.PoliticalLoyalty = 30;
            world.PolityLanguageActions.Add(new PolityLanguageAction
            {
                Id = world.NextLanguageActionId++,
                PolityId = ruler.Id,
                Type = PolityLanguageActionType.OfficialSchool,
                TargetSettlementId = settlement.Id,
                StartYear = 0,
                State = PolityLanguageActionState.Active,
                AnnualLegitimacyCost = 1
            });
            int meaning = world.Meanings.First(m => m.IsCore).Id;
            var standard = world.Lexicon.First(e => e.SettlementId == ruler.OfficialStandardSettlementId
                && e.MeaningId == meaning);
            standard.CurrentForm = "zzz";
            service.UpdateLanguageCasusBellis(world, 1);
            Assert.DoesNotContain(world.CasusBellis, c => c.Type == "LANGUAGE_CASUS_BELLI");
            service.UpdateLanguageCasusBellis(world, 2);
            Assert.Contains(world.CasusBellis, c => c.Type == "LANGUAGE_CASUS_BELLI"
                && c.ClaimantPolityId != ruler.Id && c.TargetPolityId == ruler.Id);
            Assert.Contains(world.Events, e => e.EventType == "LANGUAGE_CASUS_BELLI");
        }

        [Fact]
        public void Mistranslation_OccursOnLowIntelligibilityRoute_AndLowersRelation()
        {
            var world = Engine.NewWorld("p7-mistranslation");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            Route route = world.Routes.First(r =>
            {
                var a = world.Settlements.First(s => s.Id == r.FromSettlementId);
                var b = world.Settlements.First(s => s.Id == r.ToSettlementId);
                return a.PolityId != b.PolityId && world.Polities.Any(p => p.Status == PolityStatus.Active && p.Id == a.PolityId)
                    && world.Polities.Any(p => p.Status == PolityStatus.Active && p.Id == b.PolityId);
            });
            Settlement to = world.Settlements.First(s => s.Id == route.ToSettlementId);
            foreach (var entry in world.Lexicon.Where(e => e.SettlementId == to.Id))
            {
                entry.CurrentForm = "zzz";
                entry.FormTokens = new System.Collections.Generic.List<string> { "z" };
            }
            route.Passability = 0.8;
            var aSettlement = world.Settlements.First(s => s.Id == route.FromSettlementId);
            var relation = world.PolityRelations.FirstOrDefault(r =>
                (r.PolityAId == aSettlement.PolityId && r.PolityBId == to.PolityId)
                || (r.PolityAId == to.PolityId && r.PolityBId == aSettlement.PolityId));
            double before = relation == null ? 0 : relation.Value;
            for (int year = 1; year <= 400 && route.Tension <= 0; year++)
                service.UpdateRelationsAndFriction(world, year);
            Assert.Contains(world.Events, e => e.EventType == "MISTRANSLATION");
            Assert.True(route.Tension > 0);
            Assert.True(route.TensionUntilYear.HasValue);
            if (relation != null) Assert.True(relation.Value <= before);
        }

        [Fact]
        public void Suppression_WarnsThenSeizesHouse_AndLowersStanding()
        {
            var world = Engine.NewWorld(new NewWorldOptions
            {
                Seed = "p7-suppress",
                EnablePolitics = true
            });
            world.PoliticsEnabled = true;
            var schools = new SchoolService(Engine.Config);
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            polity.Legitimacy = 60;
            // v1.13：账本重标定后，镇压要有“收益大于代价”的场面才值得：
            // 选该政权内与官方标准差异最大的聚落（deviation 大）、学派支持成规模（90）而名望不高（25，反弹代价小）。
            Settlement site = world.Settlements.Where(p => p.PolityId == polity.Id)
                .OrderBy(p => PolityGovernanceService.OfficialMatchRate(world, p)).ThenBy(p => p.Id).First();
            site.LanguageIdentity = 65;
            School school = schools.CreateAiSchool(world, DoctrineCode.BaoYu, site.Id);
            school.Standing = 25;
            schools.AddOrSetSupport(world, school.Id, site.Id, 90);
            service.RunLanguageAdministration(world, 5);
            Assert.Contains(world.Events, e => e.EventType == "SUPPRESSION_WARNING");
            Assert.Contains(world.Houses, h => h.SchoolId == school.Id && h.PendingSeizureYear == 6);
            double before = school.Standing;
            service.SettleSuppressions(world, 6);
            Assert.Contains(world.Houses, h => h.SchoolId == school.Id && h.State == HouseState.Seized);
            Assert.True(school.Standing < before);
            Assert.Contains(world.Events, e => e.EventType == "SCHOOL_SUPPRESSED");
        }

        [Fact]
        public void LowIntegration_IssuesLanguageDelegation_ToEligibleSchool()
        {
            var world = Engine.NewWorld(new NewWorldOptions
            {
                Seed = "p7-delegation",
                EnablePolitics = true
            });
            world.PoliticsEnabled = true;
            var schools = new SchoolService(Engine.Config);
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            Settlement site = world.Settlements.First(p => p.PolityId == polity.Id);
            site.LinguisticIntegration = 0.40;
            School school = schools.CreateAiSchool(world, DoctrineCode.TongWen, site.Id);
            school.Standing = 60;
            schools.AddOrSetSupport(world, school.Id, site.Id, 20);
            service.RunLanguageAdministration(world, 5);
            Assert.Contains(world.AppointmentOffers, o => o.SchoolId == school.Id
                && o.PolityId == polity.Id && o.State == "Pending");
            Assert.Contains(world.Events, e => e.EventType == "LANGUAGE_DELEGATION");
        }

        [Fact]
        public void CultureReview_DoesNotCreateCourtSchool_v113()
        {
            // v1.13：政权不能自己生成学派（扶植宫廷学派已移除）。
            var world = Engine.NewWorld(new NewWorldOptions
            {
                Seed = "p7-court-school",
                EnablePolitics = true
            });
            var service = new PoliticsYearService(Engine.Config);
            service.RunCultureReview(world, 10);
            Assert.DoesNotContain(world.Events, e => e.EventType == "COURT_SCHOOL_FOUNDED");
        }

        [Fact]
        public void OrthographyLock_BlocksOfficialWords_ButNotAutonomousSettlement()
        {
            var world = Engine.NewWorld("p7-orthography");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            Settlement settlement = world.Settlements.First(s => s.PolityId == polity.Id);
            world.PolityLanguageActions.Add(new PolityLanguageAction
            {
                Id = world.NextLanguageActionId++,
                PolityId = polity.Id,
                Type = PolityLanguageActionType.Orthography,
                StartYear = 5,
                State = PolityLanguageActionState.Active,
                AnnualLegitimacyCost = 2
            });
            world.OrthographyLocks.Add(new OrthographyLock
            {
                Id = world.NextOrthographyLockId++,
                PolityId = polity.Id,
                MeaningId = 1,
                LockedYear = 5,
                State = "Active"
            });
            var modifiers = new LanguageModifiers();
            service.AddLanguageModifiers(world, modifiers);
            Assert.True(modifiers.IsMeaningLocked(settlement.Id, 1));
            settlement.AutonomyLevel = 2;
            Assert.False(modifiers.IsMeaningLocked(settlement.Id, 1));
        }

        [Fact]
        public void OfficialSchool_AndBilingualAdmin_HaveModifierEffects()
        {
            var world = Engine.NewWorld("p7-admin");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            Settlement a = world.Settlements.First(s => s.PolityId == polity.Id);
            Settlement b = world.Settlements.Last(s => s.PolityId == polity.Id);
            world.PolityLanguageActions.Add(new PolityLanguageAction
            {
                Id = world.NextLanguageActionId++, PolityId = polity.Id,
                Type = PolityLanguageActionType.OfficialSchool, TargetSettlementId = a.Id,
                State = PolityLanguageActionState.Active, AnnualLegitimacyCost = 1
            });
            world.PolityLanguageActions.Add(new PolityLanguageAction
            {
                Id = world.NextLanguageActionId++, PolityId = polity.Id,
                Type = PolityLanguageActionType.BilingualAdmin, TargetSettlementId = a.Id,
                State = PolityLanguageActionState.Active, AnnualLegitimacyCost = 1
            });
            var modifiers = new LanguageModifiers();
            service.AddLanguageModifiers(world, modifiers);
            Assert.Equal(0.3, modifiers.InnovationFor(a.Id));
            Assert.Contains(a.Id, modifiers.StandardizationSettlements);
            var actions = new SchoolActionService(Engine.Config, new SchoolService(Engine.Config));
            Assert.Equal(10.0, actions.EffectiveIntelligibilityBonus(world, a.Id, b.Id));
        }

        [Fact]
        public void LanguageAdministration_StartsAtFiveYearWindow_AndChargesCost()
        {
            var world = Engine.NewWorld("p7-admin-ai");
            world.PoliticsEnabled = true;
            world.Settlements[0].LinguisticIntegration = 0.40;
            var service = new PoliticsYearService(Engine.Config);
            service.RunLanguageAdministration(world, 5);
            var action = world.PolityLanguageActions.First(a => a.State == PolityLanguageActionState.Active);
            Polity polity = world.Polities.First(p => p.Id == action.PolityId);
            double before = polity.Legitimacy;
            double cost = action.AnnualLegitimacyCost;
            Assert.True(cost > 0);
            service.SettleLanguageAdministrationCosts(world, 5);
            Assert.True(polity.Legitimacy < before);
        }

        [Fact]
        public void CulturalAssimilation_MovesAffinityAndKeepsSumAtOneHundred()
        {
            var world = Engine.NewWorld("p7-assimilation");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            Settlement settlement = world.Settlements.First(s => s.PolityId == polity.Id);
            int other = world.Cultures.First(c => c.Id != polity.StateCultureId).Id;
            settlement.CultureId = other;
            settlement.CulturalAffinities = new System.Collections.Generic.Dictionary<int, double>();
            foreach (var culture in world.Cultures)
                settlement.CulturalAffinities[culture.Id] = culture.Id == other ? 100 : 0;
            polity.CulturalPolicy = CulturalPolicy.Assimilate;
            double before = settlement.CulturalAffinities[other];
            service.UpdateCulture(world, 1);
            Assert.True(settlement.CulturalAffinities[other] < before);
            Assert.True(settlement.CulturalAffinities[polity.StateCultureId] > 0);
            Assert.Equal(100.0, settlement.CulturalAffinities.Values.Sum(), 9);
        }

        [Fact]
        public void CultureShift_OccursAfterThreeYearsAndDoesNotRewriteLexicon()
        {
            var world = Engine.NewWorld("p7-shift");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            Settlement settlement = world.Settlements.First(s => s.PolityId == polity.Id);
            int other = world.Cultures.First(c => c.Id != polity.StateCultureId).Id;
            settlement.CultureId = other;
            settlement.CulturalAffinities = new System.Collections.Generic.Dictionary<int, double>();
            foreach (var culture in world.Cultures)
                settlement.CulturalAffinities[culture.Id] =
                    culture.Id == other ? 20 : culture.Id == polity.StateCultureId ? 80 : 0;
            string lexicon = string.Join("|", world.Lexicon.Where(e => e.SettlementId == settlement.Id)
                .OrderBy(e => e.MeaningId).Select(e => e.CurrentForm));
            service.UpdateCulture(world, 1);
            service.UpdateCulture(world, 2);
            service.UpdateCulture(world, 3);
            Assert.Equal(polity.StateCultureId, settlement.CultureId);
            Assert.Contains(world.Events, e => e.EventType == "CULTURE_SHIFT"
                && e.SettlementId == settlement.Id);
            Assert.Equal(lexicon, string.Join("|", world.Lexicon.Where(e => e.SettlementId == settlement.Id)
                .OrderBy(e => e.MeaningId).Select(e => e.CurrentForm)));
        }

        [Fact]
        public void LowLinguisticIntegration_ReducesLegitimacyAfterThreeYears()
        {
            var world = Engine.NewWorld("p7-low-lang");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            Settlement standard = world.Settlements.First(s => s.Id == polity.OfficialStandardSettlementId);
            Route link = world.Routes.FirstOrDefault(r =>
                (r.FromSettlementId == standard.Id && world.Settlements.Any(s => s.Id == r.ToSettlementId && s.PolityId == polity.Id))
                || (r.ToSettlementId == standard.Id && world.Settlements.Any(s => s.Id == r.FromSettlementId && s.PolityId == polity.Id)));
            Settlement target;
            if (link != null)
            {
                int otherId = link.FromSettlementId == standard.Id ? link.ToSettlementId : link.FromSettlementId;
                target = world.Settlements.First(s => s.Id == otherId);
                link.Passability = 0.20;
                link.InfraBonus = 0;
            }
            else
            {
                target = world.Settlements.First(s => s.PolityId == polity.Id && s.Id != standard.Id);
            }
            target.LowLinguisticYears = 3;
            polity.Legitimacy = 70;
            service.UpdateSettlements(world, 10);
            Assert.True(target.LowLinguisticYears >= 3);
            Assert.True(polity.Legitimacy < 70);
        }

        [Fact]
        public void TreatyRelations_FeedLanguagePoliticalCoefficient()
        {
            var world = Engine.NewWorld("p7-treaty");
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            // v1.13：政权数/布局变化后，前两个政权不一定直接相邻——改为找第一对"有直接路相连"的政权
            Polity a = null, b = null; Route route = null;
            var bySid = world.Settlements.ToDictionary(s => s.Id, s => s);
            foreach (var r in world.Routes)
            {
                int pa = bySid[r.FromSettlementId].PolityId, pb = bySid[r.ToSettlementId].PolityId;
                if (pa == pb) continue;
                a = world.Polities.First(x => x.Id == pa);
                b = world.Polities.First(x => x.Id == pb);
                route = r; break;
            }
            Assert.NotNull(route);
            var modifiers = new LinguaTide.Engine.Language.LanguageModifiers();
            service.GetRelation(world, a.Id, b.Id).TradeAgreement = true;
            service.GetRelation(world, a.Id, b.Id).CultureAgreement = true;
            service.AddLanguageModifiers(world, modifiers);
            Assert.Equal(0.9, modifiers.PoliticalCoefficientFor(world, route), 9);
            Assert.Equal(1.2, modifiers.TreatyMultiplierFor(world, route), 9);
        }

        [Fact]
        public void CultureReview_CanAdoptCanon()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions
            {
                Seed = "p7-adopt",
                PlayerDoctrine = DoctrineCode.TongWen,
                EnablePolitics = true
            });
            world.PoliticsEnabled = true;
            var schools = new SchoolService(engine.Config);
            School player = schools.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            Polity polity = world.Polities.First(p => p.Id == start.PolityId);
            schools.ChangeStanding(world, player, 30);
            foreach (var settlement in world.Settlements.Where(s => s.PolityId == polity.Id))
                schools.AddOrSetSupport(world, player.Id, settlement.Id, 80);
            // v1.13：国家学派需要“被政权接纳（≥20）+ 正统性 ≥50”——给足条件
            polity.Legitimacy = 70;
            schools.ChangePolityRelation(world, player.Id, polity.Id, +30, 0, "测试：先建立合作关系");
            new PoliticsYearService(engine.Config).RunCultureReview(world, 10);
            Assert.Equal(player.Id, polity.AdoptedSchoolId);
            Assert.True(polity.StateSchoolSince == 10);
            Assert.Contains(world.Events, e => e.EventType == "STATE_SCHOOL_ESTABLISHED");
        }

        [Fact]
        public void B0Politics_ProducesWarsAndKeepsSeveralPolities()
        {
            var engine = new SimulationEngine();
            var world = engine.NewWorld(new NewWorldOptions
            {
                Seed = "b0-politics-9",
                EnablePolitics = true
            });
            engine.AdvanceYears(world, 200);
            int active = world.Polities.Count(p => p.Status == PolityStatus.Active);
            Assert.True(active >= 2, "存活政权应不少于 2");
            Assert.NotEmpty(world.Wars);
            Assert.Contains(world.Events, e => e.EventType == "WAR_DECLARED");
            Assert.Contains(world.Events, e => e.EventType == "WAR_BATTLE");
            Assert.Contains(world.Events, e => e.EventType == "WAR_ENDED");
            Assert.Contains(world.AIDecisionLogs, l => l.StageCode == "WAR_TARGET");
            Assert.Contains(world.AIDecisionLogs, l => l.StageCode == "DIPLOMACY");
            Assert.All(world.Settlements, p => Assert.InRange(p.Tension, 0, 1));
            Assert.Contains(world.Events, e => e.EventType == "SETTLEMENT_CEDED"
                || e.EventType == "VASSALIZED"
                || e.EventType == "POLITY_COLLAPSED"
                || e.EventType == "PEACE_TERMS_SIGNED");
        }
    }
}
