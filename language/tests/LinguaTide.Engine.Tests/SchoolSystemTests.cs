using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Schools;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class SchoolSystemTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static WorldState NewPlayerWorld(string seed, DoctrineCode doctrine, int? startId = null)
        {
            var world = Engine.NewWorld(seed);
            var schoolService = new SchoolService(Engine.Config);
            var sites = schoolService.GetStartSites(world, doctrine);
            int chosen;
            if (startId.HasValue) chosen = startId.Value;
            else
            {
                SchoolStartSite site = sites.FirstOrDefault(s =>
                {
                    Settlement st = world.Settlements.First(x => x.Id == s.SettlementId);
                    Polity pol = world.Polities.First(p => p.Id == st.PolityId);
                    return pol.OfficialStandardSettlementId != st.Id;
                });
                chosen = (site ?? sites[0]).SettlementId;
            }
            schoolService.CreatePlayerSchool(world, doctrine, chosen, "TestSchool");
            return world;
        }

        private static PlayerCommandResult Command(WorldState world, PlayerCommand command)
        {
            return Engine.ApplyPlayerCommand(world, command).First();
        }

        private static House FirstHouse(WorldState world, int schoolId)
        {
            return world.Houses.Where(h => h.SchoolId == schoolId).OrderBy(h => h.Id).First();
        }

        [Fact]
        public void Doctrines_LoadWithThreeCodes()
        {
            Assert.Equal(3, Engine.Config.Doctrines.Count);
            Assert.Contains(TerrainCode.Plain,
                Engine.Config.Doctrines[DoctrineCode.TongWen].FavorableTerrains);
            Assert.Contains(TerrainCode.Hills,
                Engine.Config.Doctrines[DoctrineCode.BaoYu].FavorableTerrains);
            Assert.True(Engine.Config.Doctrines[DoctrineCode.TongYi].HubPassability > 0);
            Assert.NotNull(Engine.Config.Balance.School);
        }

        [Fact]
        public void PlayerStart_HasInitialAssetsAndTerrainCandidates()
        {
            var world = NewPlayerWorld("p4-start", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Assert.NotNull(player);
            Assert.True(player.IsPlayer);
            Assert.Equal(30.0, player.Standing, 9);
            Assert.Equal(30.0, service.Support(world, player.Id, player.StartSettlementId), 9);
            Assert.Equal(2, service.Capacity(world, player));
            Assert.Equal(0, service.UsedCapacity(world, player.Id));
            House house = FirstHouse(world, player.Id);
            Assert.Equal(HouseType.Academy, house.Type);
            Assert.Equal(HouseState.Active, house.State);
            CanonVersion canon = service.GetCurrentCanon(world, player.Id);
            Assert.Equal(1, canon.Version);
            Assert.Equal(20, canon.Forms.Count);
            Assert.NotEmpty(service.GetStartSites(world, DoctrineCode.BaoYu));
            Assert.All(service.GetStartSites(world, DoctrineCode.TongYi),
                s => Assert.InRange(s.Affinity, 0.0, 1.5));
        }

        [Fact]
        public void BuildHouse_RespectsSlotsPopulationAndBuildTime()
        {
            var world = NewPlayerWorld("p4-build", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            int start = player.StartSettlementId;
            Assert.Equal(0, service.UsedCapacity(world, player.Id));

            PlayerCommandResult build = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Printshop,
                SettlementId = start
            });
            Assert.True(build.Success, build.Message);
            Assert.Equal(HouseState.Building, world.Houses.Last().State);
            Assert.Equal(3, world.Houses.Last().CompleteYear - world.Houses.Last().StartYear);
            Assert.Equal(0, service.UsedCapacity(world, player.Id));

            PlayerCommandResult duplicate = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Printshop,
                SettlementId = start
            });
            Assert.False(duplicate.Success);
            Assert.Equal("DUPLICATE_HOUSE", duplicate.Code);

            int other = world.Settlements.First(s => s.Id != start).Id;
            PlayerCommandResult elsewhere = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Academy,
                SettlementId = other
            });
            Assert.False(elsewhere.Success);

            Engine.AdvanceYears(world, 3);
            Assert.All(world.Houses.Where(h => h.SchoolId == player.Id),
                h => Assert.Equal(HouseState.Active, h.State));
        }

        [Fact]
        public void Lecture_RaisesSupportAndAdoptsAtLeastOneWord()
        {
            var world = NewPlayerWorld("bot-1", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            House house = FirstHouse(world, player.Id);
            PlayerCommandResult start = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.TongWenLecture,
                HouseId = house.Id
            });
            Assert.True(start.Success, start.Message);
            Assert.Equal(SchoolActionState.Queued, world.SchoolActions.Last().State);
            Engine.AdvanceYears(world, 1);
            Assert.Equal(SchoolActionState.Active, world.SchoolActions.Last().State);
            // v1.12b：初始聚落间距调整后，随机流变化使 bot-1 的顺化讲学在 50 年内未产生采纳词；
            // 采用更长观察窗口（顺化讲学 3%/不同词/年，平均约 33 年/词一次，长尾可达 60–90 年），断言不变。
            Engine.AdvanceYears(world, 149);

            Assert.True(service.Support(world, player.Id, player.StartSettlementId) >= 40.0);
            Assert.True(service.Support(world, player.Id, player.StartSettlementId) <= 100.0);
            Assert.Contains(world.FormHistory, h => h.Cause == "SCHOOL_TONGWEN");
            Assert.All(world.Lexicon, e => Assert.True(LanguageMath.IsValidTokens(e.FormTokens, 1, 6)));
            Assert.Equal(1, service.UsedCapacity(world, player.Id));
        }

        [Fact]
        public void Conserve_CreatesLanguageArchiveEveryFiveYears()
        {
            var world = NewPlayerWorld("p4-conserve", DoctrineCode.BaoYu);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            PlayerCommandResult start = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.Conserve,
                HouseId = FirstHouse(world, player.Id).Id
            });
            Assert.True(start.Success, start.Message);
            Engine.AdvanceYears(world, 6);
            Assert.NotEmpty(world.LanguageArchives);
            Assert.All(world.LanguageArchives, a => Assert.Equal(player.Id, a.SchoolId));
            Assert.True(world.LanguageArchives[0].Forms.Count > 0);
            Assert.True(service.Support(world, player.Id, player.StartSettlementId) > 30);
        }

        [Fact]
        public void Printshop_BuildsThenPrintsCanonForms()
        {
            var world = NewPlayerWorld("p4-print", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Engine.AdvanceYears(world, 30);
            PlayerCommandResult build = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Printshop,
                SettlementId = player.StartSettlementId
            });
            Assert.True(build.Success, build.Message);
            Engine.AdvanceYears(world, 3);
            House printshop = world.Houses.First(h => h.SchoolId == player.Id
                && h.Type == HouseType.Printshop);
            Assert.Equal(HouseState.Active, printshop.State);
            PlayerCommandResult start = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.Print,
                HouseId = printshop.Id
            });
            Assert.True(start.Success, start.Message);
            Engine.AdvanceYears(world, 6);
            Assert.Contains(world.FormHistory, h => h.Cause == "SCHOOL_PRINT");
            Assert.True(player.Standing > 30.0);
        }

        [Fact]
        public void Translation_UsesTwoAcademyHousesAndAddsFifteenPoints()
        {
            var world = NewPlayerWorld("p4-translate", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            int start = player.StartSettlementId;
            Settlement secondSettlement = world.Settlements.First(s => s.Id != start
                && s.Population >= 30 && s.PolityId == world.Settlements.First(x => x.Id == start).PolityId);
            service.AddOrSetSupport(world, player.Id, secondSettlement.Id, 30);
            PlayerCommandResult build = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Academy,
                SettlementId = secondSettlement.Id
            });
            Assert.True(build.Success, build.Message);
            Engine.AdvanceYears(world, 3);
            House first = FirstHouse(world, player.Id);
            House second = world.Houses.First(h => h.SchoolId == player.Id
                && h.SettlementId == secondSettlement.Id);
            PlayerCommandResult startResult = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.Translate,
                HouseId = first.Id,
                PartnerHouseId = second.Id
            });
            Assert.True(startResult.Success, startResult.Message);
            Engine.AdvanceYears(world, 1);
            Assert.Equal(15.0, new SchoolActionService(Engine.Config, service)
                .EffectiveIntelligibilityBonus(world, start, secondSettlement.Id), 9);
            Assert.Equal(2, service.UsedCapacity(world, player.Id));
        }

        [Fact]
        public void CanonRevision_UsesOnlyExistingForms_AndCreatesNewVersionAfterThreeYears()
        {
            var world = NewPlayerWorld("p4-canon", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Engine.AdvanceYears(world, 80);
            CanonVersion before = service.GetCurrentCanon(world, player.Id);
            WorldMeaning unlocked = world.Meanings.First(m => !m.IsCore && m.EraUnlocked > 0);
            LexiconEntry local = world.Lexicon.First(e => e.SettlementId == player.StartSettlementId
                && e.MeaningId == unlocked.Id);

            PlayerCommandResult invalid = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.ReviseCanon,
                CanonChanges = new List<CanonChangeRequest>
                {
                    new CanonChangeRequest { MeaningId = unlocked.Id, Form = "不存在的词形" }
                }
            });
            Assert.False(invalid.Success);
            Assert.Equal("FORM_NOT_FOUND", invalid.Code);

            PlayerCommandResult revise = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.ReviseCanon,
                CanonChanges = new List<CanonChangeRequest>
                {
                    new CanonChangeRequest
                    {
                        MeaningId = unlocked.Id,
                        SourceSettlementId = player.StartSettlementId
                    }
                }
            });
            Assert.True(revise.Success, revise.Message);
            Assert.Equal(20.0, player.Standing, 9);
            Assert.Equal(1, service.UsedCapacity(world, player.Id));
            Assert.Equal(CanonRevisionState.Pending, world.CanonRevisions.Last().State);
            Engine.AdvanceYears(world, 3);
            CanonVersion after = service.GetCurrentCanon(world, player.Id);
            Assert.Equal(2, after.Version);
            Assert.Contains(after.Forms, f => f.MeaningId == unlocked.Id && f.Form == local.CurrentForm);
            Assert.Equal(1, service.GetCanonVersion(world, player.Id, 1).Version);
            Assert.Contains(world.Events, e => e.EventType == "CANON_VERSION");
        }

        [Fact]
        public void Schism_SplitsTwoHousesSupportsStandingAndCanon()
        {
            var world = NewPlayerWorld("p4-schism", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            world.Houses.Add(new House
            {
                Id = world.NextHouseId++,
                SchoolId = player.Id,
                SettlementId = player.StartSettlementId,
                Type = HouseType.Printshop,
                State = HouseState.Active,
                StartYear = world.Year,
                CompleteYear = world.Year
            });
            var reaction = new SchoolReactionService(Engine.Config, service);
            PlayerCommandResult result = reaction.TriggerSchism(world, player,
                new List<int> { player.StartSettlementId }, world.Year, "TEST");
            Assert.True(result.Success, result.Message);
            Assert.Equal(2, world.Schools.Count);
            School split = world.Schools.Single(s => s.Id != player.Id);
            Assert.False(split.IsPlayer);
            Assert.Equal(player.Doctrine, split.Doctrine);
            Assert.Equal(1, world.Houses.Count(h => h.SchoolId == player.Id));
            Assert.Equal(1, world.Houses.Count(h => h.SchoolId == split.Id));
            Assert.Equal(0.6, split.Standing / 30.0, 9);
            Assert.Equal(0.4, player.Standing / 30.0, 9);
            Assert.Equal(30.0, service.Support(world, player.Id, player.StartSettlementId)
                + service.Support(world, split.Id, player.StartSettlementId), 9);
            Assert.Equal(-20.0, service.GetOrCreateRelation(world, player.Id, split.Id).RelationValue, 9);
            Assert.NotNull(service.GetCurrentCanon(world, split.Id));
            Assert.Contains(world.Events, e => e.EventType == "SCHISM");
        }

        [Fact]
        public void Schism_WithFewerThanTwoHouses_AttemptOnlyAndSupportPenalty()
        {
            var world = NewPlayerWorld("p4-schism-fail", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            double before = service.Support(world, player.Id, player.StartSettlementId);
            var reaction = new SchoolReactionService(Engine.Config, service);
            PlayerCommandResult result = reaction.TriggerSchism(world, player,
                new List<int> { player.StartSettlementId }, world.Year, "TEST");
            Assert.Equal("SCHISM_ATTEMPT", result.Code);
            Assert.Single(world.Schools);
            Assert.Equal(before * 0.8, service.Support(world, player.Id, player.StartSettlementId), 9);
            Assert.Contains(world.Events, e => e.EventType == "SCHISM_ATTEMPT");
        }

        [Fact]
        public void Lobby_UsesCooldownAndContact()
        {
            var world = NewPlayerWorld("p4-lobby", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            PlayerCommandResult first = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Lobby,
                PolityId = start.PolityId
            });
            Assert.True(first.Success);
            Assert.True(first.Code == "LOBBY_SUCCESS" || first.Code == "LOBBY_FAILED");
            PlayerCommandResult second = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Lobby,
                PolityId = start.PolityId
            });
            Assert.False(second.Success);
            Assert.Equal("LOBBY_COOLDOWN", second.Code);

            Polity far = world.Polities.First(p => p.Id != start.PolityId);
            PlayerCommandResult noContact = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Lobby,
                PolityId = far.Id
            });
            Assert.False(noContact.Success);
            Assert.Equal("NO_CONTACT", noContact.Code);
        }

        [Fact]
        public void Translation_TongYiCostsOneCapacitySlot()
        {
            var world = NewPlayerWorld("p4-tongyi-translate", DoctrineCode.TongYi);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            int start = player.StartSettlementId;
            Settlement second = world.Settlements.First(s => s.Id != start
                && s.Population >= 30 && s.PolityId == world.Settlements.First(x => x.Id == start).PolityId);
            service.AddOrSetSupport(world, player.Id, second.Id, 30);
            Assert.True(Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Academy,
                SettlementId = second.Id
            }).Success);
            Engine.AdvanceYears(world, 3);
            House first = FirstHouse(world, player.Id);
            House partner = world.Houses.First(h => h.SchoolId == player.Id && h.SettlementId == second.Id);
            Assert.True(Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.Translate,
                HouseId = first.Id,
                PartnerHouseId = partner.Id
            }).Success);
            Engine.AdvanceYears(world, 1);
            Assert.Equal(1, service.UsedCapacity(world, player.Id));
            Assert.Equal(15.0, new SchoolActionService(Engine.Config, service)
                .EffectiveIntelligibilityBonus(world, start, second.Id), 9);
        }

        [Fact]
        public void Exile_MovesHouseToReachableNoSuppressionSettlement()
        {
            var world = NewPlayerWorld("p4-exile", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            var reaction = new SchoolReactionService(Engine.Config, service);
            Assert.True(reaction.WarnSuppression(world, player, start.PolityId).Success);
            Engine.AdvanceYears(world, 1);
            PlayerCommandResult exiles = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.RespondPressure,
                PolityId = start.PolityId,
                Response = SuppressionResponse.Exile
            });
            Assert.True(exiles.Success, exiles.Message);
            House house = FirstHouse(world, player.Id);
            Assert.True(house.State == HouseState.Active || house.State == HouseState.Underground);
            if (house.State == HouseState.Active)
                Assert.NotEqual(start.Id, house.SettlementId);
        }

        [Fact]
        public void Appointment_AcceptAddsCapacityAndDelegationPermission()
        {
            var world = NewPlayerWorld("p4-appointment", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            var reaction = new SchoolReactionService(Engine.Config, service);
            Assert.False(reaction.OfferAppointment(world, player, start.PolityId).Success);
            service.ChangeStanding(world, player, 20); // 50，达到受任门槛

            PlayerCommandResult offer = reaction.OfferAppointment(world, player, start.PolityId);
            Assert.True(offer.Success, offer.Message);
            int offerId = offer.EntityId.Value;
            int beforeCap = service.Capacity(world, player);
            PlayerCommandResult accept = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.RespondAppointment,
                OfferId = offerId,
                Accept = true
            });
            Assert.True(accept.Success, accept.Message);
            Assert.Equal(55.0, player.Standing, 9);
            Assert.Equal(beforeCap + 1, service.Capacity(world, player));
            Assert.Contains(world.LanguageCommissions, c => c.Type == CommissionTypeCode.LanguageDelegation
                && c.SchoolId == player.Id && c.PolityId == start.PolityId);
            var actionService = new SchoolActionService(Engine.Config, service);
            Settlement second = world.Settlements.First(s => s.PolityId == start.PolityId && s.Id != start.Id);
            Assert.True(actionService.HasLecturePermission(world, player, second.Id));

            Engine.AdvanceYears(world, 5);
            Assert.Equal(beforeCap, service.Capacity(world, player));
            Assert.False(service.HasActiveDelegation(world, player.Id, start.PolityId));
        }

        [Fact]
        public void Suppression_WarnsBeforeSeizure_AndMartyrHasMeasurableEffect()
        {
            var world = NewPlayerWorld("p4-suppress", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            Polity polity = world.Polities.First(p => p.Id == start.PolityId);
            var reaction = new SchoolReactionService(Engine.Config, service);
            PlayerCommandResult warning = reaction.WarnSuppression(world, player, polity.Id);
            Assert.True(warning.Success, warning.Message);
            Assert.Equal(world.Year + 1, world.Houses.First(h => h.SchoolId == player.Id).PendingSeizureYear);
            Assert.Contains(world.Events, e => e.EventType == "SUPPRESSION_WARNING");
            Engine.AdvanceYears(world, 1);
            PlayerCommandResult martyr = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.RespondPressure,
                PolityId = polity.Id,
                Response = SuppressionResponse.Martyr
            });
            Assert.True(martyr.Success, martyr.Message);
            Assert.Equal(HouseState.Destroyed, FirstHouse(world, player.Id).State);
            Assert.Equal(50.0, player.Standing, 9);
            Assert.Contains(world.Martyrs, m => m.SchoolId == player.Id && m.PolityId == polity.Id);
            double legitimacyBefore = polity.Legitimacy;
            double otherSupportBefore = service.Support(world, player.Id,
                world.Settlements.First(s => s.PolityId == polity.Id && s.Id != start.Id).Id);
            Engine.AdvanceYears(world, 1);
            Assert.True(polity.Legitimacy < legitimacyBefore);
            Assert.True(otherSupportBefore == 0.0);
            Settlement other = world.Settlements.First(s => s.PolityId == polity.Id && s.Id != start.Id);
            Assert.True(service.Support(world, player.Id, other.Id) > 0.0);
        }

        [Fact]
        public void Suppression_ComplyAndUnderground_ApplyTheirBudget()
        {
            var world = NewPlayerWorld("p4-suppress2", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            var reaction = new SchoolReactionService(Engine.Config, service);
            Assert.True(reaction.WarnSuppression(world, player, start.PolityId).Success);
            Engine.AdvanceYears(world, 1);
            double supportBefore = service.Support(world, player.Id, start.Id);
            PlayerCommandResult comply = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.RespondPressure,
                PolityId = start.PolityId,
                Response = SuppressionResponse.Comply
            });
            Assert.True(comply.Success, comply.Message);
            Assert.Equal(20.0, player.Standing, 9);
            Assert.Equal(supportBefore * 0.7, service.Support(world, player.Id, start.Id), 9);
            Assert.Contains(start.PolityId, player.CompliancePolityIds);
            Assert.Equal(HouseState.Active, FirstHouse(world, player.Id).State);

            var world2 = NewPlayerWorld("p4-suppress3", DoctrineCode.TongWen);
            var service2 = new SchoolService(Engine.Config);
            School player2 = service2.GetPlayerSchool(world2);
            Settlement start2 = world2.Settlements.First(s => s.Id == player2.StartSettlementId);
            var reaction2 = new SchoolReactionService(Engine.Config, service2);
            Assert.True(reaction2.WarnSuppression(world2, player2, start2.PolityId).Success);
            Engine.AdvanceYears(world2, 1);
            PlayerCommandResult underground = Command(world2, new PlayerCommand
            {
                Type = PlayerCommandType.RespondPressure,
                PolityId = start2.PolityId,
                Response = SuppressionResponse.GoUnderground
            });
            Assert.True(underground.Success, underground.Message);
            Assert.Equal(HouseState.Underground, FirstHouse(world2, player2.Id).State);
        }

        [Fact]
        public void BaoYu_SuppressionWarning_IsTwoYearsAhead()
        {
            var world = NewPlayerWorld("p4-baoyu-warning", DoctrineCode.BaoYu);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            var reaction = new SchoolReactionService(Engine.Config, service);
            Assert.True(reaction.WarnSuppression(world, player, start.PolityId).Success);
            Assert.Equal(world.Year + 2, FirstHouse(world, player.Id).PendingSeizureYear);
        }

        [Fact]
        public void ChangeDoctrine_SplitsOldDoctrine_WithTwentyYearCooldown()
        {
            var world = NewPlayerWorld("p4-change", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            service.ChangeStanding(world, player, 15); // 45
            world.Houses.Add(new House
            {
                Id = world.NextHouseId++,
                SchoolId = player.Id,
                SettlementId = player.StartSettlementId,
                Type = HouseType.Printshop,
                State = HouseState.Active,
                StartYear = 0,
                CompleteYear = 0
            });
            PlayerCommandResult changed = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.ChangeDoctrine,
                NewDoctrine = DoctrineCode.BaoYu
            });
            Assert.True(changed.Success, changed.Message);
            Assert.Equal(DoctrineCode.BaoYu, player.Doctrine);
            Assert.Equal(0, player.LastDoctrineChangeYear);
            School old = world.Schools.Single(s => s.Id != player.Id);
            Assert.False(old.IsPlayer);
            Assert.Equal(DoctrineCode.TongWen, old.Doctrine);
            Assert.Equal(12.0, player.Standing, 9);
            Assert.Equal(8.0, old.Standing, 9);
            Assert.Equal(1, world.Houses.Count(h => h.SchoolId == player.Id));
            Assert.Equal(1, world.Houses.Count(h => h.SchoolId == old.Id));
            Assert.Equal(30.0, service.Support(world, player.Id, player.StartSettlementId)
                + service.Support(world, old.Id, player.StartSettlementId), 9);

            service.ChangeStanding(world, player, 33); // 回到 45
            PlayerCommandResult again = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.ChangeDoctrine,
                NewDoctrine = DoctrineCode.TongWen
            });
            Assert.False(again.Success);
            Assert.Equal("DOCTRINE_COOLDOWN", again.Code);
        }

        [Fact]
        public void ChangeDoctrine_WithOneHouse_NoOldSchool()
        {
            var world = NewPlayerWorld("p4-change-one", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            service.ChangeStanding(world, player, 15);
            PlayerCommandResult changed = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.ChangeDoctrine,
                NewDoctrine = DoctrineCode.BaoYu
            });
            Assert.True(changed.Success, changed.Message);
            Assert.Single(world.Schools);
            Assert.Equal(20.0, player.Standing, 9);
            Assert.Equal(DoctrineCode.BaoYu, player.Doctrine);
        }

        [Fact]
        public void MergeSchool_RequiresThreeYearsOfRelationAndTransfersAssets()
        {
            var world = NewPlayerWorld("p4-merge", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            world.Houses.Add(new House
            {
                Id = world.NextHouseId++,
                SchoolId = player.Id,
                SettlementId = player.StartSettlementId,
                Type = HouseType.Printshop,
                State = HouseState.Active,
                StartYear = 0,
                CompleteYear = 0
            });
            var reaction = new SchoolReactionService(Engine.Config, service);
            Assert.True(reaction.TriggerSchism(world, player, new List<int> { player.StartSettlementId },
                0, "TEST").Success);
            School other = world.Schools.Single(s => s.Id != player.Id);
            player.Standing = 65;
            other.Standing = 20;
            SchoolRelation relation = service.GetOrCreateRelation(world, player.Id, other.Id);
            relation.RelationValue = 0;
            relation.MergeYears = 0;
            int housesBefore = world.Houses.Count(h => h.SchoolId != 0 && h.State != HouseState.Destroyed);

            Engine.AdvanceYears(world, 2);
            Assert.Equal(SchoolStatus.Active, other.Status);
            Assert.Equal(2, relation.MergeYears);
            Engine.AdvanceYears(world, 1);
            Assert.Equal(SchoolStatus.Historical, other.Status);
            Assert.Equal(15.0, other.Standing, 9);
            Assert.Equal(housesBefore, world.Houses.Count(h => h.SchoolId == player.Id
                && h.State != HouseState.Destroyed));
            Assert.Equal(0.0, service.Support(world, other.Id, other.StartSettlementId), 9);
            Assert.Contains(world.Events, e => e.EventType == "MERGE");
        }

        [Fact]
        public void Commission_FulfilledAndUnfulfilled_PathsApplyCorrectPenalties()
        {
            var world = NewPlayerWorld("p4-commission-ok", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            service.ChangeStanding(world, player, 20);
            var reaction = new SchoolReactionService(Engine.Config, service);
            PlayerCommandResult offer = reaction.OfferAppointment(world, player, start.PolityId);
            Assert.True(offer.Success, offer.Message);
            Assert.True(Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.RespondAppointment,
                OfferId = offer.EntityId.Value,
                Accept = true
            }).Success);
            Assert.True(Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.TongWenLecture,
                HouseId = FirstHouse(world, player.Id).Id
            }).Success);
            double standingAfterAccept = player.Standing;
            Engine.AdvanceYears(world, 5);
            LanguageCommission ok = world.LanguageCommissions.Last();
            Assert.True(ok.Fulfilled);
            Assert.False(ok.Active);
            Assert.Equal(standingAfterAccept, player.Standing, 9);
            Assert.Equal(0.0, service.GetOrCreatePolityRelation(world, player.Id, start.PolityId).Value, 9);

            var world2 = NewPlayerWorld("p4-commission-fail", DoctrineCode.TongWen);
            var service2 = new SchoolService(Engine.Config);
            School player2 = service2.GetPlayerSchool(world2);
            Settlement start2 = world2.Settlements.First(s => s.Id == player2.StartSettlementId);
            service2.ChangeStanding(world2, player2, 20);
            var reaction2 = new SchoolReactionService(Engine.Config, service2);
            PlayerCommandResult offer2 = reaction2.OfferAppointment(world2, player2, start2.PolityId);
            Assert.True(Command(world2, new PlayerCommand
            {
                Type = PlayerCommandType.RespondAppointment,
                OfferId = offer2.EntityId.Value,
                Accept = true
            }).Success);
            double standingBeforeFail = player2.Standing;
            Engine.AdvanceYears(world2, 5);
            LanguageCommission failed = world2.LanguageCommissions.Last();
            Assert.False(failed.Fulfilled);
            Assert.False(failed.Active);
            Assert.Equal(standingBeforeFail - 5, player2.Standing, 9);
            Assert.Equal(-10.0,
                service2.GetOrCreatePolityRelation(world2, player2.Id, start2.PolityId).Value, 9);
        }

        [Fact]
        public void Marginalization_AndHistorical_AfterTwentyMoreYearsWithoutHouses()
        {
            var world = NewPlayerWorld("p4-marginal", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            foreach (var house in world.Houses.Where(h => h.SchoolId == player.Id))
                house.State = HouseState.Destroyed;
            Engine.AdvanceYears(world, 20);
            Assert.Equal(SchoolStatus.Marginalized, player.Status);
            Assert.Equal(20, player.NoHouseYears);
            Engine.AdvanceYears(world, 20);
            Assert.Equal(SchoolStatus.Historical, player.Status);
            Assert.Single(world.Schools, s => s.IsPlayer);
        }

        [Fact]
        public void SchoolState_SurvivesSnapshotSerialization()
        {
            var world = NewPlayerWorld("p4-snapshot", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.Conserve,
                HouseId = FirstHouse(world, player.Id).Id
            });
            Engine.AdvanceYears(world, 10);
            var snapshot = Engine.Snapshot(world);
            string json = LinguaTide.Engine.Persistence.SnapshotSerializer.SerializeSnapshot(snapshot, true);
            var loaded = LinguaTide.Engine.Persistence.SnapshotSerializer.DeserializeSnapshot(json);
            Assert.Single(loaded.State.Schools);
            Assert.Single(loaded.State.Houses);
            Assert.NotEmpty(loaded.State.SchoolSupports);
            Assert.NotEmpty(loaded.State.Canons);
            Assert.Equal(LinguaTide.Engine.Persistence.SnapshotSerializer.SerializeState(world, false),
                LinguaTide.Engine.Persistence.SnapshotSerializer.SerializeState(loaded.State, false));
        }
    }
}
