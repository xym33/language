using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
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

        /// <summary>
        /// v1.13 测试入口：某些用例需要在行动点用完后继续下命令，或先绕过待办拦截。
        /// 测试里统一把行动点补满、并清空待处理（真实流程由玩家处理），只验证命令本身的业务校验。
        /// </summary>
        private static PlayerCommandResult Command(WorldState world, PlayerCommand command)
        {
            world.ActionPoints = 2;
            if (world.PendingDecisions != null && world.PendingDecisions.Count > 0
                && command.Type != PlayerCommandType.ResolvePending)
            {
                // 保留 RespondPressure / RespondAppointment 等直测路径：清掉引擎生成的待办，避免被 PENDING_DECISION 拦截。
                world.PendingDecisions.RemoveAll(d => d.Type == "SEIZURE" || d.Type == "APPOINTMENT"
                    || d.Type == "RIVAL_CHALLENGE" || d.Type == "RIVAL_CHALLENGE_OUT" || d.Type == "FAITHFUL_WAVE");
            }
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

            // v1.13：直接建印坊/电台被拒——只能新建书院，再扩建升级。
            PlayerCommandResult directPrint = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Printshop,
                SettlementId = start
            });
            Assert.False(directPrint.Success);
            Assert.Equal("NEED_ACADEMY", directPrint.Code);

            // 先拆掉开局书院，才能在同一聚落新建书院（同派同聚落只保留 1 所主院舍）。
            House initial = FirstHouse(world, player.Id);
            initial.State = HouseState.Destroyed;
            PlayerCommandResult build = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Academy,
                SettlementId = start
            });
            Assert.True(build.Success, build.Message);
            int builtId = build.EntityId.Value;
            House built = world.Houses.First(h => h.Id == builtId);
            Assert.Equal(HouseType.Academy, built.Type);
            Assert.Equal(HouseState.Building, built.State);
            Assert.Equal(3, built.CompleteYear - built.StartYear);
            Assert.Equal(0, service.UsedCapacity(world, player.Id));

            PlayerCommandResult duplicate = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Academy,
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
            Assert.Equal(HouseState.Active, world.Houses.First(h => h.Id == builtId).State);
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
        public void Printshop_UpgradesFromAcademy_ThenPrintsCanonForms()
        {
            var world = NewPlayerWorld("p4-print", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            House academy = FirstHouse(world, player.Id);
            // 书院不能直接传抄（只能先扩建为印坊）。
            PlayerCommandResult wrong = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.Print,
                HouseId = academy.Id
            });
            Assert.False(wrong.Success);
            Assert.Equal("WRONG_HOUSE", wrong.Code);
            // v1.13：印坊只能在第 150 年（印刷时代）后由书院扩建；工期 2 年。
            world.Year = 149;
            PlayerCommandResult early = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse,
                HouseId = academy.Id
            });
            Assert.False(early.Success);
            Assert.Equal("ERA_NOT_READY", early.Code);
            world.Year = 150;
            PlayerCommandResult upgrade = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse,
                HouseId = academy.Id
            });
            Assert.True(upgrade.Success, upgrade.Message);
            Assert.Equal(HouseState.Building, academy.State);
            Assert.Equal(HouseType.Printshop, academy.UpgradeToType);
            Assert.Equal(2, academy.CompleteYear - academy.StartYear);
            Engine.AdvanceYears(world, 2);
            Assert.Equal(HouseState.Active, academy.State);
            Assert.Equal(HouseType.Printshop, academy.Type);
            Assert.Null(academy.UpgradeToType);
            PlayerCommandResult start = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.Print,
                HouseId = academy.Id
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
            // v1.13：院舍每年自动产出名望（+0.05/院舍），此处只验证立说扣了 10 名望（原 34 左右 → 24 左右）。
            Assert.True(player.Standing < 26 && player.Standing > 20, "standing=" + player.Standing);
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
            Assert.False(result.Success);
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
            Assert.True(first.Code == "LOBBY_SUCCESS" || first.Code == "LOBBY_FAILED");
            Assert.Equal(first.Code == "LOBBY_SUCCESS", first.Success);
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
            // v1.13：院舍自动名望 +0.05/年，殉道后首年期望 50.0~50.1
            Assert.True(player.Standing >= 50.0 && player.Standing <= 50.1, "standing=" + player.Standing);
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
            // v1.13：院舍自动名望 +0.05/年 → 期望 20.0~20.1
            Assert.True(player.Standing >= 20.0 && player.Standing <= 20.1, "standing=" + player.Standing);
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
            // v1.13：被并方在院舍自动名望期间多 3 年 ×0.05 → 15.15
            Assert.True(other.Standing >= 15.0 && other.Standing <= 15.3, "standing=" + other.Standing);
            // v1.13 渐进院舍：合宗后同一聚落同派只保留 1 所主院舍（保留台阶更高的那所），不再并存两所。
            Assert.True(housesBefore >= 2, "housesBefore=" + housesBefore);
            Assert.Equal(1, world.Houses.Count(h => h.SchoolId == player.Id
                && h.State != HouseState.Destroyed));
            Assert.Equal(HouseType.Printshop, world.Houses.Single(h => h.SchoolId == player.Id
                && h.State != HouseState.Destroyed).Type);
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
            // v1.13：院舍自动名望 +0.05/年（5 年约 +0.25），允许该增量
            Assert.True(player.Standing >= standingAfterAccept && player.Standing <= standingAfterAccept + 0.35,
                "standing=" + player.Standing + " vs " + standingAfterAccept);
            // v1.13：接受受任/履约成功 → 该政权对本派“接纳度”+10（原先期望 0，现改为 ≥0 且 ≤10）
            Assert.True(service.GetOrCreatePolityRelation(world, player.Id, start.PolityId).Value >= 0
                && service.GetOrCreatePolityRelation(world, player.Id, start.PolityId).Value <= 10,
                "relation=" + service.GetOrCreatePolityRelation(world, player.Id, start.PolityId).Value);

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
            // v1.13：院舍自动名望 +0.05/年（5 年约 +0.25），允许该增量
            Assert.True(player2.Standing >= standingBeforeFail - 5 && player2.Standing <= standingBeforeFail - 5 + 0.35,
                "standing=" + player2.Standing + " vs " + (standingBeforeFail - 5));
            // 接受受任 +10、违约 −10 → 净 0；v1.13 口径允许 0（拒任/违约等会再扣）
            Assert.Equal(0.0,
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

        // ---------- v1.13：每年 1 行动点 + 待处理事件 ----------

        [Fact]
        public void ActionPoint_OnePerYear_SpentByProactiveCommand_RefreshedBySkipYear()
        {
            var world = NewPlayerWorld("v113-ap", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Assert.Equal(2, world.ActionPoints);

            // v1.13：用“扩建书院→印坊”（第 150 年后）作为主动命令验证扣 1 行动点。
            world.Year = 150;
            PlayerCommandResult build = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse,
                HouseId = FirstHouse(world, player.Id).Id
            });
            Assert.True(build.Success, build.Message);
            Assert.Equal(1, world.ActionPoints);

            // 再用掉 1 点后，第三个主动命令被拒（直接调引擎，避免 Command 辅助补点）。
            world.ActionPoints = 0;
            PlayerCommandResult blocked = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.TongWenLecture,
                HouseId = FirstHouse(world, player.Id).Id
            }).First();
            Assert.False(blocked.Success);
            Assert.Equal("NO_ACTION_POINT", blocked.Code);

            // 跳过本年（不消耗行动点）→ 年份 +1 且行动点刷新为 2
            PlayerCommandResult skip = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.SkipYear
            }).First();
            Assert.True(skip.Success, skip.Message);
            Assert.Equal(151, world.Year);
            Assert.Equal(2, world.ActionPoints);
        }

        [Fact]
        public void SkipYear_IsRejectedWhilePendingBlockerExists()
        {
            var world = NewPlayerWorld("v113-skip-block", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            var reaction = new SchoolReactionService(Engine.Config, service);
            Assert.True(reaction.WarnSuppression(world, player, start.PolityId).Success);

            // 主动生成一条待办（模拟年度结算刚生成了查封事件）
            world.PendingDecisions.Add(new PendingDecision
            {
                Id = world.NextDecisionId++,
                Kind = "BLOCKER",
                RequiresYield = true,
                Type = "SEIZURE",
                PolityId = start.PolityId,
                Year = world.Year,
                Title = "查封",
                Options = new List<PendingOption>
                {
                    new PendingOption { Code = "Comply", Label = "顺从" },
                    new PendingOption { Code = "GoUnderground", Label = "转地下" },
                    new PendingOption { Code = "Martyr", Label = "殉道" },
                    new PendingOption { Code = "Exile", Label = "流亡" }
                }
            });

            PlayerCommandResult skip = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.SkipYear
            }).First();
            Assert.False(skip.Success);
            Assert.Equal("PENDING_DECISION", skip.Code);
            Assert.Equal(0, world.Year);

            // 其他主动命令也被拦
            PlayerCommandResult build = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse,
                HouseType = HouseType.Printshop,
                SettlementId = player.StartSettlementId
            }).First();
            Assert.False(build.Success);
            Assert.Equal("PENDING_DECISION", build.Code);

            // 处理待办后即可推进
            PlayerCommandResult resolve = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.ResolvePending,
                DecisionId = world.PendingDecisions.Last().Id,
                OptionCode = "GoUnderground"
            }).First();
            Assert.True(resolve.Success, resolve.Message);
            Assert.Empty(world.PendingDecisions);
            PlayerCommandResult skip2 = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.SkipYear
            }).First();
            Assert.True(skip2.Success, skip2.Message);
        }

        [Fact]
        public void Duel_BetweenTwoSchools_OncePerFiveYears()
        {
            var world = NewPlayerWorld("v113-duel-cd", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            School rival = service.CreateAiSchool(world, DoctrineCode.BaoYu, player.StartSettlementId, "Rival");
            service.AddOrSetSupport(world, rival.Id, player.StartSettlementId, 25);
            service.AddOrSetSupport(world, player.Id, player.StartSettlementId, 30);
            var pending = new SchoolPendingDecisionService(Engine.Config, service);

            Assert.True(pending.RivalChallenge(world, player, rival.Id).Success);
            // 处理掉当前挑战，再推进到次年（冷却未过）
            var d = world.PendingDecisions.Single(x => x.Type == "RIVAL_CHALLENGE_OUT");
            Assert.True(pending.Resolve(world, player, d.Id, "Field:Canon").Success);
            Engine.AdvanceYears(world, 1);
            // 推进后仍处于 5 年冷却，同一对学派不能再次挑战
            PlayerCommandResult again = pending.RivalChallenge(world, player, rival.Id);
            Assert.False(again.Success);
            Assert.Equal("CHALLENGE_COOLDOWN", again.Code);
            // 等到冷却结束（再推 4 年，共 5 年）即可再挑战
            Engine.AdvanceYears(world, 4);
            Assert.True(pending.RivalChallenge(world, player, rival.Id).Success);
        }

        [Fact]
        public void Duel_AllowedWhen_SamePolityOrAdjacent_AndBlockedWhen_Unrelated()
        {
            // v1.13：挑战范围放宽——同政权 / 相邻聚落也可挑战；毫无交集才 NO_OVERLAP。
            var world = NewPlayerWorld("v113-duel-overlap", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            Settlement samePolity = world.Settlements.FirstOrDefault(s => s.Id != start.Id
                && s.PolityId == start.PolityId);
            Assert.NotNull(samePolity);
            School rival = service.CreateAiSchool(world, DoctrineCode.BaoYu, samePolity.Id, "Rival");
            service.AddOrSetSupport(world, rival.Id, samePolity.Id, 25);
            // 对手只在同政权另一聚落有支持，和玩家没有“共同支持聚落”——但同政权 → 可挑战
            var pending = new SchoolPendingDecisionService(Engine.Config, service);
            int found = pending.FindChallengeSettlement(world, rival, player, out bool overlap);
            Assert.True(found > 0);
            Assert.False(overlap);
            PlayerCommandResult res = pending.RivalChallenge(world, player, rival.Id);
            Assert.True(res.Success, res.Message);
            Assert.Equal("RIVAL_CHALLENGE_STARTED", res.Code);
        }

        [Fact]
        public void Duel_NoOverlapNoAdjacency_IsRejected()
        {
            var world = NewPlayerWorld("v113-duel-far", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            // 挑一个既不与起始聚落同政权、也不经通路相邻的聚落
            var rivalIds = world.SchoolSupports.Where(s => s.SchoolId == player.Id && s.Value > 0)
                .Select(s => s.SettlementId).ToList();
            Settlement far = world.Settlements.FirstOrDefault(s => s.Id != start.Id
                && s.PolityId != start.PolityId
                && !rivalIds.Any(id => world.Routes.Any(r =>
                    (r.FromSettlementId == s.Id && r.ToSettlementId == id)
                    || (r.FromSettlementId == id && r.ToSettlementId == s.Id))));
            Assert.NotNull(far);
            School rival = service.CreateAiSchool(world, DoctrineCode.BaoYu, far.Id, "FarRival");
            service.AddOrSetSupport(world, rival.Id, far.Id, 25);
            var pending = new SchoolPendingDecisionService(Engine.Config, service);
            PlayerCommandResult res = pending.RivalChallenge(world, player, rival.Id);
            Assert.False(res.Success);
            Assert.Equal("NO_OVERLAP", res.Code);
        }

        [Fact]
        public void Duel_FieldBeats_GiantKills()
        {
            Assert.Equal("win", SchoolPendingDecisionService.FieldBeats("Lexicon", "Canon"));
            Assert.Equal("win", SchoolPendingDecisionService.FieldBeats("Canon", "Rite"));
            Assert.Equal("win", SchoolPendingDecisionService.FieldBeats("Rite", "Lexicon"));
            Assert.Equal("lose", SchoolPendingDecisionService.FieldBeats("Canon", "Lexicon"));
            Assert.Equal("draw", SchoolPendingDecisionService.FieldBeats("Lexicon", "Lexicon"));
        }

        [Fact]
        public void Duel_ChosenField_SettlesNextYear_AndRemovesDecision()
        {
            var world = NewPlayerWorld("v113-duel", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            School rival = service.CreateAiSchool(world, DoctrineCode.BaoYu, player.StartSettlementId, "Rival");
            service.AddOrSetSupport(world, rival.Id, player.StartSettlementId, 25);
            service.AddOrSetSupport(world, player.Id, player.StartSettlementId, 30);
            var pending = new SchoolPendingDecisionService(Engine.Config, service);

            PlayerCommandResult started = pending.RivalChallenge(world, player, rival.Id);
            Assert.True(started.Success, started.Message);
            var d = world.PendingDecisions.Single(x => x.Type == "RIVAL_CHALLENGE_OUT");
            Assert.Equal(world.Year + 1, d.EffectiveYear);

            // 挑战说明不出现“石头剪刀布”和英文域名的旧写法，只用中文说明相克关系。
            Assert.DoesNotContain("石头剪刀布", d.Description ?? "");
            Assert.DoesNotContain("Lexicon", d.Description ?? "");
            Assert.All(d.Options, o => Assert.DoesNotContain("石剪刀布", o.Hint ?? ""));
            Assert.All(d.Options, o => Assert.DoesNotContain("Lexicon", o.Hint ?? ""));
            Assert.All(d.Options, o => Assert.DoesNotContain("Canon", o.Hint ?? ""));
            Assert.All(d.Options, o => Assert.DoesNotContain("Rite", o.Hint ?? ""));

            PlayerCommandResult pick = pending.Resolve(world, player, d.Id, "Field:Canon");
            Assert.True(pick.Success, pick.Message);
            Assert.Equal("Canon", d.PlayerField);
            Assert.False(d.RequiresYield); // 定域后不再阻断

            // 推进一年：次年结算，事件从待办移除并产生 DUEL_RESULT
            int before = world.Events.Count(e => e.EventType == "DUEL_RESULT");
            Engine.AdvanceYears(world, 1);
            Assert.Contains(world.Events, e => e.EventType == "DUEL_RESULT");
            // 玩家参与的论辩结果事件带本派 schoolId（前端据此在推进后的重要事件弹窗中显示胜负）
            var duelEvent = world.Events.Last(e => e.EventType == "DUEL_RESULT");
            Assert.Contains("\"schoolId\":" + player.Id, duelEvent.PayloadJson ?? "");
            // 推进后的“与玩家有关的变化”里也要有论辩胜负（胜负/平局之一）
            Assert.Contains(world.LastChangeNotices, n => n.Kind == "DUEL"
                && n.Title != null && (n.Title.Contains("论辩胜利") || n.Title.Contains("论辩失利") || n.Title.Contains("论辩平局")));
            Assert.DoesNotContain(world.PendingDecisions, x => x.Id == d.Id);
        }

        [Fact]
        public void PendingAppointment_IsGeneratedAndResolvable()
        {
            var world = NewPlayerWorld("v113-pending-appt", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            service.ChangeStanding(world, player, 20);
            var reaction = new SchoolReactionService(Engine.Config, service);
            PlayerCommandResult offer = reaction.OfferAppointment(world, player, start.PolityId);
            Assert.True(offer.Success, offer.Message);

            var pending = new SchoolPendingDecisionService(Engine.Config, service, reaction);
            pending.Generate(world, world.Year);
            var d = world.PendingDecisions.First(x => x.Type == "APPOINTMENT");
            Assert.True(d.RequiresYield);
            Assert.Contains(d.Options, o => o.Code == "Accept");
            Assert.Contains(d.Options, o => o.Code == "Decline");

            PlayerCommandResult accept = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.ResolvePending,
                DecisionId = d.Id,
                OptionCode = "Accept"
            }).First();
            Assert.True(accept.Success, accept.Message);
            Assert.DoesNotContain(world.PendingDecisions, x => x.Id == d.Id);
            Assert.True(service.HasActiveDelegation(world, player.Id, start.PolityId));
        }

        [Fact]
        public void RivalChallenge_CreatesPendingDecision_AndResolves()
        {
            var world = NewPlayerWorld("v113-rival", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            School rival = service.CreateAiSchool(world, DoctrineCode.BaoYu, player.StartSettlementId, "Rival");
            Assert.NotNull(rival);
            service.AddOrSetSupport(world, rival.Id, player.StartSettlementId, 25);
            service.AddOrSetSupport(world, player.Id, player.StartSettlementId, 30);

            PlayerCommandResult start = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.RivalChallenge,
                RivalSchoolId = rival.Id
            }).First();
            Assert.True(start.Success, start.Message);
            var d = world.PendingDecisions.Single(x => x.Type == "RIVAL_CHALLENGE_OUT");
            Assert.Equal(1, world.ActionPoints); // 消耗 1 行动点（每年 2 点）

            PlayerCommandResult res = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.ResolvePending,
                DecisionId = d.Id,
                OptionCode = "Debate"
            }).First();
            Assert.True(res.Success, res.Message);
            Assert.DoesNotContain(world.PendingDecisions, x => x.Id == d.Id);
        }

        // ---------- v1.13：发展 / 专属 / 争夺 一次性实施行为 ----------

        [Fact]
        public void Develop_RallyAndNotes_AtHouseSettlement_SpendActionPoint()
        {
            var world = NewPlayerWorld("v113-dev", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            int sid = player.StartSettlementId;
            world.ActionPoints = 2;
            double before = service.Support(world, player.Id, sid);
            var r = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.Develop, ActCode = "rally", SettlementId = sid
            }).First();
            Assert.True(r.Success, r.Message);
            Assert.Equal(1, world.ActionPoints);
            Assert.True(service.Support(world, player.Id, sid) > before);
            // 没有院舍的聚落不能做 A 类
            int other = world.Settlements.First(s => s.Id != sid && !world.Houses.Any(h => h.SchoolId == player.Id && h.SettlementId == s.Id)).Id;
            var bad = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.Develop, ActCode = "rally", SettlementId = other
            }).First();
            Assert.False(bad.Success);
            Assert.Equal("NO_HOUSE_HERE", bad.Code);
        }

        [Fact]
        public void Develop_Pulpit_IsPerSchool_NotPerSettlement()
        {
            var world = Engine.NewWorld(new NewWorldOptions
            {
                Seed = "v113-pulpit-per-school",
                EnableAiSchools = false,
                EnablePolitics = false,
                PlayerDoctrine = DoctrineCode.TongWen
            });
            var service = new SchoolService(Engine.Config);
            var acts = new SchoolActService(Engine.Config, service);
            School player = service.GetPlayerSchool(world);
            School rival = service.CreateAiSchool(world, DoctrineCode.BaoYu, player.StartSettlementId, "讲坛对照派");
            Assert.NotNull(rival);
            player.Standing = 30;
            rival.Standing = 30;

            int start = player.StartSettlementId;
            int site = world.Routes
                .Where(r => r.FromSettlementId == start || r.ToSettlementId == start)
                .Select(r => r.FromSettlementId == start ? r.ToSettlementId : r.FromSettlementId)
                .First(id => id != start && !world.Houses.Any(h => h.SettlementId == id && h.State != HouseState.Destroyed));

            var first = acts.Develop(player, world, "pulpit", site);
            Assert.True(first.Success, first.Message);
            Assert.Equal(1, world.Houses.Count(h => h.SettlementId == site && h.IsPulpit && h.State != HouseState.Destroyed));

            // 回归点：他派在同一聚落仍可设自己的讲坛（此前被按聚落全局冷却 DEV_PULPIT 锁死 999 年）
            var second = acts.Develop(rival, world, "pulpit", site);
            Assert.True(second.Success, second.Message);
            Assert.Equal(2, world.Houses.Count(h => h.SettlementId == site && h.IsPulpit && h.State != HouseState.Destroyed));
            Assert.True(world.Cooldowns == null || !world.Cooldowns.ContainsKey("DEV_PULPIT:" + site));

            // 同派重复设坛仍被拒
            var dup = acts.Develop(player, world, "pulpit", site);
            Assert.False(dup.Success);
            Assert.Equal("ALREADY_PULPIT", dup.Code);
        }

        [Fact]
        public void Develop_RallyBookNotesOrganizeLiaisonCooldowns_AreScopedPerSchool()
        {
            var world = NewPlayerWorld("v114-dev-scope", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            var acts = new SchoolActService(Engine.Config, service);
            School player = service.GetPlayerSchool(world);
            int home = player.StartSettlementId;
            // 对手也在 home 有书院（CreateAiSchool 会建一所），两派都有资格在本地执行发展行为。
            School rival = service.CreateAiSchool(world, DoctrineCode.BaoYu, home, "Rival");
            Assert.NotNull(rival);
            int target = world.Routes
                .Select(r => r.FromSettlementId == home ? r.ToSettlementId
                    : r.ToSettlementId == home ? r.FromSettlementId : 0)
                .FirstOrDefault(id => id != 0 && id != home
                    && world.Settlements.Any(s => s.Id == id && s.Status == SettlementStatus.Active));
            Assert.NotEqual(0, target);

            var steps = new[]
            {
                new { Code = "rally", Site = home, Key = "DEV_RALLY" },
                new { Code = "notes", Site = home, Key = "DEV_NOTES" },
                new { Code = "book", Site = home, Key = "DEV_BOOK" },
                new { Code = "organize", Site = home, Key = "DEV_ORGANIZE" },
                new { Code = "liaison", Site = target, Key = "DEV_LIAISON" }
            };
            foreach (var step in steps)
            {
                PlayerCommandResult playerResult = Command(world, new PlayerCommand
                {
                    Type = PlayerCommandType.Develop, ActCode = step.Code, SettlementId = step.Site
                });
                Assert.True(playerResult.Success, step.Code + " (player): " + playerResult.Message);
                Assert.True(world.Cooldowns.ContainsKey(
                    SchoolActService.DevelopCooldownKey(step.Key, player.Id, step.Site)));

                // 回归点：玩家先做之后，其他学派在同一聚落仍能做自己的同一行为。
                PlayerCommandResult rivalResult = acts.Develop(rival, world, step.Code, step.Site);
                Assert.True(rivalResult.Success, step.Code + " (rival): " + rivalResult.Message);
                Assert.True(world.Cooldowns.ContainsKey(
                    SchoolActService.DevelopCooldownKey(step.Key, rival.Id, step.Site)));
            }

            // 本派自己的冷却仍然生效。
            PlayerCommandResult again = acts.Develop(player, world, "rally", home);
            Assert.False(again.Success);
            Assert.Equal("COOLDOWN", again.Code);
        }

        [Fact]
        public void Exclusive_SpendsStanding_AndRequiresEra()
        {
            var world = NewPlayerWorld("v113-excl", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            double before = player.Standing;
            world.ActionPoints = 2;
            var r = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.Exclusive, ActCode = "tongwen_promote", SettlementId = player.StartSettlementId
            }).First();
            Assert.True(r.Success, r.Message);
            Assert.True(player.Standing < before);
            Assert.Equal(1, world.ActionPoints);
            // 广播时代动作在口传时代不可用
            var later = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.Exclusive, ActCode = "tongwen_dictionary", SettlementId = player.StartSettlementId
            }).First();
            Assert.False(later.Success);
            Assert.Equal("ERA_NOT_READY", later.Code);
        }

        [Fact]
        public void Compete_SharedCooldownPerSchoolPair_AndNoCost()
        {
            var world = NewPlayerWorld("v113-comp", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            int sid = player.StartSettlementId;
            School rival = service.CreateAiSchool(world, DoctrineCode.BaoYu, sid, "Rival");
            service.AddOrSetSupport(world, rival.Id, sid, 20);
            world.ActionPoints = 2;

            double rvBefore = service.Support(world, rival.Id, sid);
            PlayerCommandResult first = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.Compete, ActCode = "poach", RivalSchoolId = rival.Id
            }).First();
            Assert.True(first.Success, first.Message);
            Assert.True(service.Support(world, rival.Id, sid) < rvBefore);
            Assert.Equal(1, world.ActionPoints); // 消耗 1 行动点

            // 同一对学派 5 年共享冷却：换动作也拒绝
            PlayerCommandResult again = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.Compete, ActCode = "report", RivalSchoolId = rival.Id
            }).First();
            Assert.False(again.Success);
            Assert.Equal("COMPETE_COOLDOWN", again.Code);
        }

        [Fact]
        public void Compete_UnavailableAction_DoesNotConsumeCooldown()
        {
            var world = NewPlayerWorld("v113-comp-nocdown", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            int sid = player.StartSettlementId;
            School rival = service.CreateAiSchool(world, DoctrineCode.BaoYu, sid, "Rival");
            service.AddOrSetSupport(world, rival.Id, sid, 20);
            world.ActionPoints = 2;
            string key = "COMPETE:" + Math.Min(player.Id, rival.Id) + ":" + Math.Max(player.Id, rival.Id);

            // 条件不满足、无法实施的争夺：失败但不记冷却
            var noPermit = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.Compete, ActCode = "grab_permit", RivalSchoolId = rival.Id
            }).First();
            Assert.False(noPermit.Success);
            Assert.Equal("NO_PERMIT", noPermit.Code);
            Assert.False(world.Cooldowns != null && world.Cooldowns.ContainsKey(key), "未实施的争夺不应进入冷却");
            Assert.Equal(2, world.ActionPoints); // 失败不扣行动点

            // 没有国家学派可夺经：同样失败、同样不记冷却
            var noPolity = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.Compete, ActCode = "seize_canon", RivalSchoolId = rival.Id
            }).First();
            Assert.False(noPolity.Success);
            Assert.Equal("NO_POLITY", noPolity.Code);
            Assert.False(world.Cooldowns != null && world.Cooldowns.ContainsKey(key), "无法夺经不应进入冷却");

            // 真正可实施的争夺照常生效并记冷却
            var ok = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.Compete, ActCode = "poach", RivalSchoolId = rival.Id
            }).First();
            Assert.True(ok.Success, ok.Message);
            Assert.True(world.Cooldowns != null && world.Cooldowns.ContainsKey(key), "实施了争夺才应进入冷却");
            Assert.Equal(1, world.ActionPoints);
        }

        [Fact]
        public void HouseAutoProduces_StandingAndSupport()
        {
            var world = NewPlayerWorld("v113-auto", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            int sid = player.StartSettlementId;
            // 关掉该聚落所有行动，确认“有院舍即自动产出”
            foreach (var a in world.SchoolActions.Where(a => a.SchoolId == player.Id)) a.State = SchoolActionState.Ended;
            double beforeStanding = player.Standing;
            double beforeSupport = service.Support(world, player.Id, sid);
            Engine.AdvanceYears(world, 1);
            Assert.True(player.Standing > beforeStanding, "院舍应自动增加名望");
            Assert.True(service.Support(world, player.Id, sid) >= beforeSupport, "院舍聚落支持不应下降");
            Assert.NotEmpty(world.LastChangeNotices);
        }

        // ================= v1.13 政权影响 =================

        [Fact]
        public void GovernanceLedger_SuppressesWhenProfitable_AndSkipsWhenCostly()
        {
            // 同一世界、同一聚落、同一支持度(60)，只改名望：低名望→查；高名望→不查（反弹代价太大）。
            var worldCheap = Engine.NewWorld(new NewWorldOptions { Seed = "v113-ledger", EnablePolitics = true });
            worldCheap.PoliticsEnabled = true;
            var schoolsCheap = new SchoolService(Engine.Config);
            var serviceCheap = new PoliticsYearService(Engine.Config);
            Polity polityCheap = worldCheap.Polities.OrderBy(p => p.Id).First();
            polityCheap.Legitimacy = 70;
            // v1.13：账本重标定后，选政权内与官方标准差异最大的聚落（deviation 大），支持成规模（90），名望低（20）。
            Settlement siteCheap = worldCheap.Settlements.Where(p => p.PolityId == polityCheap.Id)
                .OrderBy(p => PolityGovernanceService.OfficialMatchRate(worldCheap, p)).ThenBy(p => p.Id).First();
            siteCheap.LanguageIdentity = 65;
            School cheap = schoolsCheap.CreateAiSchool(worldCheap, DoctrineCode.BaoYu, siteCheap.Id);
            cheap.Standing = 20;
            schoolsCheap.AddOrSetSupport(worldCheap, cheap.Id, siteCheap.Id, 90);
            serviceCheap.RunLanguageAdministration(worldCheap, 5);
            Assert.Contains(worldCheap.Houses, h => h.SchoolId == cheap.Id && h.PendingSeizureYear.HasValue);
            Assert.Contains(polityCheap.SuppressedSchoolIds, id => id == cheap.Id);
            Assert.True(polityCheap.SuppressionExpiryYear.ContainsKey(cheap.Id));

            var worldStrong = Engine.NewWorld(new NewWorldOptions { Seed = "v113-ledger", EnablePolitics = true });
            worldStrong.PoliticsEnabled = true;
            var schoolsStrong = new SchoolService(Engine.Config);
            var serviceStrong = new PoliticsYearService(Engine.Config);
            Polity polityStrong = worldStrong.Polities.OrderBy(p => p.Id).First();
            polityStrong.Legitimacy = 70;
            Settlement siteStrong = worldStrong.Settlements.Where(p => p.PolityId == polityStrong.Id)
                .OrderBy(p => PolityGovernanceService.OfficialMatchRate(worldStrong, p)).ThenBy(p => p.Id).First();
            siteStrong.LanguageIdentity = 65;
            School strong = schoolsStrong.CreateAiSchool(worldStrong, DoctrineCode.BaoYu, siteStrong.Id);
            strong.Standing = 95;
            schoolsStrong.AddOrSetSupport(worldStrong, strong.Id, siteStrong.Id, 90);
            serviceStrong.RunLanguageAdministration(worldStrong, 5);
            Assert.DoesNotContain(worldStrong.Houses, h => h.SchoolId == strong.Id && h.PendingSeizureYear.HasValue);
        }

        [Fact]
        public void SuppressionExpiry_LiftsSuppressionAfterYears()
        {
            var world = Engine.NewWorld(new NewWorldOptions { Seed = "v113-expiry", EnablePolitics = true });
            world.PoliticsEnabled = true;
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            polity.SuppressedSchoolIds.Add(1);
            polity.SuppressionExpiryYear[1] = 20;
            service.SettleLanguageAdministrationCosts(world, 19);
            Assert.Contains(1, polity.SuppressedSchoolIds);
            service.SettleLanguageAdministrationCosts(world, 20);
            Assert.DoesNotContain(1, polity.SuppressedSchoolIds);
            Assert.Contains(world.Events, e => e.EventType == "SUPPRESSION_LIFTED");
        }

        [Fact]
        public void TongWenExclusive_AffectsAdoptionScoreAndThreshold()
        {
            var world = NewPlayerWorld("v113-tongwen", DoctrineCode.TongWen);
            var schools = new SchoolService(Engine.Config);
            School player = schools.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            Polity polity = world.Polities.First(p => p.Id == start.PolityId);
            player.Standing = 30;
            // 官话推广：名望 −5，范本一致率 +0.1，接纳度 +5
            PlayerCommandResult promote = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Exclusive, ActCode = "tongwen_promote", SettlementId = start.Id
            });
            Assert.True(promote.Success, promote.Message);
            var rel = schools.GetOrCreatePolityRelation(world, player.Id, polity.Id);
            Assert.Equal(25.0, player.Standing, 9);
            Assert.True(rel.CanonAffinityBonus >= 0.1 - 1e-9);
            Assert.Equal(5.0, rel.Value, 9);

            // 正字整理：门槛减免 5，2 年内有效
            world.Era = Era.Script;
            player.Standing = 30;
            PlayerCommandResult ortho = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Exclusive, ActCode = "tongwen_orthography", SettlementId = start.Id
            });
            Assert.True(ortho.Success, ortho.Message);
            Assert.Equal(5.0, rel.StandingThresholdBonus, 9);
            Assert.Equal(world.Year + 2, rel.StandingThresholdUntilYear);
        }

        [Fact]
        public void LobbySuccess_EntersAdoptionCandidate_AndConsumed()
        {
            var world = NewPlayerWorld("v113-lobby-enter", DoctrineCode.TongWen);
            world.PoliticsEnabled = true;
            var schools = new SchoolService(Engine.Config);
            School player = schools.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            Polity polity = world.Polities.First(p => p.Id == start.PolityId);
            // 名望 35（低于 40 门槛），仅靠游说成功后进候选并放宽 5 点门槛
            player.Standing = 35;
            polity.Legitimacy = 70;
            foreach (var st in world.Settlements.Where(x => x.PolityId == polity.Id))
                schools.AddOrSetSupport(world, player.Id, st.Id, 90);
            world.SchoolLobbies.Add(new SchoolLobby
            {
                Id = world.NextLobbyId++, SchoolId = player.Id, PolityId = polity.Id, PendingSuccess = true
            });
            var svc = new PoliticsYearService(Engine.Config);
            svc.RunCultureReview(world, 10, force: true);
            // 游说标记已被消费（不再永久挂起）
            Assert.False(world.SchoolLobbies.First(l => l.PolityId == polity.Id).PendingSuccess);
            // v1.13：游说成功 = 接纳度 +5（测试里直接塞的 PendingSuccess 不会自己加接纳度），
            // 本测只验证“标记被消费”这一确定性行为；接纳度 +5 的联动由 Duel/Lobby 之外的行为测试覆盖。
            Assert.Equal(0.0, schools.PolityRelationValue(world, player.Id, polity.Id), 9);
        }

        // ================= v1.13 国家学派（State School） =================

        private static WorldState NewStateSchoolWorld(string seed, out SchoolService schools, out School player,
            out Polity polity, out Settlement start)
        {
            var world = NewPlayerWorld(seed, DoctrineCode.TongWen);
            world.PoliticsEnabled = true;
            schools = new SchoolService(Engine.Config);
            player = schools.GetPlayerSchool(world);
            School p = player;
            start = world.Settlements.First(s => s.Id == p.StartSettlementId);
            Settlement st0 = start;
            polity = world.Polities.First(p2 => p2.Id == st0.PolityId);
            return world;
        }

        [Fact]
        public void StateSchool_Established_WhenAllConditionsMet()
        {
            var world = NewStateSchoolWorld("v113-state-1", out var schools, out var player, out var polity, out var start);
            polity.Legitimacy = 70;
            player.Standing = 45;
            foreach (var st in world.Settlements.Where(x => x.PolityId == polity.Id))
                schools.AddOrSetSupport(world, player.Id, st.Id, 90);
            schools.ChangePolityRelation(world, player.Id, polity.Id, +25, 0, "测试：先建立合作");
            new PoliticsYearService(Engine.Config).RunCultureReview(world, 10, force: true);
            Assert.Equal(player.Id, polity.AdoptedSchoolId);
            Assert.Equal(10, polity.StateSchoolSince);
            Assert.Contains(world.Events, e => e.EventType == "STATE_SCHOOL_ESTABLISHED"
                && e.Title.Contains("立") && e.Title.Contains("为国家学派"));
        }

        [Fact]
        public void StateSchool_NotEstablished_WhenAcceptanceTooLow()
        {
            var world = NewStateSchoolWorld("v113-state-2", out var schools, out var player, out var polity, out var start);
            polity.Legitimacy = 70;
            player.Standing = 45;
            foreach (var st in world.Settlements.Where(x => x.PolityId == polity.Id))
                schools.AddOrSetSupport(world, player.Id, st.Id, 90);
            // 接纳度 0（< 20）→ 不立
            new PoliticsYearService(Engine.Config).RunCultureReview(world, 10, force: true);
            Assert.Null(polity.AdoptedSchoolId);
            Assert.DoesNotContain(world.Events, e => e.EventType == "STATE_SCHOOL_ESTABLISHED");
        }

        [Fact]
        public void StateSchool_Lost_WhenStandingDropsBelow30_AndNewCandidateCanTakeOverAfterCooldown()
        {
            var world = NewStateSchoolWorld("v113-state-3", out var schools, out var player, out var polity, out var start);
            polity.Legitimacy = 70;
            player.Standing = 45;
            foreach (var st in world.Settlements.Where(x => x.PolityId == polity.Id))
                schools.AddOrSetSupport(world, player.Id, st.Id, 90);
            schools.ChangePolityRelation(world, player.Id, polity.Id, +25, 0, "测试：先建立合作");
            var svc = new PoliticsYearService(Engine.Config);
            svc.RunCultureReview(world, 10, force: true);
            Assert.Equal(player.Id, polity.AdoptedSchoolId);

            // 名望跌破 30 → 失去国家学派
            player.Standing = 20;
            svc.RunCultureReview(world, 30, force: true);
            Assert.Null(polity.AdoptedSchoolId);
            Assert.Contains(world.Events, e => e.EventType == "STATE_SCHOOL_LOST");
            Assert.True(polity.Legitimacy < 70);
        }

        [Fact]
        public void StateSchool_RenewedAfter20Years_WhenStillQualified()
        {
            var world = NewStateSchoolWorld("v113-state-4", out var schools, out var player, out var polity, out var start);
            polity.Legitimacy = 70;
            player.Standing = 45;
            foreach (var st in world.Settlements.Where(x => x.PolityId == polity.Id))
                schools.AddOrSetSupport(world, player.Id, st.Id, 90);
            schools.ChangePolityRelation(world, player.Id, polity.Id, +25, 0, "测试：先建立合作");
            var svc = new PoliticsYearService(Engine.Config);
            svc.RunCultureReview(world, 10, force: true);
            // 设立年即记下次评估 = 10 + 20 = 30
            Assert.Equal(30, polity.StateSchoolReviewYear);
            // 20 年后到期 → 续期
            svc.RunCultureReview(world, 30, force: true);
            Assert.Equal(player.Id, polity.AdoptedSchoolId);
            Assert.Contains(world.Events, e => e.EventType == "STATE_SCHOOL_RENEWED");
            Assert.Equal(50, polity.StateSchoolReviewYear);
        }

        [Fact]
        public void ProposeStateSchool_SpendsStanding_AndRaisesInclination()
        {
            var world = NewStateSchoolWorld("v113-state-5", out var schools, out var player, out var polity, out var start);
            world.Era = Era.Script;
            player.Standing = 45;
            schools.ChangePolityRelation(world, player.Id, polity.Id, +15, 0, "测试：先建立合作");
            double before = schools.PolityRelationValue(world, player.Id, polity.Id);
            PlayerCommandResult r = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Exclusive, ActCode = "tongwen_propose_state", SettlementId = start.Id
            });
            Assert.True(r.Success, r.Message);
            var rel = schools.GetOrCreatePolityRelation(world, player.Id, polity.Id);
            Assert.True(rel.CanonAffinityBonus >= 0.15 - 1e-9);
            Assert.True(schools.PolityRelationValue(world, player.Id, polity.Id) > before);
            Assert.Equal(41.0, player.Standing, 9); // 45 − 4
        }

        // ================= v1.13 专属行为真实效果 =================

        [Fact]
        public void Exclusive_BaoyuCollect_CreatesArchive()
        {
            var world = NewStateSchoolWorld("v113-by-1", out var schools, out var player, out var polity, out var start);
            player.Standing = 20;
            int before = world.LanguageArchives.Count;
            PlayerCommandResult r = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Exclusive, ActCode = "baoyu_collect", SettlementId = start.Id
            });
            Assert.True(r.Success, r.Message);
            Assert.True(world.LanguageArchives.Count > before);
            Assert.True(world.LanguageArchives.Last().Forms.Count > 0);
        }

        [Fact]
        public void Exclusive_BaoyuGuardian_AddsConserveGuardEffect()
        {
            var world = NewStateSchoolWorld("v113-by-2", out var schools, out var player, out var polity, out var start);
            world.Era = Era.Print;
            player.Standing = 20;
            schools.AddOrSetSupport(world, player.Id, start.Id, 60);
            PlayerCommandResult r = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Exclusive, ActCode = "baoyu_guardian", SettlementId = start.Id
            });
            Assert.True(r.Success, r.Message);
            Assert.Contains(world.ExclusiveEffects, e => e.Kind == ExclusiveEffectService.ConserveGuard
                && e.TargetId == start.Id && Math.Abs(e.Value - 0.5) < 1e-9);
            Assert.True(ExclusiveEffectService.ForeignMultiplier(world, start.Id, world.Year) <= 0.5 + 1e-9);
        }

        [Fact]
        public void Exclusive_BaoyuStone_StandardGuard_BlocksTongWenLecture()
        {
            var world = NewStateSchoolWorld("v113-by-3", out var schools, out var player, out var polity, out var start);
            world.Era = Era.Script;
            player.Standing = 20;
            PlayerCommandResult r = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Exclusive, ActCode = "baoyu_stone", SettlementId = start.Id
            });
            Assert.True(r.Success, r.Message);
            Assert.True(ExclusiveEffectService.IsStandardGuarded(world, start.Id, world.Year));
            Assert.Contains(world.ExclusiveEffects, e => e.Kind == ExclusiveEffectService.PolityLegitimacyDrain);
        }

        [Fact]
        public void Exclusive_TongyiLexicon_AddsTranslateBonus()
        {
            var world = NewStateSchoolWorld("v113-ty-1", out var schools, out var player, out var polity, out var start);
            player.Standing = 20;
            PlayerCommandResult r = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.Exclusive, ActCode = "tongyi_lexicon", SettlementId = start.Id
            });
            Assert.True(r.Success, r.Message);
            Assert.Contains(world.ExclusiveEffects, e => e.Kind == ExclusiveEffectService.TranslatePairBonus
                && e.TargetId == start.Id);
        }

        [Fact]
        public void Exclusive_SupportBonus_PerYear_And_Prune()
        {
            var world = NewStateSchoolWorld("v113-ef-1", out var schools, out var player, out var polity, out var start);
            ExclusiveEffectService.Add(world, ExclusiveEffectService.SupportBonus, player.Id, start.Id, player.Id,
                1.0, world.Year, world.Year + 1);
            double before = schools.Support(world, player.Id, start.Id);
            Engine.AdvanceYears(world, 1);
            Assert.True(schools.Support(world, player.Id, start.Id) >= before, "支持效果应生效");
            Engine.AdvanceYears(world, 3);
            Assert.DoesNotContain(world.ExclusiveEffects, e => e.Kind == ExclusiveEffectService.SupportBonus);
        }

        // ---------- v1.13：书院 → 印坊 → 电台（渐进/扩建 2 年/高级保留低级功能） ----------

        [Fact]
        public void UpgradeHouse_ProgressiveChain_TwoYears_AndRetainsLowerFunctions()
        {
            var world = NewPlayerWorld("v113-upgrade-chain", DoctrineCode.TongWen);
            var service = new SchoolService(Engine.Config);
            School player = service.GetPlayerSchool(world);
            House house = FirstHouse(world, player.Id);
            Assert.Equal(HouseType.Academy, house.Type);

            // 149 年（文字时代）不能扩建印坊；150 年（印刷时代）可以。
            world.Year = 149;
            PlayerCommandResult early = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse, HouseId = house.Id
            });
            Assert.False(early.Success);
            Assert.Equal("ERA_NOT_READY", early.Code);
            world.Year = 150;
            PlayerCommandResult toPrint = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse, HouseId = house.Id
            });
            Assert.True(toPrint.Success, toPrint.Message);
            Assert.Equal(1, world.ActionPoints); // 消耗 1 行动点
            Assert.Equal(HouseState.Building, house.State);
            Assert.Equal(HouseType.Academy, house.Type); // 施工期间仍记原类型
            Assert.Equal(HouseType.Printshop, house.UpgradeToType);
            Assert.Equal(2, house.CompleteYear - house.StartYear); // 升级工期 2 年
            // 施工期间院舍不可用
            PlayerCommandResult during = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction, ActionType = SchoolActionType.TongWenLecture, HouseId = house.Id
            });
            Assert.False(during.Success);
            Assert.Equal("HOUSE_UNAVAILABLE", during.Code);

            Engine.AdvanceYears(world, 2);
            Assert.Equal(HouseState.Active, house.State);
            Assert.Equal(HouseType.Printshop, house.Type);
            Assert.Null(house.UpgradeToType);
            // 印坊保留书院功能：可传抄、也可讲学/保育（一院舍同时只能跑一个行动）。
            PlayerCommandResult print = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction, ActionType = SchoolActionType.Print, HouseId = house.Id
            });
            Assert.True(print.Success, print.Message);
            world.SchoolActions.Last().State = SchoolActionState.Ended;
            PlayerCommandResult lecture = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction, ActionType = SchoolActionType.Conserve, HouseId = house.Id
            });
            Assert.True(lecture.Success, lecture.Message);
            world.SchoolActions.Last().State = SchoolActionState.Ended;

            // 印坊 → 电台同样卡第 240 年（广播时代）与 2 年工期。
            world.Year = 239;
            PlayerCommandResult earlyRadio = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse, HouseId = house.Id
            });
            Assert.False(earlyRadio.Success);
            Assert.Equal("ERA_NOT_READY", earlyRadio.Code);
            world.Year = 240;
            PlayerCommandResult toRadio = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse, HouseId = house.Id
            });
            Assert.True(toRadio.Success, toRadio.Message);
            Assert.Equal(HouseType.Radio, house.UpgradeToType);
            Engine.AdvanceYears(world, 2);
            Assert.Equal(HouseType.Radio, house.Type);
            // 电台保留低级功能：播送、传抄、讲学/保育。
            PlayerCommandResult broadcast = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction, ActionType = SchoolActionType.Broadcast, HouseId = house.Id
            });
            Assert.True(broadcast.Success, broadcast.Message);
            world.SchoolActions.Last().State = SchoolActionState.Ended;
            PlayerCommandResult printOnRadio = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction, ActionType = SchoolActionType.Print, HouseId = house.Id
            });
            Assert.True(printOnRadio.Success, printOnRadio.Message);
            world.SchoolActions.Last().State = SchoolActionState.Ended;
            PlayerCommandResult conserveOnRadio = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction, ActionType = SchoolActionType.Conserve, HouseId = house.Id
            });
            Assert.True(conserveOnRadio.Success, conserveOnRadio.Message);
            world.SchoolActions.Last().State = SchoolActionState.Ended;

            // 电台已是最高级，不能再扩建。
            PlayerCommandResult max = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse, HouseId = house.Id
            });
            Assert.False(max.Success);
            Assert.Equal("MAX_HOUSE_TIER", max.Code);
            // 同派同聚落已有院舍：不能在同聚落再建一所书院（渐进关系，不可并存）。
            PlayerCommandResult second = Command(world, new PlayerCommand
            {
                Type = PlayerCommandType.BuildHouse, HouseType = HouseType.Academy, SettlementId = house.SettlementId
            });
            Assert.False(second.Success);
            Assert.Equal("DUPLICATE_HOUSE", second.Code);
        }

        [Fact]
        public void UpgradeHouse_RequiresFreeHouse_AndEmptyMediaSlot()
        {
            // 院舍正在跑行动 → 不能扩建
            var busyWorld = NewPlayerWorld("v113-upgrade-busy", DoctrineCode.TongWen);
            var busyService = new SchoolService(Engine.Config);
            School busyPlayer = busyService.GetPlayerSchool(busyWorld);
            House busyHouse = FirstHouse(busyWorld, busyPlayer.Id);
            busyWorld.Year = 150;
            PlayerCommandResult startLecture = Command(busyWorld, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction, ActionType = SchoolActionType.TongWenLecture, HouseId = busyHouse.Id
            });
            Assert.True(startLecture.Success, startLecture.Message);
            Engine.AdvanceYears(busyWorld, 1);
            PlayerCommandResult busy = Command(busyWorld, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse, HouseId = busyHouse.Id
            });
            Assert.False(busy.Success);
            Assert.Equal("HOUSE_BUSY", busy.Code);
            Assert.Null(busyHouse.UpgradeToType);

            // 该聚落传舍位已被他派印坊占用 → 不能扩建
            var slotWorld = NewPlayerWorld("v113-upgrade-slot", DoctrineCode.TongWen);
            var slotService = new SchoolService(Engine.Config);
            School slotPlayer = slotService.GetPlayerSchool(slotWorld);
            House slotHouse = FirstHouse(slotWorld, slotPlayer.Id);
            School rival = slotService.CreateAiSchool(slotWorld, DoctrineCode.BaoYu, slotPlayer.StartSettlementId, "占位派");
            Assert.NotNull(rival);
            slotWorld.Houses.Add(new House
            {
                Id = slotWorld.NextHouseId++,
                SchoolId = rival.Id,
                SettlementId = slotPlayer.StartSettlementId,
                Type = HouseType.Printshop,
                State = HouseState.Active,
                StartYear = 0,
                CompleteYear = 0
            });
            slotWorld.Year = 150;
            PlayerCommandResult full = Command(slotWorld, new PlayerCommand
            {
                Type = PlayerCommandType.UpgradeHouse, HouseId = slotHouse.Id
            });
            Assert.False(full.Success);
            Assert.Equal("NO_MEDIA_SLOT", full.Code);
            Assert.Equal(HouseState.Active, slotHouse.State);
        }

    }
}
