using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Schools
{
    /// <summary>
    /// P4 玩家学派闭环：建舍、六种行动、行动年度效果与支持度结算。
    /// 概率全部按 (世界线 Seed, 年, 阶段, 对象) 派生；行动只改词库时同步写 FormHistory。
    /// </summary>
    public sealed class SchoolActionService
    {
        private readonly GameConfig _config;
        private readonly SchoolService _schools;
        private readonly SchoolConf _conf;

        public SchoolActionService(GameConfig config, SchoolService schools)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _schools = schools ?? throw new ArgumentNullException(nameof(schools));
            _conf = config.Balance.School;
        }

        // ---------- 建舍 ----------

        /// <summary>v1.13：只可新建书院；印坊/电台必须由已有院舍扩建（UpgradeHouse），同一聚落同派只保留 1 所主院舍。</summary>
        public PlayerCommandResult BuildHouse(WorldState world, School school, HouseType type, int settlementId)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "玩家学派不存在");
            if (school.Status != SchoolStatus.Active) return PlayerCommandResult.Fail("SCHOOL_INACTIVE", "学派已不在册");
            Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == settlementId
                && s.Status == SettlementStatus.Active);
            if (settlement == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在或已废弃");
            if (type != HouseType.Academy)
                return PlayerCommandResult.Fail("NEED_ACADEMY", "只能新建书院；印坊/电台需由本院舍扩建");
            if (settlement.Population < _conf.HousePopulationMin)
                return PlayerCommandResult.Fail("POP_TOO_SMALL", "聚落人口不足 " + _conf.HousePopulationMin);
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == settlement.PolityId);
            if (polity != null && _schools.IsSchoolSuppressed(world, school.Id, polity.Id))
                return PlayerCommandResult.Fail("SUPPRESSED", "该政权已对本派宣布镇压");

            bool allowed = _schools.Support(world, school.Id, settlement.Id) >= _conf.BuildMinSupport
                || (polity != null && (_schools.HasActivePermit(world, school.Id, polity.Id)
                    || _schools.HasActiveDelegation(world, school.Id, polity.Id)))
                || settlement.AutonomyLevel >= 2
                || settlement.IsBlockaded;
            if (!allowed)
                return PlayerCommandResult.Fail("NO_PERMISSION", "缺少该聚落建舍所需的许可、受任或支持");

            // 同一学派同一聚落只保留 1 所主院舍（讲坛除外）；书院/印坊/电台是渐进关系，不能并存。
            if (_schools.HasMainHouseAt(world, school.Id, settlement.Id))
                return PlayerCommandResult.Fail("DUPLICATE_HOUSE", "同派同聚落已有院舍（请对已有院舍扩建，而不是另建）");
            if (_schools.LectureSlotCount(world, settlement.Id) >= _conf.LectureSlots)
                return PlayerCommandResult.Fail("NO_LECTURE_SLOT", "讲舍位已满");

            int capacity = _schools.Capacity(world, school);
            if (_schools.HouseCount(world, school.Id) >= capacity * _conf.HouseSoftLimitFactor)
                return PlayerCommandResult.Fail("HOUSE_SOFT_LIMIT", "院舍数已达到容量软上限");

            var house = new House
            {
                Id = world.NextHouseId++,
                SchoolId = school.Id,
                SettlementId = settlement.Id,
                Type = HouseType.Academy,
                State = HouseState.Building,
                StartYear = world.Year,
                CompleteYear = world.Year + _conf.HouseBuildYears
            };
            world.Houses.Add(house);
            // v1.13：建舍聚落此前的“讲坛”效果消失（讲坛是临时的，正式院舍取而代之）。
            foreach (var pulpit in world.Houses.Where(h => h.SchoolId == school.Id
                && h.SettlementId == settlement.Id && h.IsPulpit && h.State != HouseState.Destroyed).ToList())
            {
                pulpit.IsPulpit = false;
                pulpit.State = HouseState.Destroyed;
            }
            _schools.AddEvent(world, world.Year, "HOUSE_BUILDING",
                school.Name + " 在 " + settlement.Name + " 兴建书院",
                school.Id, settlement.Id);
            return PlayerCommandResult.Ok("HOUSE_BUILDING", "已安排建舍，预计 " +
                _conf.HouseBuildYears + " 年建成", house.Id);
        }

        /// <summary>v1.13：扩建院舍（书院→印坊→电台）：消耗 1 行动点（引擎扣），工期 houseUpgradeYears 年（默认 2）。
        /// 院舍须已建成、当前没有行动在跑（含退场期）；时代门槛：印坊 ≥150、电台 ≥240；
        /// 高级院舍保留低级全部功能（行动可用性按阶梯判定，见 StartAction）。</summary>
        public PlayerCommandResult UpgradeHouse(WorldState world, School school, int houseId)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "玩家学派不存在");
            if (school.Status != SchoolStatus.Active) return PlayerCommandResult.Fail("SCHOOL_INACTIVE", "学派已不在册");
            House house = world.Houses.FirstOrDefault(h => h.Id == houseId && h.SchoolId == school.Id);
            if (house == null) return PlayerCommandResult.Fail("NO_HOUSE", "找不到本派院舍");
            if (house.IsPulpit) return PlayerCommandResult.Fail("PULPIT_NO_UPGRADE", "讲坛不能扩建（请先在聚落建正式书院）");
            HouseType? next = SchoolService.NextHouseType(house.Type);
            if (!next.HasValue || house.UpgradeToType.HasValue)
                return PlayerCommandResult.Fail("MAX_HOUSE_TIER", "电台已是最高级院舍，无法继续扩建");
            if (house.State != HouseState.Active)
                return PlayerCommandResult.Fail("HOUSE_UNAVAILABLE", "只有已建成的院舍可以扩建（建设中/地下/被查封/已毁不可用）");
            Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == house.SettlementId
                && s.Status == SettlementStatus.Active);
            if (settlement == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "院舍所在聚落已废弃");
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == settlement.PolityId);
            if (polity != null && _schools.IsSchoolSuppressed(world, school.Id, polity.Id))
                return PlayerCommandResult.Fail("SUPPRESSED", "该政权已对本派宣布镇压");
            if (next.Value == HouseType.Printshop && world.Year < Timeline.PrintYear)
                return PlayerCommandResult.Fail("ERA_NOT_READY",
                    "第 " + Timeline.PrintYear + " 年进入印刷时代后才可扩建印坊");
            if (next.Value == HouseType.Radio && world.Year < Timeline.BroadcastYear)
                return PlayerCommandResult.Fail("ERA_NOT_READY",
                    "第 " + Timeline.BroadcastYear + " 年进入广播时代后才可扩建电台");
            if (world.SchoolActions.Any(a => (a.HouseId == house.Id
                    || (a.PartnerHouseId.HasValue && a.PartnerHouseId.Value == house.Id))
                && (a.State == SchoolActionState.Queued || a.State == SchoolActionState.Active
                    || a.State == SchoolActionState.Withdrawing)))
                return PlayerCommandResult.Fail("HOUSE_BUSY", "院舍仍在承载行动（含退场期），请先停止并等退场结束再扩建");
            if (next.Value != HouseType.Academy
                && _schools.MediaSlotCount(world, house.SettlementId, house.Id) >= _conf.MediaSlots)
                return PlayerCommandResult.Fail("NO_MEDIA_SLOT", "该聚落传舍位已满");

            HouseType from = house.Type;
            house.State = HouseState.Building;
            house.StartYear = world.Year;
            house.CompleteYear = world.Year + _conf.HouseUpgradeYears;
            house.UpgradeToType = next.Value;
            _schools.AddEvent(world, world.Year, "HOUSE_UPGRADE_STARTED",
                school.Name + " 在 " + settlement.Name + " 将" + HouseTypeName(from) + "扩建为" + HouseTypeName(next.Value)
                + "（" + _conf.HouseUpgradeYears + " 年）",
                school.Id, settlement.Id);
            return PlayerCommandResult.Ok("HOUSE_UPGRADING",
                "已开始扩建：" + HouseTypeName(from) + " → " + HouseTypeName(next.Value) + "，预计 "
                + _conf.HouseUpgradeYears + " 年完成（第 " + house.CompleteYear + " 年）", house.Id);
        }

        // ---------- 行动启停 ----------

        public PlayerCommandResult StartAction(WorldState world, School school, SchoolActionType type,
            int houseId, int partnerHouseId = 0)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "玩家学派不存在");
            if (school.Status != SchoolStatus.Active) return PlayerCommandResult.Fail("SCHOOL_INACTIVE", "学派已不在册");
            House house = world.Houses.FirstOrDefault(h => h.Id == houseId && h.SchoolId == school.Id);
            if (house == null) return PlayerCommandResult.Fail("NO_HOUSE", "找不到本派院舍");
            if (house.State != HouseState.Active)
                return PlayerCommandResult.Fail("HOUSE_UNAVAILABLE", "院舍尚未建成或当前不可用");
            if (world.SchoolActions.Any(a => a.HouseId == houseId
                && (a.State == SchoolActionState.Queued || a.State == SchoolActionState.Active
                    || a.State == SchoolActionState.Withdrawing)))
                return PlayerCommandResult.Fail("HOUSE_BUSY", "该院舍已承载行动");

            // v1.13 渐进院舍：书院 → 印坊 → 电台，高级保留低级全部功能。
            // 讲学/逆化/保育/通译：任意已建成的主院舍（书院/印坊/电台）均可；
            // 传抄：印坊或电台；播送：仅电台。讲坛只能讲学（顺化/逆化）。
            if (type == SchoolActionType.Print && house.Type == HouseType.Academy)
                return PlayerCommandResult.Fail("WRONG_HOUSE", "传抄需要印坊（书院可扩建为印坊）");
            if (type == SchoolActionType.Broadcast && house.Type != HouseType.Radio)
                return PlayerCommandResult.Fail("WRONG_HOUSE", "播送需要电台（印坊可扩建为电台）");
            if (house.IsPulpit && type != SchoolActionType.TongWenLecture
                && type != SchoolActionType.ReverseLecture)
                return PlayerCommandResult.Fail("PULPIT_LECTURE_ONLY", "讲坛只能用来讲学（顺化/逆化）");

            House partner = null;
            if (type == SchoolActionType.Translate)
            {
                partner = world.Houses.FirstOrDefault(h => h.Id == partnerHouseId
                    && h.SchoolId == school.Id);
                if (partner == null || partner.IsPulpit || partner.State != HouseState.Active)
                    return PlayerCommandResult.Fail("NO_PARTNER", "通译需要另一端已建成的本派院舍（书院/印坊/电台，讲坛不可）");
                if (partner.SettlementId == house.SettlementId)
                    return PlayerCommandResult.Fail("SAME_ENDPOINT", "通译两端不能是同一聚落");
                if (world.SchoolActions.Any(a => (a.HouseId == partner.Id || a.PartnerHouseId == partner.Id)
                    && (a.State == SchoolActionState.Queued || a.State == SchoolActionState.Active
                        || a.State == SchoolActionState.Withdrawing)))
                    return PlayerCommandResult.Fail("PARTNER_BUSY", "另一端书院已承载行动");
                if (!RouteReachable(world, house.SettlementId, partner.SettlementId))
                    return PlayerCommandResult.Fail("UNREACHABLE", "通译两端之间没有可用通路");
            }

            if (type == SchoolActionType.TongWenLecture || type == SchoolActionType.ReverseLecture)
            {
                if (!HasLecturePermission(world, school, house.SettlementId))
                    return PlayerCommandResult.Fail("NO_PERMISSION", "当前聚落缺少讲学许可、支持或自治/封锁条件");
            }
            if (IsSuppressedAt(world, school, house.SettlementId))
                return PlayerCommandResult.Fail("SUPPRESSED", "该政权已对本派宣布镇压");
            if (partner != null && IsSuppressedAt(world, school, partner.SettlementId))
                return PlayerCommandResult.Fail("SUPPRESSED", "通译另一端所在政权已镇压本派");

            int cost = _schools.ActionCapacityCost(world, school.Id, type);
            if (_schools.UsedCapacity(world, school.Id) + cost > _schools.Capacity(world, school))
                return PlayerCommandResult.Fail("NO_CAPACITY", "学派容量不足");

            var action = new SchoolAction
            {
                Id = world.NextSchoolActionId++,
                SchoolId = school.Id,
                Type = type,
                HouseId = house.Id,
                PartnerHouseId = partner != null ? (int?)partner.Id : null,
                SettlementId = house.SettlementId,
                State = SchoolActionState.Queued,
                StartYear = world.Year
            };
            world.SchoolActions.Add(action);
            return PlayerCommandResult.Ok("ACTION_QUEUED", "行动已安排，将在下一年度结算时生效", action.Id);
        }

        public PlayerCommandResult StopAction(WorldState world, School school, int actionId)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "玩家学派不存在");
            SchoolAction action = world.SchoolActions.FirstOrDefault(a => a.Id == actionId
                && a.SchoolId == school.Id);
            if (action == null) return PlayerCommandResult.Fail("NO_ACTION", "找不到本派行动");
            if (action.State == SchoolActionState.Ended)
                return PlayerCommandResult.Fail("ALREADY_ENDED", "行动已结束");
            if (action.State == SchoolActionState.Queued)
            {
                action.State = SchoolActionState.Ended;
                action.EndYear = world.Year;
                _schools.AddEvent(world, world.Year, "ACTION_CANCELLED",
                    school.Name + " 取消尚未开始的行动", school.Id, action.SettlementId);
                return PlayerCommandResult.Ok("ACTION_CANCELLED", "已取消尚未开始的行动");
            }
            if (action.State == SchoolActionState.Withdrawing)
                return PlayerCommandResult.Fail("ALREADY_WITHDRAWING", "行动已在退场期");
            action.State = SchoolActionState.Withdrawing;
            action.WithdrawUntilYear = world.Year + _conf.ExitDurationYears;
            _schools.AddEvent(world, world.Year, "ACTION_WITHDRAWING",
                school.Name + " 停止行动，进入 " + _conf.ExitDurationYears + " 年退场期",
                school.Id, action.SettlementId);
            return PlayerCommandResult.Ok("ACTION_WITHDRAWING", "行动进入退场期，效果减半且仍占容量");
        }

        // ---------- tick 第 1 / 6 步：计时与启动 ----------

        public void AdvanceDurations(WorldState world, int year)
        {
            foreach (var house in world.Houses.OrderBy(h => h.Id))
            {
                if (house.State == HouseState.Building && house.CompleteYear <= year)
                {
                    house.State = HouseState.Active;
                    if (house.UpgradeToType.HasValue)
                    {
                        // v1.13：扩建完成（书院→印坊 / 印坊→电台）；Type 变为目标类型，保留低级全部功能。
                        HouseType from = house.Type;
                        house.Type = house.UpgradeToType.Value;
                        house.UpgradeToType = null;
                        _schools.AddEvent(world, year, "HOUSE_UPGRADED",
                            SchoolN(world, house.SchoolId) + " 的" + HouseTypeName(from) + "扩建为" + HouseTypeName(house.Type),
                            house.SchoolId, house.SettlementId);
                    }
                    else
                    {
                        _schools.AddEvent(world, year, "HOUSE_BUILT",
                            SchoolN(world, house.SchoolId) + " 的" + HouseTypeName(house.Type) + "建成",
                            house.SchoolId, house.SettlementId);
                    }
                }
            }

            foreach (var action in world.SchoolActions.Where(a => a.State != SchoolActionState.Ended)
                .OrderBy(a => a.Id))
            {
                House house = world.Houses.FirstOrDefault(h => h.Id == action.HouseId);
                House partner = action.PartnerHouseId.HasValue
                    ? world.Houses.FirstOrDefault(h => h.Id == action.PartnerHouseId.Value) : null;
                bool unavailable = house == null
                    || (house.State != HouseState.Active && house.State != HouseState.Underground)
                    || (action.PartnerHouseId.HasValue
                        && (partner == null || (partner.State != HouseState.Active
                            && partner.State != HouseState.Underground)));
                if (unavailable)
                {
                    action.State = SchoolActionState.Ended;
                    action.EndYear = year;
                    _schools.AddEvent(world, year, "ACTION_INTERRUPTED",
                        SchoolN(world, action.SchoolId) + " 的行动因院舍不可用而中止",
                        action.SchoolId, action.SettlementId);
                    continue;
                }
                if (action.State == SchoolActionState.Withdrawing
                    && action.WithdrawUntilYear.HasValue && action.WithdrawUntilYear.Value < year)
                {
                    action.State = SchoolActionState.Ended;
                    action.EndYear = year;
                    _schools.AddEvent(world, year, "ACTION_ENDED",
                        SchoolN(world, action.SchoolId) + " 的行动退场结束",
                        action.SchoolId, action.SettlementId);
                }
            }
        }

        /// <summary>7.7.3 第 6 步：把暂停期间安排的行动转为本年生效名单。容量不足按 ActionId 顺序拒绝。</summary>
        public void ActivateQueued(WorldState world, int year)
        {
            var queued = world.SchoolActions.Where(a => a.State == SchoolActionState.Queued)
                .OrderBy(a => a.Id).ToList();
            var usedBase = new Dictionary<int, int>();
            foreach (var school in world.Schools)
            {
                int queuedCost = queued.Where(a => a.SchoolId == school.Id)
                    .Sum(a => _schools.ActionCapacityCost(world, school.Id, a.Type));
                usedBase[school.Id] = Math.Max(0, _schools.UsedCapacity(world, school.Id) - queuedCost);
            }

            foreach (var action in queued)
            {
                School school = world.Schools.FirstOrDefault(s => s.Id == action.SchoolId);
                House house = world.Houses.FirstOrDefault(h => h.Id == action.HouseId);
                House partner = action.PartnerHouseId.HasValue
                    ? world.Houses.FirstOrDefault(h => h.Id == action.PartnerHouseId.Value) : null;
                int cost = _schools.ActionCapacityCost(world, action.SchoolId, action.Type);
                int used = usedBase.ContainsKey(action.SchoolId) ? usedBase[action.SchoolId] : 0;
                bool ok = school != null && school.Status == SchoolStatus.Active
                    && house != null && house.State == HouseState.Active
                    && (!action.PartnerHouseId.HasValue || (partner != null
                        && partner.State == HouseState.Active))
                    && used + cost <= _schools.Capacity(world, school);
                if (!ok)
                {
                    action.State = SchoolActionState.Ended;
                    action.EndYear = year;
                    _schools.AddEvent(world, year, "ACTION_CANCELLED",
                        (school != null ? school.Name : "学派") + " 的行动在生效前被取消",
                        action.SchoolId, action.SettlementId);
                    continue;
                }
                action.State = SchoolActionState.Active;
                action.StartYear = year;
                action.NextWaveYear = NextWaveYear(action.Type, year);
                usedBase[action.SchoolId] = used + cost;
                _schools.AddEvent(world, year, "ACTION_STARTED",
                    school.Name + " 启动" + ActionName(action.Type), action.SchoolId, action.SettlementId);
            }
        }

        // ---------- tick 第 6/7 步：语言修正与行动效果 ----------

        public void AddLanguageModifiers(WorldState world, LanguageModifiers modifiers, int year)
        {
            // v1.13：专属行为的语言层效果（ConserveGuard 外来采纳 ×Value、IdentityBonus 认同增量、StandardGuard 不可被官方标准改写）。
            foreach (var eff in ExclusiveEffectService.Active(world, ExclusiveEffectService.ConserveGuard, year))
                AddMultiplier(modifiers.ForeignAdoptionMultiplier, eff.TargetId, eff.Value);
            foreach (var eff in ExclusiveEffectService.Active(world, ExclusiveEffectService.IdentityBonus, year))
                AddIdentity(modifiers, eff.TargetId, eff.Value);
            foreach (var eff in ExclusiveEffectService.Active(world, ExclusiveEffectService.IdentityDrain, year))
                AddIdentity(modifiers, eff.TargetId, -eff.Value);

            foreach (var action in ActiveActions(world))
            {
                School school = world.Schools.FirstOrDefault(s => s.Id == action.SchoolId);
                if (school == null || school.Status != SchoolStatus.Active) continue;
                House house = world.Houses.FirstOrDefault(h => h.Id == action.HouseId);
                if (house == null || (house.State != HouseState.Active && house.State != HouseState.Underground))
                    continue;
                double scale = EffectScale(world, action);
                switch (action.Type)
                {
                    case SchoolActionType.TongWenLecture:
                        AddMultiplier(modifiers.InnovationMultiplier, action.SettlementId,
                            ScaleMultiplier(_conf.TeachingInnovationMultiplier, scale));
                        modifiers.StandardizationSettlements.Add(action.SettlementId);
                        AddIdentity(modifiers, action.SettlementId, _conf.LectureIdentityDelta * scale);
                        break;
                    case SchoolActionType.ReverseLecture:
                        AddMultiplier(modifiers.InnovationMultiplier, action.SettlementId,
                            ScaleMultiplier(_conf.TeachingInnovationMultiplier, scale));
                        AddIdentity(modifiers, action.SettlementId, _conf.ReverseIdentityDelta * scale);
                        break;
                    case SchoolActionType.Conserve:
                        AddMultiplier(modifiers.InnovationMultiplier, action.SettlementId,
                            ScaleMultiplier(_conf.ConserveInnovationMultiplier, scale));
                        AddMultiplier(modifiers.ForeignAdoptionMultiplier, action.SettlementId,
                            ScaleMultiplier(_conf.ConserveForeignMultiplier, scale));
                        AddIdentity(modifiers, action.SettlementId, _conf.ConserveIdentityDelta * scale);
                        break;
                    case SchoolActionType.Print:
                    case SchoolActionType.Broadcast:
                        modifiers.StandardizationSettlements.Add(action.SettlementId);
                        break;
                }
            }

            // 立说推广期：本派院舍所在聚落认同 +0.4/年（每个版本覆盖完整 3 个执行年，含到期年）。
            foreach (var revision in world.CanonRevisions.Where(r =>
                (r.State == CanonRevisionState.Pending && r.DueYear > year)
                || (r.State == CanonRevisionState.Completed && r.DueYear == year)
                || (r.State == CanonRevisionState.Pending && r.DueYear == year)).OrderBy(r => r.Id))
            {
                foreach (int settlementId in world.Houses
                    .Where(h => h.SchoolId == revision.SchoolId
                        && (h.State == HouseState.Active || h.State == HouseState.Underground))
                    .Select(h => h.SettlementId).Distinct().OrderBy(id => id))
                {
                    AddIdentity(modifiers, settlementId, _conf.CanonRevisionIdentityDelta);
                }
            }
        }

        public void ApplyPostLanguageEffects(WorldState world, int year)
        {
            foreach (var action in ActiveActions(world).OrderBy(a => a.Id))
            {
                School school = world.Schools.FirstOrDefault(s => s.Id == action.SchoolId);
                if (school == null || school.Status != SchoolStatus.Active) continue;
                House house = world.Houses.FirstOrDefault(h => h.Id == action.HouseId);
                if (house == null) continue;
                double scale = EffectScale(world, action);

                switch (action.Type)
                {
                    case SchoolActionType.TongWenLecture:
                        ApplyTongWenTeaching(world, school, action, house, scale, year);
                        break;
                    case SchoolActionType.ReverseLecture:
                        Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == action.SettlementId);
                        if (settlement != null)
                            settlement.Prestige = Clamp(settlement.Prestige
                                + _conf.ReversePrestigeGain * scale,
                                _config.Balance.Language.PrestigeMin, _config.Balance.Language.PrestigeMax);
                        break;
                    case SchoolActionType.Conserve:
                        if (action.NextWaveYear.HasValue && year >= action.NextWaveYear.Value)
                        {
                            CreateLanguageArchive(world, school, action, year);
                            action.NextWaveYear = year + Math.Max(1, _conf.ArchiveYears);
                        }
                        break;
                    case SchoolActionType.Print:
                    case SchoolActionType.Broadcast:
                        if (action.NextWaveYear.HasValue && year >= action.NextWaveYear.Value)
                        {
                            ApplyPrintWave(world, school, action, house, scale, year,
                                action.Type == SchoolActionType.Print);
                            action.NextWaveYear = year + (action.Type == SchoolActionType.Print
                                ? Math.Max(1, _conf.PrintWaveYears) : 1);
                        }
                        break;
                }
            }
        }

        private void ApplyTongWenTeaching(WorldState world, School school, SchoolAction action,
            House house, double scale, int year)
        {
            Settlement target = world.Settlements.FirstOrDefault(s => s.Id == action.SettlementId);
            if (target == null) return;
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == target.PolityId);
            if (polity == null) return;
            var core = world.Meanings.Where(m => m.IsCore).OrderBy(m => m.Id).ToList();
            if (core.Count == 0) return;

            int consistent = 0;
            foreach (var meaning in core)
            {
                LexiconEntry local = world.Lexicon.FirstOrDefault(e => e.SettlementId == target.Id
                    && e.MeaningId == meaning.Id);
                CanonForm official = _schools.GetOfficialStandardForm(world, polity, meaning.Id);
                if (local != null && official != null
                    && string.Equals(local.CurrentForm, official.Form, StringComparison.Ordinal))
                    consistent++;
            }

            double terrainMul = _config.Terrain(target.Terrain).StandardMul;
            double autonomyMul = target.AutonomyLevel >= 2
                && school.Doctrine != DoctrineCode.TongWen ? 0.5 : 1.0;
            // v1.13：被“刻石立碑/标准守护”保护的聚落，官方标准（顺化）改不动它的词形。
            if (ExclusiveEffectService.IsStandardGuarded(world, target.Id, year))
            {
                _schools.AddEvent(world, year, "STANDARD_GUARDED",
                    school.Name + " 试图顺化 " + target.Name + "，但该聚落受护于刻石/立碑，词形未被更改", school.Id, target.Id);
                return;
            }
            double chance = _conf.LectureAdoptionChance
                * (1.0 - consistent / (double)core.Count) * scale * terrainMul * autonomyMul * 1.2;
            chance = Clamp(chance, 0.0, 1.0);

            int adopted = 0;
            foreach (var meaning in core)
            {
                LexiconEntry local = world.Lexicon.FirstOrDefault(e => e.SettlementId == target.Id
                    && e.MeaningId == meaning.Id);
                CanonForm official = _schools.GetOfficialStandardForm(world, polity, meaning.Id);
                if (local == null || official == null) continue;
                if (string.Equals(local.CurrentForm, official.Form, StringComparison.Ordinal)) continue;
                if (_schools.IsLocked(world, target.Id, meaning.Id)) continue;
                double u = HashRng.Uniform01(world.Seed, year, "SCHOOL_LECTURE",
                    "a:" + action.Id + ":m:" + meaning.Id, target.Id, 0);
                if (u >= chance) continue;
                int? sourceSettlementId = polity.OfficialStandardSettlementId > 0
                    && polity.AdoptedSchoolId == null ? (int?)polity.OfficialStandardSettlementId : null;
                if (AdoptForm(world, target.Id, meaning.Id, official.Form, official.FormTokens,
                    official.FormationType, official.ComponentsJson, official.Gloss, year,
                    "SCHOOL_TONGWEN", action.HouseId, sourceSettlementId,
                    "顺化讲学：采用" + polity.Name + "官方标准"))
                    adopted++;
            }
            if (adopted > 0)
            {
                _schools.AddEvent(world, year, "TONGWEN_ADOPTION",
                    school.Name + " 在 " + target.Name + " 推动 " + adopted + " 个词改用官方标准",
                    school.Id, target.Id);
            }
        }

        private void ApplyPrintWave(WorldState world, School school, SchoolAction action, House house,
            double scale, int year, bool isPrint)
        {
            CanonVersion canon = _schools.GetCurrentCanon(world, school.Id);
            if (canon == null) return;
            Settlement source = world.Settlements.FirstOrDefault(s => s.Id == house.SettlementId);
            if (source == null) return;
            int maxWords = isPrint ? _conf.PrintMaxWords : _conf.BroadcastMaxWords;
            double baseChance = isPrint ? _conf.PrintAdoptionChance : _conf.BroadcastAdoptionChance;
            double identityDelta = isPrint ? _conf.PrintIdentityDelta : _conf.BroadcastIdentityDelta;
            double standingGain = isPrint ? _conf.PrintStandingPerAdoption : _conf.BroadcastStandingPerAdoption;
            double terrainMul = isPrint ? _config.Terrain(source.Terrain).StandardMul : 1.0;
            int adopted = 0;

            foreach (var target in world.Settlements.Where(s => s.Status == SettlementStatus.Active
                && s.Id != source.Id).OrderBy(s => s.Id))
            {
                if (target.IsBlockaded) continue;
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == target.PolityId);
                var candidates = canon.Forms.OrderBy(f => f.MeaningId)
                    .Where(f => world.Lexicon.Any(e => e.SettlementId == target.Id && e.MeaningId == f.MeaningId
                        && e.CurrentForm != f.Form))
                    .Where(f => !_schools.IsLocked(world, target.Id, f.MeaningId))
                    .Take(maxWords).ToList();
                foreach (var form in candidates)
                {
                    LexiconEntry local = world.Lexicon.FirstOrDefault(e => e.SettlementId == target.Id
                        && e.MeaningId == form.MeaningId);
                    if (local == null || local.CurrentForm == form.Form) continue;
                    CanonForm official = _schools.GetOfficialStandardForm(world, polity, form.MeaningId);
                    bool consistent = official != null
                        && string.Equals(official.Form, form.Form, StringComparison.Ordinal);
                    // 6.4 / 7.2：文化协定 ×1.2；来源政权为宗主、目标政权为附庸 ×1.2。
                    double treatyMul = LinguaTide.Engine.Politics.TreatyMath.Transmission(
                        world, source.PolityId, target.PolityId);
                    double chance = baseChance * scale * terrainMul * (consistent ? 1.2 : 0.8) * treatyMul;
                    chance = Clamp(chance, 0.0, 1.0);
                    double u = HashRng.Uniform01(world.Seed, year, isPrint ? "SCHOOL_PRINT" : "SCHOOL_BROADCAST",
                        "a:" + action.Id + ":m:" + form.MeaningId, target.Id, 0);
                    if (u >= chance) continue;
                    if (AdoptForm(world, target.Id, form.MeaningId, form.Form, form.FormTokens,
                        form.FormationType, form.ComponentsJson, form.Gloss, year,
                        isPrint ? "SCHOOL_PRINT" : "SCHOOL_BROADCAST", action.HouseId,
                        source.Id, (isPrint ? "传抄" : "播送") + "：采用" + school.Name + "经典范本"))
                    {
                        adopted++;
                        target.LanguageIdentity = Clamp(target.LanguageIdentity
                            + identityDelta * (consistent ? 0.7 : 1.2) * scale, 0, 100);
                        _schools.ChangeStanding(world, school, standingGain);
                    }
                }
            }
            if (adopted > 0)
            {
                _schools.AddEvent(world, year, isPrint ? "PRINT_WAVE" : "BROADCAST_WAVE",
                    school.Name + " 的" + (isPrint ? "印坊" : "电台") + "在 " + source.Name + " 输出，采纳 "
                    + adopted + " 条", school.Id, source.Id);
            }
        }

        private void CreateLanguageArchive(WorldState world, School school, SchoolAction action, int year)
        {
            Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == action.SettlementId);
            if (settlement == null) return;
            var forms = world.Meanings.Where(m => m.IsCore).OrderBy(m => m.Id)
                .Select(m => world.Lexicon.FirstOrDefault(e => e.SettlementId == settlement.Id
                    && e.MeaningId == m.Id))
                .Where(e => e != null)
                .Select(e => new ArchiveForm { MeaningId = e.MeaningId, Form = e.CurrentForm })
                .ToList();
            world.LanguageArchives.Add(new LanguageArchive
            {
                Id = world.NextLanguageArchiveId++,
                SchoolId = school.Id,
                SettlementId = settlement.Id,
                Year = year,
                Forms = forms
            });
            _schools.AddEvent(world, year, "LANGUAGE_ARCHIVE",
                school.Name + " 在 " + settlement.Name + " 留下语言档案", school.Id, settlement.Id);
        }

        private bool AdoptForm(WorldState world, int settlementId, int meaningId, string form,
            List<string> tokens, string formationType, string componentsJson, string gloss,
            int year, string cause, int? houseId, int? sourceSettlementId, string detail)
        {
            LexiconEntry entry = world.Lexicon.FirstOrDefault(e => e.SettlementId == settlementId
                && e.MeaningId == meaningId);
            if (entry == null || entry.CurrentForm == form) return false;
            string oldForm = entry.CurrentForm;
            var oldTokens = new List<string>(entry.FormTokens);
            entry.FormTokens = new List<string>(tokens);
            entry.CurrentForm = form;
            entry.UpdatedYear = year;
            entry.UpdatedCause = cause;
            entry.FormationType = formationType;
            entry.ComponentsJson = componentsJson;
            entry.Gloss = gloss;
            world.FormHistory.Add(new FormHistoryEntry
            {
                Id = world.NextHistoryId++,
                SettlementId = settlementId,
                MeaningId = meaningId,
                Year = year,
                Cause = cause,
                RuleId = null,
                SourceSettlementId = sourceSettlementId,
                OldTokens = oldTokens,
                NewTokens = new List<string>(tokens),
                OldForm = oldForm,
                NewForm = form,
                Detail = detail
            });
            return true;
        }

        // ---------- tick 第 8 步：支持度 ----------

        public void SettleAnnualSupport(WorldState world, int year)
        {
            var schools = world.Schools.Where(s => s.Status == SchoolStatus.Active)
                .OrderBy(s => s.Id).ToList();
            if (schools.Count == 0) return;
            var active = world.Settlements.Where(s => s.Status == SettlementStatus.Active).ToList();
            var deltas = new Dictionary<long, double>();
            var actionGains = new Dictionary<long, double>();

            foreach (var school in schools)
            {
                foreach (var settlement in active)
                {
                    long key = Key(school.Id, settlement.Id);
                    var houses = world.Houses.Where(h => h.SchoolId == school.Id
                        && h.SettlementId == settlement.Id && h.State != HouseState.Destroyed).ToList();
                    double support = _schools.Support(world, school.Id, settlement.Id);
                    Polity settlementPolity = world.Polities.FirstOrDefault(p => p.Id == settlement.PolityId);
                    bool underMartyr = settlementPolity != null && world.Martyrs.Any(m =>
                        m.SchoolId == school.Id && m.PolityId == settlementPolity.Id
                        && m.StartYear <= year && year <= m.EndYear);
                    if (support <= 0 && houses.Count == 0 && !underMartyr) continue;

                    double gain = 0;
                    var actions = ActiveActions(world)
                        .Where(a => a.SchoolId == school.Id && ActionAffectsSettlement(world, a, settlement.Id))
                        .ToList();
                    if (actions.Count > 0)
                    {
                        foreach (var action in actions)
                            gain += SupportGain(world, school, action, settlement.Id);
                    }
                    actionGains[key] = gain;

                    bool hasActiveHouse = false;
                    bool hasSuppressedHouse = false;
                    foreach (var house in houses)
                    {
                        if (house.State == HouseState.Active || house.State == HouseState.Underground)
                            hasActiveHouse = true;
                        Polity polity = world.Polities.FirstOrDefault(p => p.Id == settlement.PolityId);
                        if (house.State == HouseState.Seized
                            || (polity != null && polity.SuppressedSchoolIds.Contains(school.Id)))
                            hasSuppressedHouse = true;
                    }

                    double delta;
                    if (actions.Count > 0)
                        delta = gain;
                    else if (hasActiveHouse)
                        // v1.13：闲置院舍的自动增长到 supportIdleHouseCap（默认 80）为止；不越线、不溢出，
                        // 80 以上的支持只能靠讲学/保育/通译/制度推高（否则所有有院舍的聚落都会自动长到 100）。
                        delta = support < _conf.SupportIdleHouseCap
                            ? Math.Min(_conf.SupportIdleHouse, _conf.SupportIdleHouseCap - support)
                            : 0.0;
                    else
                        delta = _conf.SupportNoHouse;
                    if (hasSuppressedHouse) delta += _conf.SupportSuppressed;

                    // 殉道者效应（10 年，上限 40）。
                    if (underMartyr && support < _conf.SupportMartyrCap)
                        delta += _conf.SupportMartyrGain;

                    // 政权采本派经典（上限 40）。
                    if (settlementPolity != null && settlementPolity.AdoptedSchoolId == school.Id
                        && support < _conf.SupportCanonAdoptedCap)
                        delta += _conf.SupportCanonAdoptedGain;

                    deltas[key] = Clamp(delta, -_conf.SupportAnnualClamp, _conf.SupportAnnualClamp);
                }
            }

            // 同聚落其他学派讲学/保育的竞争：净变化 = 己方增益 − 0.5 × 对方增益，下限 0。
            foreach (var school in schools)
            {
                foreach (var settlement in active)
                {
                    long key = Key(school.Id, settlement.Id);
                    if (!deltas.ContainsKey(key)) continue;
                    double own = actionGains[key];
                    double other = 0;
                    foreach (var otherSchool in schools.Where(s => s.Id != school.Id))
                    {
                        long otherKey = Key(otherSchool.Id, settlement.Id);
                        double value;
                        if (actionGains.TryGetValue(otherKey, out value)) other += value;
                    }
                    if (other > 0 && own > 0)
                        deltas[key] = Math.Max(0, own - 0.5 * other);
                }
            }

            // v1.13：院舍自动产出——名望 +0.05/院舍·年（随时代加成），且乘以“剩余空间”(1 − 名望/100)：
            // 名望越高自然增长越慢（名望 30 → ×0.7、80 → ×0.2），越接近上限越趋零，避免无衰减地顶到 100。
            // 支持的“闲置院舍 +0.3/年”已在上面按 supportIdleHouseCap 封顶结算，这里不再重复累加。
            foreach (var school in schools)
            {
                int activeHouses = world.Houses.Count(h => h.SchoolId == school.Id
                    && h.State == HouseState.Active);
                if (activeHouses == 0) continue;
                double eraBonus = world.Era == Era.Broadcast ? 0.3
                    : world.Era == Era.Print ? 0.2
                    : world.Era == Era.Script ? 0.1 : 0.0;
                double rawStanding = Math.Min(1.0, activeHouses * (0.05 + eraBonus * 0.05));
                double damp = Math.Max(0.0, 1.0 - school.Standing / _conf.StandingMax);
                double standingGain = rawStanding * damp;
                if (standingGain > 0)
                    _schools.ChangeStanding(world, school, standingGain);
            }

            // 先按单派年度上限写入，再按“聚落支持合计 ≤100”约束。
            var pending = new Dictionary<long, double>();
            foreach (var school in schools)
            {
                foreach (var settlement in active)
                {
                    long key = Key(school.Id, settlement.Id);
                    double delta;
                    if (!deltas.TryGetValue(key, out delta)) continue;
                    double current = _schools.Support(world, school.Id, settlement.Id);
                    pending[key] = Clamp(current + delta, 0, _conf.SupportMax);
                }
            }
            foreach (var settlement in active.OrderBy(s => s.Id))
            {
                var keys = schools.Select(s => Key(s.Id, settlement.Id))
                    .Where(pending.ContainsKey).ToList();
                double total = keys.Sum(k => pending[k]);
                if (total > _conf.SupportMax && total > 0)
                {
                    double scale = _conf.SupportMax / total;
                    foreach (var key in keys) pending[key] *= scale;
                }
            }
            foreach (var school in schools)
            {
                foreach (var settlement in active)
                {
                    long key = Key(school.Id, settlement.Id);
                    double value;
                    if (!pending.TryGetValue(key, out value)) continue;
                    _schools.AddOrSetSupport(world, school.Id, settlement.Id, value);
                }
            }
        }

        public double EffectiveIntelligibilityBonus(WorldState world, int a, int b)
        {
            double best = 0;
            foreach (var action in ActiveActions(world).Where(act => act.Type == SchoolActionType.Translate))
            {
                if (action.PartnerHouseId == null) continue;
                House h1 = world.Houses.FirstOrDefault(h => h.Id == action.HouseId);
                House h2 = world.Houses.FirstOrDefault(h => h.Id == action.PartnerHouseId.Value);
                if (h1 == null || h2 == null) continue;
                bool matches = (h1.SettlementId == a && h2.SettlementId == b)
                    || (h1.SettlementId == b && h2.SettlementId == a);
                if (!matches) continue;
                double value = _conf.TranslationIntelligibilityBonus * EffectScale(world, action);
                if (value > best) best = value;
            }
            if (world.PoliticsEnabled)
            {
                var aSettlement = world.Settlements.FirstOrDefault(s => s.Id == a);
                var bSettlement = world.Settlements.FirstOrDefault(s => s.Id == b);
                // v1.12：双语行政改为按聚落（TargetSettlementId）：任一端聚落有双语行政即计入。
                if (aSettlement != null && bSettlement != null
                    && world.PolityLanguageActions.Any(action =>
                        action.State == PolityLanguageActionState.Active
                        && action.Type == PolityLanguageActionType.BilingualAdmin
                        && (action.TargetSettlementId == aSettlement.Id || action.TargetSettlementId == bSettlement.Id)))
                    best = Math.Max(best, 10.0);
            }
            // v1.13：专属行为带来的互通加成（对照词典 +15、双语学堂 +10、通商译馆 +5/年、广播译音 +5）。
            double exclusive = ExclusiveEffectService.TranslateBonusFor(world, a, b, world.Year);
            if (exclusive > 0) best = Math.Max(best, exclusive);
            return best;
        }

        public bool HasLecturePermission(WorldState world, School school, int settlementId)
        {
            Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == settlementId);
            if (settlement == null) return false;
            // v1.13：本派在本地已有建成的讲坛（IsPulpit）——讲坛本身即讲学许可（且只能讲学），
            // 用于在尚无支持的新聚落先落脚、靠讲学把支持养到 20 再建正式书院（否则支持永远起不来）。
            if (world.Houses.Any(h => h.SchoolId == school.Id && h.SettlementId == settlementId
                && h.IsPulpit && h.State == HouseState.Active)) return true;
            if (_schools.Support(world, school.Id, settlementId) >= _conf.LectureMinSupport) return true;
            if (settlement.IsBlockaded) return true;
            if (settlement.AutonomyLevel >= 2) return true;
            return _schools.HasActivePermit(world, school.Id, settlement.PolityId)
                || _schools.HasActiveDelegation(world, school.Id, settlement.PolityId);
        }

        public bool IsSuppressedAt(WorldState world, School school, int settlementId)
        {
            Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == settlementId);
            return settlement != null && _schools.IsSchoolSuppressed(world, school.Id, settlement.PolityId);
        }

        public bool RouteReachable(WorldState world, int fromSettlementId, int toSettlementId)
        {
            if (fromSettlementId == toSettlementId) return true;
            var adj = new Dictionary<int, List<int>>();
            foreach (var route in world.Routes.OrderBy(r => r.Id))
            {
                if (route.Passability <= 0) continue;
                if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= world.Year) continue;
                Settlement a = world.Settlements.FirstOrDefault(s => s.Id == route.FromSettlementId);
                Settlement b = world.Settlements.FirstOrDefault(s => s.Id == route.ToSettlementId);
                if (a == null || b == null || a.Status != SettlementStatus.Active
                    || b.Status != SettlementStatus.Active) continue;
                AddAdj(adj, a.Id, b.Id);
                AddAdj(adj, b.Id, a.Id);
            }
            var seen = new HashSet<int>();
            var queue = new Queue<int>();
            seen.Add(fromSettlementId);
            queue.Enqueue(fromSettlementId);
            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                if (current == toSettlementId) return true;
                List<int> next;
                if (!adj.TryGetValue(current, out next)) continue;
                foreach (int id in next)
                    if (seen.Add(id)) queue.Enqueue(id);
            }
            return false;
        }

        // ---------- 查询 ----------

        public IEnumerable<SchoolAction> ActiveActions(WorldState world)
        {
            return world.SchoolActions.Where(a => a.State == SchoolActionState.Active
                || a.State == SchoolActionState.Withdrawing).OrderBy(a => a.Id);
        }

        public double EffectScale(WorldState world, SchoolAction action)
        {
            double scale = 1.0;
            if (action.State == SchoolActionState.Withdrawing) scale *= _conf.ExitEffectMultiplier;
            House house = world.Houses.FirstOrDefault(h => h.Id == action.HouseId);
            if (house != null && house.State == HouseState.Underground)
                scale *= _conf.UndergroundEffectMultiplier;
            if (action.PartnerHouseId.HasValue)
            {
                House partner = world.Houses.FirstOrDefault(h => h.Id == action.PartnerHouseId.Value);
                if (partner != null && partner.State == HouseState.Underground)
                    scale *= _conf.UndergroundEffectMultiplier;
            }
            return scale;
        }

        public string ActionName(SchoolActionType type)
        {
            switch (type)
            {
                case SchoolActionType.TongWenLecture: return "顺化讲学";
                case SchoolActionType.ReverseLecture: return "逆化讲学";
                case SchoolActionType.Conserve: return "保育";
                case SchoolActionType.Translate: return "通译";
                case SchoolActionType.Print: return "传抄";
                case SchoolActionType.Broadcast: return "播送";
                default: return type.ToString();
            }
        }

        private double SupportGain(WorldState world, School school, SchoolAction action, int settlementId)
        {
            double baseGain = 0;
            if (action.Type == SchoolActionType.TongWenLecture
                || action.Type == SchoolActionType.ReverseLecture)
                baseGain = _conf.SupportLectureGain;
            else if (action.Type == SchoolActionType.Conserve)
                baseGain = _conf.SupportConserveGain;
            else if (action.Type == SchoolActionType.Translate)
                baseGain = _conf.SupportTranslateGain;
            if (baseGain <= 0) return 0;
            return baseGain * _schools.DoctrineAffinity(world, school.Doctrine, settlementId)
                * EffectScale(world, action);
        }

        private bool ActionAffectsSettlement(WorldState world, SchoolAction action, int settlementId)
        {
            if (action.SettlementId == settlementId) return true;
            if (action.Type != SchoolActionType.Translate || !action.PartnerHouseId.HasValue) return false;
            House partner = world.Houses.FirstOrDefault(h => h.Id == action.PartnerHouseId.Value);
            return partner != null && partner.SettlementId == settlementId;
        }

        private static bool AddMultiplier(Dictionary<int, double> map, int id, double value)
        {
            double current;
            map.TryGetValue(id, out current);
            map[id] = current <= 0 ? value : current * value;
            return true;
        }

        private static void AddIdentity(LanguageModifiers modifiers, int settlementId, double delta)
        {
            double current;
            modifiers.IdentityDelta.TryGetValue(settlementId, out current);
            modifiers.IdentityDelta[settlementId] = current + delta;
        }

        private static double ScaleMultiplier(double target, double scale)
        {
            return 1.0 + (target - 1.0) * scale;
        }

        private static string HouseTypeName(HouseType type)
        {
            switch (type)
            {
                case HouseType.Academy: return "书院";
                case HouseType.Printshop: return "印坊";
                case HouseType.Radio: return "电台";
                default: return type.ToString();
            }
        }

        private string SchoolN(WorldState world, int schoolId)
        {
            School school = world.Schools.FirstOrDefault(s => s.Id == schoolId);
            return school != null ? school.Name : "学派";
        }

        private int? NextWaveYear(SchoolActionType type, int year)
        {
            if (type == SchoolActionType.Broadcast) return year + 1;
            if (type == SchoolActionType.Print) return year + Math.Max(1, _conf.PrintWaveYears);
            if (type == SchoolActionType.Conserve) return year + Math.Max(1, _conf.ArchiveYears);
            return null;
        }

        private static void AddAdj(Dictionary<int, List<int>> map, int a, int b)
        {
            List<int> list;
            if (!map.TryGetValue(a, out list))
            {
                list = new List<int>();
                map[a] = list;
            }
            if (!list.Contains(b)) list.Add(b);
        }

        private static long Key(int schoolId, int settlementId)
        {
            return ((long)schoolId << 32) | (uint)settlementId;
        }

        private static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}
