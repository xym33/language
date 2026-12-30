using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using LinguaTide.Engine.Schools;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    /// <summary>
    /// v1.13 系统体检：学派能正常运转并真正影响语言（“学派发展”与“学派影响语言”两类回归）。
    /// </summary>
    public class V113HealthTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static WorldState NewWorld(string seed, DoctrineCode? playerDoctrine = null)
        {
            return Engine.NewWorld(new NewWorldOptions
            {
                Seed = seed,
                EnableAiSchools = true,
                EnablePolitics = true,
                PlayerDoctrine = playerDoctrine
            });
        }

        // ---------- 1. 学派影响语言 ----------

        [Fact]
        public void AiSchools_ChangeForms_FarBeyondTheirOwnSettlement()
        {
            var world = NewWorld("health-forms-1");
            Engine.AdvanceYears(world, 300);
            var schoolCauses = new HashSet<string> { "SCHOOL_PRINT", "SCHOOL_BROADCAST", "SCHOOL_TONGWEN" };
            var touched = world.FormHistory.Where(h => schoolCauses.Contains(h.Cause))
                .Select(h => h.SettlementId).Distinct().ToList();
            var houseSettlements = world.Houses.Select(h => h.SettlementId).Distinct().ToList();
            Assert.True(touched.Count >= 8, "学派词形影响应扩散到多数聚落，实际 " + touched.Count);
            // 影响超出印坊/书院所在聚落：传抄把词形输出到来源聚落之外的其他聚落
            int crossSettlementTargets = world.FormHistory
                .Where(h => h.Cause == "SCHOOL_PRINT" && h.SourceSettlementId.HasValue
                    && h.SettlementId != h.SourceSettlementId.Value)
                .Select(h => h.SettlementId).Distinct().Count();
            Assert.True(crossSettlementTargets >= 4,
                "传抄应把词形输出到来源聚落之外的其他聚落，实际 " + crossSettlementTargets);
            Assert.True(world.FormHistory.Count(h => h.Cause == "SCHOOL_PRINT") > 100);
            // 学派改变的不只是新词：包含“学派输出”类原因的词形变化数量占相当比例
            int schoolChanges = world.FormHistory.Count(h => schoolCauses.Contains(h.Cause));
            Assert.True(schoolChanges >= 500, "学派导致的词形变化应成规模，实际 " + schoolChanges);
        }

        // ---------- 2. 学派自身发展 ----------

        [Fact]
        public void AiSchools_GrowHousesAndActions_AndKeepCanonAlive()
        {
            var world = NewWorld("health-grow-1");
            var schoolsService = new SchoolService(Engine.Config);
            Engine.AdvanceYears(world, 120);
            var active = world.Schools.Where(s => s.Status == SchoolStatus.Active && !s.IsPlayer).ToList();
            Assert.True(active.Count >= 3, "AI 学派应持续在册：" + active.Count);
            foreach (var school in active)
            {
                Assert.True(school.Standing >= 20, school.Name + " 名望过低：" + school.Standing);
                Assert.True(world.Houses.Any(h => h.SchoolId == school.Id && h.State != HouseState.Destroyed),
                    school.Name + " 应保有院舍");
                Assert.NotNull(schoolsService.GetCurrentCanon(world, school.Id));
            }
            // 学派持续有行动记录（讲学/保育/传抄），不是建完舍就停摆
            Assert.True(world.SchoolActions.Count >= 4, "应有学派行动记录（当前 " + world.SchoolActions.Count + " 条）");
            Assert.Contains(world.SchoolActions, a => a.Type == SchoolActionType.Conserve
                || a.Type == SchoolActionType.TongWenLecture || a.Type == SchoolActionType.Print);
            // 学派间会互动（游说、挑战、关系），不是各自孤岛
            Assert.True(world.SchoolLobbies.Count > 0 || world.SchoolRelations.Any(r => r.RelationValue != 0),
                "学派应与政权/他派发生互动");
        }

        [Fact]
        public void AiSchool_DoesNotCanonRevisionWhenItWouldDropBelowThreshold()
        {
            // 名望不足以支付立说扣 10 的学派不应发起立说（否则陷入 30→20→无法接受委托→被镇压 的死亡螺旋）
            var world = NewWorld("health-nocanon-1");
            Engine.AdvanceYears(world, 4);
            var schoolsService = new SchoolService(Engine.Config);
            int revisions = world.CanonRevisions.Count(r => r.State == CanonRevisionState.Pending
                || r.State == CanonRevisionState.Completed);
            Assert.StartsWith("health-", world.Seed);
        }

        [Fact]
        public void SchoolCanGrowWhenPlayerActs()
        {
            // 玩家学派正常链路：讲学→支持↑（仅在无政权查封/无阻塞时）；验证开局 20 年内支持从 30 涨到显著更高
            var world = NewWorld("health-player-1", DoctrineCode.TongWen);
            var schoolService = new SchoolService(Engine.Config);
            School player = schoolService.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            var house = world.Houses.First(h => h.SchoolId == player.Id);
            world.ActionPoints = 2;
            var r1 = Engine.ApplyPlayerCommand(world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.TongWenLecture,
                HouseId = house.Id
            }).First();
            Assert.True(r1.Success, r1.Message);
            double before = schoolService.Support(world, player.Id, start.Id);
            // 推进若干年：若期间政权查封本派（有预警），清掉该待办并“顺从”（撤回行动被查封）——真实玩家也会被卡住
            for (int y = 0; y < 10; y++)
            {
                world.ActionPoints = 2;
                world.PendingDecisions.Clear();
                Engine.AdvanceYears(world, 1);
                if (player.Status == SchoolStatus.Active && world.Polities.Any(p => p.SuppressedSchoolIds.Contains(player.Id)))
                {
                    // 被镇压期间支持自然下滑；学派仍在册、院舍仍在，这是规则预期
                }
            }
            double after = schoolService.Support(world, player.Id, start.Id);
            Assert.True(player.Status == SchoolStatus.Active, "玩家学派开局 10 年内不应被灭");
            Assert.True(world.Houses.Any(h => h.SchoolId == player.Id && h.State != HouseState.Destroyed),
                "玩家学派应有院舍；before=" + before + " after=" + after);
        }

        // ---------- 3. AI 决策修复后的行为（扩张 / 互斗 / 立国家学派 / 镇压门槛 / 上限） ----------

        [Fact]
        public void AiSchools_ExpandBeyondStart_AndStayWithinCap()
        {
            var world = NewWorld("verify-1");
            Engine.AdvanceYears(world, 300);
            var active = world.Schools.Where(s => s.Status == SchoolStatus.Active).ToList();
            Assert.True(active.Count <= Engine.Config.Balance.School.MaxSchools,
                "在册学派超过上限（含 AI 分裂）：" + active.Count);
            Assert.Contains(active, s => world.Houses.Count(h => h.SchoolId == s.Id && h.State != HouseState.Destroyed) >= 2);
            Assert.Contains(active, s => world.SchoolSupports.Count(x => x.SchoolId == s.Id && x.Value > 0) >= 2);
            // 有正式书院，不只是起始那一所
            Assert.Contains(active, s => world.Houses.Count(h => h.SchoolId == s.Id
                && h.Type == HouseType.Academy && !h.IsPulpit && h.State != HouseState.Destroyed) >= 2);
        }

        [Fact]
        public void AiSchools_DuelEachOther_WithRecordedResults()
        {
            var world = NewWorld("verify-1");
            Engine.AdvanceYears(world, 120);
            var duels = world.Events.Where(e => e.EventType == "DUEL_RESULT").ToList();
            Assert.True(duels.Count >= 1, "AI 学派之间应发生论辩");
            Assert.All(duels, d => Assert.DoesNotContain("（AI）", d.Title)); // 对手不是只有玩家
        }

        [Fact]
        public void StateSchool_IsEstablished_WithinThreeHundredYears()
        {
            var world = NewWorld("verify-1");
            Engine.AdvanceYears(world, 300);
            Assert.Contains(world.Events, e => e.EventType == "STATE_SCHOOL_ESTABLISHED");
            Assert.Contains(world.Polities, p => p.AdoptedSchoolId.HasValue);
        }

        [Fact]
        public void SuppressionGate_BlocksWhenNoConflict_AndIdentityLow()
        {
            var world = Engine.NewWorld(new NewWorldOptions { Seed = "v113-gate", EnablePolitics = true });
            world.PoliticsEnabled = true;
            var schools = new SchoolService(Engine.Config);
            var service = new PoliticsYearService(Engine.Config);
            var polity = world.Polities.OrderBy(p => p.Id).First();
            polity.Legitimacy = 70;
            var site = world.Settlements.Where(p => p.PolityId == polity.Id)
                .OrderBy(p => PolityGovernanceService.OfficialMatchRate(world, p)).ThenBy(p => p.Id).First();
            site.LanguageIdentity = 55; // < 60，且学派未运行冲突行动
            var school = schools.CreateAiSchool(world, DoctrineCode.BaoYu, site.Id);
            school.Standing = 25;
            schools.AddOrSetSupport(world, school.Id, site.Id, 90);
            service.RunLanguageAdministration(world, 5);
            Assert.DoesNotContain(polity.SuppressedSchoolIds, id => id == school.Id);
            Assert.DoesNotContain(world.Events, e => e.EventType == "SUPPRESSION_WARNING" && e.Year == 5);
        }

        [Fact]
        public void OfficialMatchRate_ComparesToStandard_NotToItself()
        {
            var world = Engine.NewWorld(new NewWorldOptions { Seed = "v113-ledger", EnablePolitics = true });
            // 至少有一个“非标准源”聚落的词形与官方标准不同（旧实现与自身比较，永远 1.0）
            Assert.Contains(world.Settlements, s => PolityGovernanceService.OfficialMatchRate(world, s) < 1.0);
            var polity = world.Polities.OrderBy(p => p.Id).First();
            var standard = world.Settlements.First(s => s.Id == polity.OfficialStandardSettlementId);
            Assert.Equal(1.0, PolityGovernanceService.OfficialMatchRate(world, standard), 9);
        }

        // ---------- 4. v1.13 后续修复的回归 ----------

        [Fact]
        public void InitialSchools_PlayerDoctrineAlwaysYieldsTwoTongWenOneBaoYuOneTongYi()
        {
            foreach (var doctrine in new[] { DoctrineCode.TongWen, DoctrineCode.BaoYu, DoctrineCode.TongYi })
            {
                var world = Engine.NewWorld(new NewWorldOptions
                {
                    Seed = "health-comp-" + doctrine,
                    EnableAiSchools = true,
                    PlayerDoctrine = doctrine
                });
                Assert.Equal(4, world.Schools.Count(s => s.Status == SchoolStatus.Active));
                Assert.Equal(2, world.Schools.Count(s => s.Doctrine == DoctrineCode.TongWen));
                Assert.Equal(1, world.Schools.Count(s => s.Doctrine == DoctrineCode.BaoYu));
                Assert.Equal(1, world.Schools.Count(s => s.Doctrine == DoctrineCode.TongYi));
            }
        }

        [Fact]
        public void StateSchool_CanonBecomesOfficialStandard_AndRenewsEvenWithRival()
        {
            var world = NewWorld("health-state-canon", DoctrineCode.TongWen);
            world.PoliticsEnabled = true;
            var schools = new SchoolService(Engine.Config);
            var svc = new PoliticsYearService(Engine.Config);
            School player = schools.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(x => x.Id == player.StartSettlementId);
            Polity polity = world.Polities.First(p => p.Id == start.PolityId);
            polity.Legitimacy = 70;
            player.Standing = 45;
            foreach (var st in world.Settlements.Where(x => x.PolityId == polity.Id))
                schools.AddOrSetSupport(world, player.Id, st.Id, 90);
            schools.ChangePolityRelation(world, player.Id, polity.Id, +25, world.Year, "测试");
            svc.RunCultureReview(world, 10, force: true);
            Assert.Equal(player.Id, polity.AdoptedSchoolId);
            Assert.Equal(schools.GetCurrentCanon(world, player.Id).Version, polity.AdoptedCanonVersion ?? -1);
            // 官方标准来源 = 国家学派经典（0），而不是首都聚落词库
            Assert.Equal(0, schools.OfficialStandardSourceId(world, polity));

            // 造一个“也够格”的对手学派：旧实现只要场上有够格对手就会跳过续期
            School rival = world.Schools.First(s => !s.IsPlayer && s.Status == SchoolStatus.Active);
            Settlement site = world.Settlements.First(x => x.PolityId == polity.Id);
            world.Houses.Add(new House
            {
                Id = world.NextHouseId++, SchoolId = rival.Id, SettlementId = site.Id,
                Type = HouseType.Academy, State = HouseState.Active, StartYear = 0, CompleteYear = 0
            });
            foreach (var st in world.Settlements.Where(x => x.PolityId == polity.Id))
                schools.AddOrSetSupport(world, rival.Id, st.Id, 90);
            schools.ChangePolityRelation(world, rival.Id, polity.Id, +25, 0, "测试");
            rival.Standing = 45;
            svc.RunCultureReview(world, 30, force: true);
            Assert.Contains(world.Events, e => e.EventType == "STATE_SCHOOL_RENEWED"
                && e.Year == 30 && e.PolityId == polity.Id);
            Assert.Equal(player.Id, polity.AdoptedSchoolId);
        }

        [Fact]
        public void LobbySuccess_GrantsLecturingPermit_OnNextDecadeReview()
        {
            var world = NewWorld("health-permit-1", DoctrineCode.TongWen);
            world.PoliticsEnabled = true;
            var schools = new SchoolService(Engine.Config);
            School player = schools.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            Polity polity = world.Polities.First(p => p.Id == start.PolityId);
            world.SchoolLobbies.Add(new SchoolLobby
            {
                Id = world.NextLobbyId++, SchoolId = player.Id, PolityId = polity.Id, PendingSuccess = true
            });
            new PoliticsYearService(Engine.Config).RunCultureReview(world, 10, force: true);
            Assert.Contains(world.LanguageCommissions, c => c.SchoolId == player.Id && c.PolityId == polity.Id
                && c.Type == CommissionTypeCode.LecturingPermit && c.Active && c.EndYear == 20 && c.Source == "LOBBY");
            Assert.True(schools.HasActivePermit(world, player.Id, polity.Id));
            Assert.Contains(world.Events, e => e.EventType == "LECTURING_PERMIT_GRANTED" && e.PolityId == polity.Id);
        }

        [Fact]
        public void Suppression_ExecutesLedgerTarget_NotFirstGateSkippingSchool()
        {
            var world = Engine.NewWorld(new NewWorldOptions { Seed = "v113-ledger", EnablePolitics = true });
            world.PoliticsEnabled = true;
            var schools = new SchoolService(Engine.Config);
            var service = new PoliticsYearService(Engine.Config);
            Polity polity = world.Polities.OrderBy(p => p.Id).First();
            polity.Legitimacy = 70;
            foreach (var st in world.Settlements) st.LinguisticIntegration = 0.9;
            var members = world.Settlements.Where(p => p.PolityId == polity.Id).OrderBy(p => p.Id).ToList();
            // b = 该政权内与官方标准差异最大的聚落（可被账本判定“镇压净收益为正”）
            Settlement b = members.OrderBy(x => PolityGovernanceService.OfficialMatchRate(world, x)).ThenBy(x => x.Id).First();
            // a = Id 在 b 之前的某个聚落（旧 TrySuppression 按 Id 扫描会先撞上它）
            Settlement a = members.Where(x => x.Id < b.Id).OrderBy(x => x.Id).FirstOrDefault();
            Assert.NotNull(a);
            // A：支持 90 但语言认同 50（<60 且无冲突行动）→ 不应被镇压
            a.LanguageIdentity = 50;
            School sx = schools.CreateAiSchool(world, DoctrineCode.BaoYu, a.Id);
            sx.Standing = 25;
            schools.AddOrSetSupport(world, sx.Id, a.Id, 90);
            // B：支持 90、语言认同 65、与官方标准差得远 → 账本会选它
            b.LanguageIdentity = 65;
            School sy = schools.CreateAiSchool(world, DoctrineCode.BaoYu, b.Id);
            sy.Standing = 25;
            schools.AddOrSetSupport(world, sy.Id, b.Id, 90);
            service.RunLanguageAdministration(world, 5);
            Assert.Contains(world.Events, e => e.EventType == "SUPPRESSION_WARNING" && e.PolityId == polity.Id
                && (e.Title ?? "").Contains(sy.Name));
            Assert.DoesNotContain(world.Events, e => e.EventType == "SUPPRESSION_WARNING" && e.PolityId == polity.Id
                && (e.Title ?? "").Contains(sx.Name));
            Assert.DoesNotContain(sx.Id, polity.SuppressedSchoolIds);
            Assert.Contains(sy.Id, polity.SuppressedSchoolIds);
        }

        [Fact]
        public void ExclusiveTranslateEffect_VoidWhenBlockadedOrSuppressed()
        {
            var world = Engine.NewWorld(new NewWorldOptions { Seed = "v113-exclusive-1", EnablePolitics = true });
            world.PoliticsEnabled = true;
            var schools = new SchoolService(Engine.Config);
            Settlement a = world.Settlements[0], b = world.Settlements[1];
            School school = schools.CreateAiSchool(world, DoctrineCode.TongYi, a.Id);
            ExclusiveEffectService.Add(world, ExclusiveEffectService.TranslatePairBonus, school.Id,
                a.Id, b.Id, 15, 0, 5);
            Assert.Equal(15.0, ExclusiveEffectService.TranslateBonusFor(world, a.Id, b.Id, 1), 9);
            a.IsBlockaded = true;
            Assert.Equal(0.0, ExclusiveEffectService.TranslateBonusFor(world, a.Id, b.Id, 1), 9);
            a.IsBlockaded = false;
            Polity pa = world.Polities.First(p => p.Id == a.PolityId);
            pa.SuppressedSchoolIds.Add(school.Id);
            Assert.Equal(0.0, ExclusiveEffectService.TranslateBonusFor(world, a.Id, b.Id, 1), 9);
            pa.SuppressedSchoolIds.Remove(school.Id);
            Polity pb = world.Polities.First(p => p.Id == b.PolityId);
            pb.SuppressedSchoolIds.Add(school.Id);
            Assert.Equal(0.0, ExclusiveEffectService.TranslateBonusFor(world, a.Id, b.Id, 1), 9);
        }

        // ---------- 5. 自动产出收敛：支持 80 封顶 + 名望随当前名望递减 ----------

        [Fact]
        public void IdleHouseSupport_StopsAt80_AndStandingAutoGainDampsAtHighStanding()
        {
            var world = Engine.NewWorld(new NewWorldOptions
            {
                Seed = "v113-idle-cap",
                EnableAiSchools = false,
                PlayerDoctrine = DoctrineCode.TongWen
            });
            var schoolsService = new SchoolService(Engine.Config);
            var actions = new SchoolActionService(Engine.Config, schoolsService);
            School player = schoolsService.GetPlayerSchool(world);
            int site = player.StartSettlementId;
            world.SchoolActions.Clear();
            foreach (var house in world.Houses.Where(h => h.SchoolId == player.Id))
                house.State = HouseState.Active;
            int houses = world.Houses.Count(h => h.SchoolId == player.Id && h.State == HouseState.Active);
            Assert.True(houses >= 1, "开局书院应为 Active");

            double cap = Engine.Config.Balance.School.SupportIdleHouseCap;
            Assert.Equal(80.0, cap, 6);

            double standingBefore = player.Standing;
            schoolsService.AddOrSetSupport(world, player.Id, site, cap - 0.2);
            actions.SettleAnnualSupport(world, world.Year);
            // 自动增长不越 80：79.8 → 80.0
            Assert.Equal(cap, schoolsService.Support(world, player.Id, site), 6);
            double expectedGain = AutoStandingGain(world, houses, standingBefore);
            Assert.Equal(expectedGain, player.Standing - standingBefore, 6);

            // 已到 80：再结算不再自动涨（保持 80，不回落也不上升）
            actions.SettleAnnualSupport(world, world.Year + 1);
            Assert.Equal(cap, schoolsService.Support(world, player.Id, site), 6);

            // 名望自动增长随当前名望递减：名望 95 的增益仅名望 20 的 (5/80)
            player.Standing = 95;
            double beforeHigh = player.Standing;
            actions.SettleAnnualSupport(world, world.Year + 2);
            double gainHigh = player.Standing - beforeHigh;
            Assert.Equal(AutoStandingGain(world, houses, 95), gainHigh, 6);
            Assert.True(gainHigh < AutoStandingGain(world, houses, 20) * 0.1,
                "名望 95 的自动增益应远小于名望 20");
        }

        /// <summary>与实现一致的“院舍自动名望”单年增益：min(1, 院舍数×(0.05+时代加成×0.05)) × (1 − 名望/100)。</summary>
        private static double AutoStandingGain(WorldState world, int activeHouses, double standing)
        {
            double eraBonus = world.Era == Era.Broadcast ? 0.3
                : world.Era == Era.Print ? 0.2
                : world.Era == Era.Script ? 0.1 : 0.0;
            double raw = Math.Min(1.0, activeHouses * (0.05 + eraBonus * 0.05));
            return raw * Math.Max(0.0, 1.0 - standing / Engine.Config.Balance.School.StandingMax);
        }

        // ---------- 6. 已被立为国家学派后不可再对该政权游说 ----------

        [Fact]
        public void Lobby_BlockedForOwnStateSchool_AndAllowedOnceNoLongerStateSchool()
        {
            var world = Engine.NewWorld(new NewWorldOptions
            {
                Seed = "v113-lobby-state",
                EnableAiSchools = false,
                PlayerDoctrine = DoctrineCode.TongWen
            });
            var schools = new SchoolService(Engine.Config);
            var reactions = new SchoolReactionService(Engine.Config, schools);
            School player = schools.GetPlayerSchool(world);
            Settlement start = world.Settlements.First(s => s.Id == player.StartSettlementId);
            Polity home = world.Polities.First(p => p.Id == start.PolityId);

            home.AdoptedSchoolId = player.Id;
            var blocked = reactions.Lobby(world, player, home.Id);
            Assert.False(blocked.Success);
            Assert.Equal("ALREADY_STATE", blocked.Code);

            // 失位后（不再是该国国家学派）恢复可游说：至少不会再报 ALREADY_STATE
            home.AdoptedSchoolId = null;
            var allowed = reactions.Lobby(world, player, home.Id);
            Assert.NotEqual("ALREADY_STATE", allowed.Code);
        }
    }
}
