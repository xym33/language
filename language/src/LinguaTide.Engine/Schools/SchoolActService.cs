using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Schools
{
    /// <summary>
    /// v1.13：玩家一次性“实施行为”——发展（A 类巩固 / B 类扩张）、专属（按主张+时代）、争夺（按对方学派共享冷却）。
    /// 所有行为消耗 1 行动点；院舍持续行为（讲学/保育/通译/传抄/播送）不在此处，是院舍属性。
    /// </summary>
    public sealed class SchoolActService
    {
        private const int CompeteCooldownYears = 5;
        private const int DevelopCooldownYears = 5;
        private const int DevelopShortCooldownYears = 3;

        private readonly GameConfig _config;
        private readonly SchoolService _schools;
        private readonly SchoolActionService _actions;

        public SchoolActService(GameConfig config, SchoolService schools, SchoolActionService actions = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _schools = schools ?? throw new ArgumentNullException(nameof(schools));
            _actions = actions ?? new SchoolActionService(config, schools);
        }

        private static string CooldownKey(string type, int targetId)
        {
            return type + ":" + targetId;
        }

        /// <summary>
        /// 发展类行为按“学派 × 聚落”独立冷却；其他学派在同一聚落的行动不能阻塞本派。
        /// 讲坛按是否已有本派讲坛（House）判定，不使用这个冷却键。
        /// </summary>
        public static string DevelopCooldownKey(string type, int schoolId, int settlementId)
        {
            return type + ":" + schoolId + ":" + settlementId;
        }

        private static bool OnCooldown(WorldState world, int year, string key, int years)
        {
            int last;
            if (world.Cooldowns != null && world.Cooldowns.TryGetValue(key, out last))
                return year - last < years;
            return false;
        }

        private static void MarkCooldown(WorldState world, int year, string key)
        {
            if (world.Cooldowns == null) world.Cooldowns = new Dictionary<string, int>();
            world.Cooldowns[key] = year;
        }

        private static double EraMul(WorldState world)
        {
            switch (world.Era)
            {
                case Era.Broadcast: return 1.6;
                case Era.Print: return 1.4;
                case Era.Script: return 1.2;
                default: return 1.0;
            }
        }

        // ============ 发展行为 ============

        public PlayerCommandResult Develop(School school, WorldState world, string actionCode, int settlementId)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            Settlement st = world.Settlements.FirstOrDefault(s => s.Id == settlementId
                && s.Status == SettlementStatus.Active);
            if (st == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");

            switch ((actionCode ?? string.Empty).ToLowerInvariant())
            {
                case "rally": // 凝聚信众（A类·一次性）：支持 +1、名望 +0.3，需已建舍
                    {
                        if (!HasHouseAt(world, school.Id, settlementId))
                            return PlayerCommandResult.Fail("NO_HOUSE_HERE", "该聚落没有本派院舍");
                        if (OnCooldown(world, world.Year, DevelopCooldownKey("DEV_RALLY", school.Id, settlementId), DevelopCooldownYears))
                            return PlayerCommandResult.Fail("COOLDOWN", "本派在该聚落凝聚信众冷却未满（5 年）");
                        _schools.AddOrSetSupport(world, school.Id, settlementId,
                            Math.Min(100, _schools.Support(world, school.Id, settlementId) + 1));
                        _schools.ChangeStanding(world, school, 0.3);
                        MarkCooldown(world, world.Year, DevelopCooldownKey("DEV_RALLY", school.Id, settlementId));
                        _schools.AddEvent(world, world.Year, "DEVELOPED",
                            school.Name + " 在 " + st.Name + " 凝聚信众（支持 +1，名望 +0.3）", school.Id, settlementId);
                        return PlayerCommandResult.Ok("DEVELOPED", "凝聚信众：该聚落支持 +1、名望 +0.3");
                    }
                case "book": // 著书立说（A类·一次性）：名望 +2，花支持 10
                    {
                        if (!HasHouseAt(world, school.Id, settlementId))
                            return PlayerCommandResult.Fail("NO_HOUSE_HERE", "该聚落没有本派院舍");
                        double sup = _schools.Support(world, school.Id, settlementId);
                        if (sup < 10)
                            return PlayerCommandResult.Fail("SUPPORT_TOO_LOW", "该聚落本派支持不足 10，无从著书");
                        if (OnCooldown(world, world.Year, DevelopCooldownKey("DEV_BOOK", school.Id, settlementId), DevelopCooldownYears))
                            return PlayerCommandResult.Fail("COOLDOWN", "本派在该聚落著书冷却未满（5 年）");
                        _schools.AddOrSetSupport(world, school.Id, settlementId, Math.Max(0, sup - 10));
                        _schools.ChangeStanding(world, school, 2.0);
                        MarkCooldown(world, world.Year, DevelopCooldownKey("DEV_BOOK", school.Id, settlementId));
                        _schools.AddEvent(world, world.Year, "DEVELOPED",
                            school.Name + " 在 " + st.Name + " 著书立说（支持 −10，名望 +2）", school.Id, settlementId);
                        return PlayerCommandResult.Ok("DEVELOPED", "著书立说：名望 +2，该聚落支持 −10");
                    }
                case "notes": // 收录讲义（A类·一次性）：支持 +0.5、名望 +0.5
                    {
                        if (!HasHouseAt(world, school.Id, settlementId))
                            return PlayerCommandResult.Fail("NO_HOUSE_HERE", "该聚落没有本派院舍");
                        if (OnCooldown(world, world.Year, DevelopCooldownKey("DEV_NOTES", school.Id, settlementId), DevelopShortCooldownYears))
                            return PlayerCommandResult.Fail("COOLDOWN", "本派在该聚落收录讲义冷却未满（3 年）");
                        _schools.AddOrSetSupport(world, school.Id, settlementId,
                            Math.Min(100, _schools.Support(world, school.Id, settlementId) + 0.5));
                        _schools.ChangeStanding(world, school, 0.5);
                        MarkCooldown(world, world.Year, DevelopCooldownKey("DEV_NOTES", school.Id, settlementId));
                        _schools.AddEvent(world, world.Year, "DEVELOPED",
                            school.Name + " 在 " + st.Name + " 收录讲义（支持 +0.5，名望 +0.5）", school.Id, settlementId);
                        return PlayerCommandResult.Ok("DEVELOPED", "收录讲义：该聚落支持 +0.5、名望 +0.5");
                    }
                case "pulpit": // 设讲坛（B类·一次性建成后持续）：名望 4，建 2 年，不占讲舍位、只能讲学
                    {
                        // v1.13：讲坛按学派独立——同一聚落不同学派可各设一座；只用 House 记录判定本派是否已设，
                        // 不再使用按聚落全局加锁的 DEV_PULPIT 冷却（否则一派设坛会锁死其他学派 999 年）。
                        bool ownPulpitHere = world.Houses.Any(h => h.SchoolId == school.Id
                            && h.SettlementId == settlementId && h.IsPulpit && h.State != HouseState.Destroyed);
                        if (ownPulpitHere)
                            return PlayerCommandResult.Fail("ALREADY_PULPIT", "本派在该聚落已设过讲坛");
                        if (HasHouseAt(world, school.Id, settlementId))
                            return PlayerCommandResult.Fail("HAS_HOUSE", "该聚落已有本派院舍，无需设讲坛");
                        if (school.Standing < 4)
                            return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 4");
                        bool adjacent = IsAdjacentToOwnHouse(world, school.Id, settlementId);
                        if (!adjacent)
                            return PlayerCommandResult.Fail("NOT_ADJACENT", "讲坛只能设在已建舍聚落的相邻/通路直达聚落");
                        _schools.ChangeStanding(world, school, -4.0);
                        world.Houses.Add(new House
                        {
                            Id = world.NextHouseId++,
                            SchoolId = school.Id,
                            SettlementId = settlementId,
                            Type = HouseType.Academy,
                            State = HouseState.Building,
                            StartYear = world.Year,
                            CompleteYear = world.Year + 2,
                            IsPulpit = true
                        });
                        _schools.AddEvent(world, world.Year, "DEVELOPED",
                            school.Name + " 在 " + st.Name + " 设立讲坛（名望 −4，2 年建成）", school.Id, settlementId);
                        return PlayerCommandResult.Ok("DEVELOPED", "已设讲坛：2 年建成，不占讲舍位、建成后可在该聚落讲学（以讲学积累支持，之后可升格为正式书院）");
                    }
                case "tour": // 巡回讲学（B类·一次性）：2–3 个邻接聚落各支持 +1，冷却 5 年
                    {
                        if (OnCooldown(world, world.Year, CooldownKey("DEV_TOUR", school.Id), DevelopCooldownYears))
                            return PlayerCommandResult.Fail("COOLDOWN", "巡回讲学冷却未满（5 年）");
                        var targets = AdjacentSettlements(world, school.Id, settlementId)
                            .Where(x => x.Id != settlementId).Take(3).ToList();
                        if (targets.Count == 0)
                            return PlayerCommandResult.Fail("NO_TARGET", "该聚落周围没有可巡回的相邻聚落");
                        foreach (var t in targets)
                        {
                            _schools.AddOrSetSupport(world, school.Id, t.Id,
                                Math.Min(100, _schools.Support(world, school.Id, t.Id) + 1));
                        }
                        MarkCooldown(world, world.Year, CooldownKey("DEV_TOUR", school.Id));
                        _schools.AddEvent(world, world.Year, "DEVELOPED",
                            school.Name + " 在 " + st.Name + " 周边 " + targets.Count + " 个聚落巡回讲学（各支持 +1）",
                            school.Id, settlementId);
                        return PlayerCommandResult.Ok("DEVELOPED", "巡回讲学：" + targets.Count + " 个相邻聚落各支持 +1");
                    }
                case "liaison": // 设联络处（B类·一次性）：名望 2，该聚落对你“有接触”，名望 +1
                    {
                        if (OnCooldown(world, world.Year, DevelopCooldownKey("DEV_LIAISON", school.Id, settlementId), 999))
                            return PlayerCommandResult.Fail("ALREADY_LIAISON", "本派在该聚落已设过联络处");
                        if (!IsAdjacentToOwnHouse(world, school.Id, settlementId))
                            return PlayerCommandResult.Fail("NOT_ADJACENT", "联络处只能设在已建舍聚落的相邻/通路直达聚落");
                        if (school.Standing < 2)
                            return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 2");
                        _schools.ChangeStanding(world, school, -2.0);
                        _schools.AddOrSetSupport(world, school.Id, settlementId,
                            Math.Min(100, _schools.Support(world, school.Id, settlementId) + 0.5));
                        _schools.ChangeStanding(world, school, 1.0);
                        MarkCooldown(world, world.Year, DevelopCooldownKey("DEV_LIAISON", school.Id, settlementId));
                        _schools.AddEvent(world, world.Year, "DEVELOPED",
                            school.Name + " 在 " + st.Name + " 设立联络处（名望净 −1，该聚落获得接触）", school.Id, settlementId);
                        return PlayerCommandResult.Ok("DEVELOPED", "设联络处：该聚落对你有了接触（名望净 −1）");
                    }
                case "organize": // 组织信众（B类·一次性）：该聚落支持 +2，冷却 3 年，镇压倾向 +
                    {
                        if (OnCooldown(world, world.Year, DevelopCooldownKey("DEV_ORGANIZE", school.Id, settlementId), DevelopShortCooldownYears))
                            return PlayerCommandResult.Fail("COOLDOWN", "本派在该聚落组织信众冷却未满（3 年）");
                        _schools.AddOrSetSupport(world, school.Id, settlementId,
                            Math.Min(100, _schools.Support(world, school.Id, settlementId) + 2));
                        Polity polity = world.Polities.FirstOrDefault(p => p.Id == st.PolityId);
                        MarkCooldown(world, world.Year, DevelopCooldownKey("DEV_ORGANIZE", school.Id, settlementId));
                        _schools.AddEvent(world, world.Year, "DEVELOPED",
                            school.Name + " 在 " + st.Name + " 组织信众（支持 +2，可能招致政权注意）", school.Id, settlementId);
                        return PlayerCommandResult.Ok("DEVELOPED", "组织信众：该聚落支持 +2（政权会注意到你）");
                    }
                default:
                    return PlayerCommandResult.Fail("UNKNOWN_ACTION", "未知的发展行为");
            }
        }

        /// <summary>v1.13：把某聚落的核心词形按本派当前范本对齐（按比例抽样，确定性哈希）。</summary>
        private void AlignSettlementToCanon(WorldState world, School school, int settlementId, double ratio)
        {
            var canon = _schools.GetCurrentCanon(world, school.Id);
            if (canon == null) return;
            foreach (var form in canon.Forms)
            {
                if (form.Form == null) continue;
                double roll = HashRng.Uniform01(world.Seed, world.Year, "EXCLUSIVE_ALIGN",
                    "m:" + form.MeaningId, school.Id, settlementId);
                if (roll >= ratio) continue;
                var entry = world.Lexicon.FirstOrDefault(e => e.SettlementId == settlementId
                    && e.MeaningId == form.MeaningId);
                if (entry == null || entry.CurrentForm == form.Form) continue;
                entry.CurrentForm = form.Form;
                entry.FormTokens = new List<string>(form.FormTokens ?? new List<string>());
                entry.UpdatedYear = world.Year;
                entry.UpdatedCause = "EXCLUSIVE_EXAM";
            }
        }

        /// <summary>v1.13：与某聚落有直接通路的邻接聚落（按 Id 排序，确定性）。</summary>
        private static List<Settlement> NeighborSettlements(WorldState world, int settlementId)
        {
            var ids = new HashSet<int>();
            foreach (var r in world.Routes)
            {
                if (r.FromSettlementId == settlementId) ids.Add(r.ToSettlementId);
                else if (r.ToSettlementId == settlementId) ids.Add(r.FromSettlementId);
            }
            return world.Settlements.Where(s => ids.Contains(s.Id) && s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id).ToList();
        }

        private static Settlement PickPartnerSettlement(WorldState world, School school, int settlementId)
        {
            return NeighborSettlements(world, settlementId).FirstOrDefault();
        }

        private static bool HasHouseAt(WorldState world, int schoolId, int settlementId)
        {
            return world.Houses.Any(h => h.SchoolId == schoolId && h.SettlementId == settlementId
                && h.State != HouseState.Destroyed);
        }

        private bool IsAdjacentToOwnHouse(WorldState world, int schoolId, int settlementId)
        {
            var ownHouseSettlement = new HashSet<int>(world.Houses
                .Where(h => h.SchoolId == schoolId && h.State != HouseState.Destroyed)
                .Select(h => h.SettlementId));
            if (ownHouseSettlement.Count == 0) return false;
            if (ownHouseSettlement.Contains(settlementId)) return false;
            foreach (var r in world.Routes)
            {
                int a = r.FromSettlementId, b = r.ToSettlementId;
                if ((a == settlementId && ownHouseSettlement.Contains(b))
                    || (b == settlementId && ownHouseSettlement.Contains(a))) return true;
            }
            return false;
        }

        private IEnumerable<Settlement> AdjacentSettlements(WorldState world, int schoolId, int settlementId)
        {
            var ids = new HashSet<int> { settlementId };
            foreach (var r in world.Routes)
            {
                if (r.FromSettlementId == settlementId) ids.Add(r.ToSettlementId);
                if (r.ToSettlementId == settlementId) ids.Add(r.FromSettlementId);
            }
            return world.Settlements.Where(s => s.Status == SettlementStatus.Active && ids.Contains(s.Id))
                .OrderBy(s => s.Id);
        }

        // ============ 专属行为 ============

        /// <summary>专属行为：按主张 + 时代解锁；统一消耗 1 行动点 + 名望（部分扣支持）。</summary>
        public PlayerCommandResult Exclusive(School school, WorldState world, string actionCode,
            int targetSettlementId, int targetId2 = 0)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            string code = (actionCode ?? string.Empty).ToLowerInvariant();
            Settlement st = world.Settlements.FirstOrDefault(s => s.Id == targetSettlementId
                && s.Status == SettlementStatus.Active);

            switch (code)
            {
                // ---- 同文 ----
                case "tongwen_promote": // 官话推广：名望 5 → 该政权“范本一致率”+0.1（1 年），接纳度 +5；境内本派支持 −1
                    {
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        if (target == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        if (school.Standing < 5) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 5");
                        Polity polity = world.Polities.FirstOrDefault(p => p.Id == target.PolityId);
                        if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "目标聚落无所属政权");
                        _schools.ChangeStanding(world, school, -5.0);
                        var rel = _schools.GetOrCreatePolityRelation(world, school.Id, polity.Id);
                        // v1.13：倾向度 = 立国家学派的加分项；若已是该政权国家学派，效果加倍（官话推广 → 全境聚落各 −1 支持换 +0.2 倾向）。
                        bool isState = polity.AdoptedSchoolId == school.Id;
                        double gain = isState ? 0.2 : 0.1;
                        rel.CanonAffinityBonus = Math.Min(0.5, rel.CanonAffinityBonus + gain);
                        rel.CanonAffinityUntilYear = world.Year + 3;
                        _schools.ChangePolityRelation(world, school.Id, polity.Id, isState ? +8 : +5, world.Year, "为该政权推广官话范本");
                        // 代价：该聚落里反对标准的本地派（别人）可能不满——本派支持 −1
                        _schools.AddOrSetSupport(world, school.Id, target.Id,
                            Math.Max(0, _schools.Support(world, school.Id, target.Id) - 1));
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 在 " + target.Name + " 推广官话（名望 −5；" + polity.Name + " 范本一致率 +0.1，接纳度 +5）",
                            school.Id, target.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "官话推广：该政权采本派范本的评分提高（范本一致率 +0.1，3 年内有效）；该聚落本派支持 −1");
                    }
                case "tongwen_exam": // 开科取士：名望 3 + 支持 10 → 该聚落与官方标准匹配率 +0.2（永久），政权接纳度 +5，正统性 −1（扰民），当地保育派支持 +2（阻力）
                    {
                        if (st == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        double sup = _schools.Support(world, school.Id, st.Id);
                        if (sup < 10) return PlayerCommandResult.Fail("SUPPORT_TOO_LOW", "该聚落本派支持不足 10");
                        if (school.Standing < 3) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 3");
                        Polity polity = world.Polities.FirstOrDefault(p => p.Id == st.PolityId);
                        if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "目标聚落无所属政权");
                        _schools.ChangeStanding(world, school, -3.0);
                        _schools.AddOrSetSupport(world, school.Id, st.Id, sup - 10);
                        // 效果：该聚落与官方标准词形对齐 +0.2（对每个核心词，若本派范本不同则改为范本词形）
                        AlignSettlementToCanon(world, school, st.Id, 0.2);
                        _schools.ChangePolityRelation(world, school.Id, polity.Id, +5, world.Year, "为该政权开科取士（范本与官方对齐）");
                        polity.Legitimacy = Math.Max(0, polity.Legitimacy - 1.0);
                        // 阻力：当地其他学派（如保育派）支持 +2
                        foreach (var other in world.Schools.Where(x => x.Id != school.Id && x.Status == SchoolStatus.Active))
                            _schools.AddOrSetSupport(world, other.Id, st.Id,
                                Math.Min(100, _schools.Support(world, other.Id, st.Id) + 2));
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 在 " + st.Name + " 开科取士（名望 −3，支持 −10；" + polity.Name + " 接纳度 +5，正统性 −1）",
                            school.Id, st.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "开科取士：该聚落与官方标准对齐 +0.2；" + polity.Name + " 接纳度 +5、正统性 −1；当地异派支持 +2");
                    }
                case "tongwen_orthography": // 正字整理：名望 8（文字时代）→ 该政权采本派经典的名望门槛 −5（2 年），接纳度 +8；若已有别派正字法 → 冲突、关系 −10
                    {
                        if (world.Era < Era.Script) return PlayerCommandResult.Fail("ERA_NOT_READY", "需文字时代");
                        if (school.Standing < 8) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 8");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        Polity polity = target != null ? world.Polities.FirstOrDefault(p => p.Id == target.PolityId) : null;
                        if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "找不到目标政权");
                        _schools.ChangeStanding(world, school, -8.0);
                        var rel = _schools.GetOrCreatePolityRelation(world, school.Id, polity.Id);
                        rel.StandingThresholdBonus = Math.Min(10, rel.StandingThresholdBonus + 5);
                        rel.StandingThresholdUntilYear = world.Year + 2;
                        _schools.ChangePolityRelation(world, school.Id, polity.Id, +8, world.Year, "呈上正字方案（降低采本派经典的��槛）");
                        // 若该政权已有别派正字法 → 冲突
                        var orthographyAct = world.PolityLanguageActions.FirstOrDefault(a => a.PolityId == polity.Id
                            && a.Type == PolityLanguageActionType.Orthography
                            && a.State == PolityLanguageActionState.Active);
                        if (orthographyAct != null && orthographyAct.SchoolId.HasValue && orthographyAct.SchoolId.Value != school.Id)
                        {
                            var rival = world.Schools.FirstOrDefault(x => x.Id == orthographyAct.SchoolId.Value);
                            if (rival != null)
                            {
                                var r = _schools.GetOrCreateRelation(world, school.Id, rival.Id);
                                r.RelationValue = Math.Max(-100, r.RelationValue - 10);
                            }
                            _schools.ChangePolityRelation(world, school.Id, polity.Id, -3, world.Year, "正字方案与既有正字法冲突");
                        }
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 整理正字方案（名望 −8；" + polity.Name + " 采本派经典名望门槛 −5，2 年内有效）",
                            school.Id, target != null ? target.Id : 0);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "正字整理：" + polity.Name + " 采本派经典的名望门槛 −5（2 年）；接纳度 +8");
                    }
                case "tongwen_translate": // 统一译名：名望 5（印刷时代）→ 为一个核心概念定下本派范本词形：两聚落各 40% 采纳（确定性哈希）；本派范本与官方一致率提高；接纳度 +5
                    {
                        if (world.Era < Era.Print) return PlayerCommandResult.Fail("ERA_NOT_READY", "需印刷时代");
                        if (school.Standing < 5) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 5");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        Polity polity = target != null ? world.Polities.FirstOrDefault(p => p.Id == target.PolityId) : null;
                        if (polity == null || target == null) return PlayerCommandResult.Fail("NO_POLITY", "找不到目标政权");
                        _schools.ChangeStanding(world, school, -5.0);
                        // 选一个核心概念：本派范本里有词形、且目标聚落词形与范本不同
                        var canon = _schools.GetCurrentCanon(world, school.Id);
                        var adoptForms = new List<string>();
                        if (canon != null)
                        {
                            foreach (var form in canon.Forms.Where(f => f.Form != null).OrderBy(f => f.MeaningId))
                            {
                                if (adoptForms.Count >= 2) break;
                                double roll = HashRng.Uniform01(world.Seed, world.Year, "EXCLUSIVE_TRANSLATE",
                                    "m:" + form.MeaningId, school.Id, 0);
                                if (roll >= 0.40) continue;
                                var entry = world.Lexicon.FirstOrDefault(e => e.SettlementId == target.Id
                                    && e.MeaningId == form.MeaningId);
                                if (entry == null || entry.CurrentForm == form.Form) continue;
                                entry.CurrentForm = form.Form;
                                adoptForms.Add(form.Form + "(#" + form.MeaningId + ")");
                            }
                        }
                        _schools.ChangePolityRelation(world, school.Id, polity.Id, +5, world.Year, "统一译名与官方口径");
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 统一译名（名望 −5；" + target.Name + " 采纳 " + adoptForms.Count + " 个范本词形）",
                            school.Id, target.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "统一译名：" + target.Name + " 采纳本派范本词形 " + adoptForms.Count + " 个；" + polity.Name + " 接纳度 +5");
                    }
                case "tongwen_dictionary": // 官方词典：名望 15（广播时代）→ 本派范本成为该政权“默认参考”：该政权境内聚落每年 15% 改用（3 年）→ 记语言行政“官方词典”（学术性：走 SchoolId 范本一致率 +0.2，3 年）；境内其他派支持 −3；接纳度 +15
                    {
                        if (world.Era < Era.Broadcast) return PlayerCommandResult.Fail("ERA_NOT_READY", "需广播时代");
                        if (school.Standing < 15) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 15");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        Polity polity = target != null ? world.Polities.FirstOrDefault(p => p.Id == target.PolityId) : null;
                        if (polity == null || target == null) return PlayerCommandResult.Fail("NO_POLITY", "找不到目标政权");
                        _schools.ChangeStanding(world, school, -15.0);
                        var rel = _schools.GetOrCreatePolityRelation(world, school.Id, polity.Id);
                        bool isStateDict = polity.AdoptedSchoolId == school.Id;
                        rel.CanonAffinityBonus = Math.Min(0.5, rel.CanonAffinityBonus + (isStateDict ? 0.3 : 0.2));
                        rel.CanonAffinityUntilYear = world.Year + 3;
                        _schools.ChangePolityRelation(world, school.Id, polity.Id, +15, world.Year, "颁行官方词典，成为该政权默认范本");
                        // 境内其他派支持 −3（被打压）
                        foreach (var settlement in world.Settlements.Where(x => x.PolityId == polity.Id))
                            foreach (var other in world.Schools.Where(x => x.Id != school.Id && x.Status == SchoolStatus.Active))
                                _schools.AddOrSetSupport(world, other.Id, settlement.Id,
                                    Math.Max(0, _schools.Support(world, other.Id, settlement.Id) - 1));
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 颁行官方词典（名望 −15；" + polity.Name + " 范本一致率 +0.2 三年，接纳度 +15）",
                            school.Id, target.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "官方词典：" + polity.Name + " 范本一致率 +0.2（3 年）、接纳度 +15；境内其他派支持 −1/聚落");
                    }
                // ---- 国家学派（v1.13） ----
                case "tongwen_propose_state": // 请立国教：向某政权“请求被立为国家学派”（不保证成功；下次 10 年复盘按条件评估）
                    {
                        if (world.Era < Era.Script) return PlayerCommandResult.Fail("ERA_NOT_READY", "需文字时代");
                        if (school.Standing < 40) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 40");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        Polity polity = target != null ? world.Polities.FirstOrDefault(p => p.Id == target.PolityId) : null;
                        if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "找不到目标政权");
                        if (polity.AdoptedSchoolId == school.Id)
                            return PlayerCommandResult.Fail("ALREADY_STATE", "本派已是该政权的国家学派");
                        if (polity.IsAtWar) return PlayerCommandResult.Fail("AT_WAR", "该政权正在战争，暂不议国教");
                        if (_schools.PolityRelationValue(world, school.Id, polity.Id) < 10)
                            return PlayerCommandResult.Fail("NOT_ACCEPTED", "该政权对本派接纳度不足 10，还不肯听（先游说/合作）");
                        if (OnCooldown(world, world.Year, CooldownKey("STATE_PROPOSE", polity.Id), 10))
                            return PlayerCommandResult.Fail("COOLDOWN", "对该政权请立国教的冷却未满（10 年）");
                        // 效果：提升“倾向度”并把政权拉进“可议”状态（提高下个复盘评估时的好处分）。
                        var rel = _schools.GetOrCreatePolityRelation(world, school.Id, polity.Id);
                        rel.CanonAffinityBonus = Math.Min(0.5, rel.CanonAffinityBonus + 0.15);
                        rel.CanonAffinityUntilYear = world.Year + 5;
                        _schools.ChangePolityRelation(world, school.Id, polity.Id, +8, world.Year, "正式请立国教");
                        _schools.ChangeStanding(world, school, -4.0);
                        MarkCooldown(world, world.Year, CooldownKey("STATE_PROPOSE", polity.Id));
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 向 " + polity.Name + " 请立国教（名望 −4；倾向度 +0.15，5 年内有效）", school.Id, target.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "已向 " + polity.Name + " 请立国教：倾向度 +0.15（5 年）、接纳度 +8；下次 10 年复盘评估是否立教");
                    }
                case "tongwen_consolidate": // 固本：已为国家学派时巩固地位（续期 +10 年，境内他派支持 −1/聚落）
                    {
                        if (world.Era < Era.Print) return PlayerCommandResult.Fail("ERA_NOT_READY", "需印刷时代");
                        if (school.Standing < 8) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 8");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        Polity polity = target != null ? world.Polities.FirstOrDefault(p => p.Id == target.PolityId) : null;
                        if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "找不到目标政权");
                        if (polity.AdoptedSchoolId != school.Id)
                            return PlayerCommandResult.Fail("NOT_STATE", "只有该政权的国家学派才能固本");
                        if (OnCooldown(world, world.Year, CooldownKey("STATE_CONSOLIDATE", polity.Id), 10))
                            return PlayerCommandResult.Fail("COOLDOWN", "对该政权固本的冷却未满（10 年）");
                        _schools.ChangeStanding(world, school, -8.0);
                        // 续期：把下一次评估推后 10 年（StateSchoolReviewYear = 当前评估年 + 10，延长任期）
                        polity.StateSchoolReviewYear = Math.Max(polity.StateSchoolReviewYear, world.Year) + 10;
                        _schools.ChangePolityRelation(world, school.Id, polity.Id, +5, world.Year, "固本：巩固国教地位");
                        foreach (var settlement in world.Settlements.Where(x => x.PolityId == polity.Id))
                            foreach (var other in world.Schools.Where(x => x.Id != school.Id && x.Status == SchoolStatus.Active))
                                _schools.AddOrSetSupport(world, other.Id, settlement.Id,
                                    Math.Max(0, _schools.Support(world, other.Id, settlement.Id) - 1));
                        MarkCooldown(world, world.Year, CooldownKey("STATE_CONSOLIDATE", polity.Id));
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 在 " + polity.Name + " 固本（名望 −8；国家学派续期，境内他派支持 −1/聚落）",
                            school.Id, target != null ? target.Id : 0);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "固本：" + polity.Name + " 的国家学派地位续期 10 年；境内其他派支持 −1/聚落");
                    }
                // ---- 通译 ----
                case "tongyi_lexicon": // 编纂对照词典：名望 6 → 两聚落有效互通 +15（3 年）
                    {
                        if (school.Standing < 6) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 6");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        if (target == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        Settlement partner = PickPartnerSettlement(world, school, target.Id);
                        if (partner == null) return PlayerCommandResult.Fail("NO_PARTNER", "找不到相邻聚落作为对照对象");
                        _schools.ChangeStanding(world, school, -6.0);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.TranslatePairBonus, school.Id,
                            target.Id, partner.Id, 15, world.Year, world.Year + 3);
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 编纂对照词典（名望 −6）：" + target.Name + " ↔ " + partner.Name + " 有效互通 +15（3 年）",
                            school.Id, target.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "编纂对照词典：" + target.Name + " ↔ " + partner.Name + " 有效互通 +15（3 年）");
                    }
                case "tongyi_scripture": // 译经堂：名望 8 → 两聚落词形互通 +10（3 年，不改词形）
                    {
                        if (school.Standing < 8) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 8");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        if (target == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        Settlement partner = PickPartnerSettlement(world, school, target.Id);
                        if (partner == null) return PlayerCommandResult.Fail("NO_PARTNER", "找不到相邻聚落作为译经对象");
                        _schools.ChangeStanding(world, school, -8.0);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.TranslatePairBonus, school.Id,
                            target.Id, partner.Id, 10, world.Year, world.Year + 3);
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 设立译经堂（名望 −8）：" + target.Name + " ↔ " + partner.Name + " 互通 +10（3 年，不改词形）",
                            school.Id, target.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE", "译经堂：" + target.Name + " ↔ " + partner.Name + " 互通 +10（3 年）");
                    }
                case "tongyi_school": // 双语学堂：名望 4 + 支持 8 → 该聚落与所有相邻聚落有效互通 +10（3 年）
                    {
                        if (st == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        if (world.Era < Era.Script) return PlayerCommandResult.Fail("ERA_NOT_READY", "需文字时代");
                        double sup = _schools.Support(world, school.Id, st.Id);
                        if (sup < 8) return PlayerCommandResult.Fail("SUPPORT_TOO_LOW", "该聚落本派支持不足 8");
                        if (school.Standing < 4) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 4");
                        _schools.ChangeStanding(world, school, -4.0);
                        _schools.AddOrSetSupport(world, school.Id, st.Id, sup - 8);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.HubTranslate, school.Id,
                            st.Id, 0, 10, world.Year, world.Year + 3);
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 在 " + st.Name + " 开设双语学堂（名望 −4，支持 −8）：与邻接聚落互通 +10（3 年）",
                            school.Id, st.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE", "双语学堂：" + st.Name + " 与邻接聚落互通 +10（3 年）");
                    }
                case "tongyi_port": // 通商译馆：名望 10 → 通路两端聚落互通 +5（3 年）
                    {
                        if (world.Era < Era.Print) return PlayerCommandResult.Fail("ERA_NOT_READY", "需印刷时代");
                        if (school.Standing < 10) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 10");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        if (target == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        Settlement partner = PickPartnerSettlement(world, school, target.Id);
                        if (partner == null) return PlayerCommandResult.Fail("NO_PARTNER", "找不到通路另一端");
                        _schools.ChangeStanding(world, school, -10.0);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.TranslatePairBonus, school.Id,
                            target.Id, partner.Id, 5, world.Year, world.Year + 3);
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 设立通商译馆（名望 −10）：" + target.Name + " ↔ " + partner.Name + " 互通 +5（3 年）",
                            school.Id, target.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE", "通商译馆：" + target.Name + " ↔ " + partner.Name + " 互通 +5（3 年）");
                    }
                case "tongyi_broadcast": // 广播译音：名望 12 → 以该聚落为枢纽，全图聚落互通 +5（3 年）
                    {
                        if (world.Era < Era.Broadcast) return PlayerCommandResult.Fail("ERA_NOT_READY", "需广播时代");
                        if (school.Standing < 12) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 12");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        if (target == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        _schools.ChangeStanding(world, school, -12.0);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.HubTranslate, school.Id,
                            target.Id, 0, 5, world.Year, world.Year + 3);
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 广播译音（名望 −12）：以 " + target.Name + " 为枢纽，全图互通 +5（3 年）",
                            school.Id, target.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE", "广播译音：" + target.Name + " 对全图聚落互通 +5（3 年）");
                    }
                // ---- 保育 ----
                case "baoyu_collect": // 方言采录：名望 4 → 生成一份方言档案（记录该聚落 20 核心词形）
                    {
                        if (st == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        if (school.Standing < 4) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 4");
                        _schools.ChangeStanding(world, school, -4.0);
                        var forms = world.Meanings.Where(m => m.IsCore).OrderBy(m => m.Id)
                            .Select(m => world.Lexicon.FirstOrDefault(e => e.SettlementId == st.Id && e.MeaningId == m.Id))
                            .Where(e => e != null)
                            .Select(e => new ArchiveForm { MeaningId = e.MeaningId, Form = e.CurrentForm }).ToList();
                        world.LanguageArchives.Add(new LanguageArchive
                        {
                            Id = world.NextLanguageArchiveId++,
                            SchoolId = school.Id,
                            SettlementId = st.Id,
                            Year = world.Year,
                            Forms = forms
                        });
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 在 " + st.Name + " 方言采录（名望 −4）：生成方言档案（记录 " + forms.Count + " 核心词形）",
                            school.Id, st.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "方言采录：在 " + st.Name + " 生成一份方言档案（" + forms.Count + " 个核心词形），用于保育判据");
                    }
                case "baoyu_oral": // 口述史：名望 3 + 支持 6 → 该聚落认同 +0.5/年 与 外来采纳 ×0.85（3 年）
                    {
                        if (st == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        double sup = _schools.Support(world, school.Id, st.Id);
                        if (sup < 6) return PlayerCommandResult.Fail("SUPPORT_TOO_LOW", "该聚落本派支持不足 6");
                        if (school.Standing < 3) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 3");
                        _schools.ChangeStanding(world, school, -3.0);
                        _schools.AddOrSetSupport(world, school.Id, st.Id, sup - 6);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.IdentityBonus, school.Id,
                            st.Id, 0, 0.5, world.Year, world.Year + 3);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.ConserveGuard, school.Id,
                            st.Id, 0, 0.85, world.Year, world.Year + 3);
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 在 " + st.Name + " 整理口述史（名望 −3，支持 −6）：认同 +0.5/年、外来采纳 ×0.85（3 年）",
                            school.Id, st.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "口述史：" + st.Name + " 认同 +0.5/年、外来采纳 ×0.85（3 年）");
                    }
                case "baoyu_stone": // 刻石立碑：名望 6 → 该聚落 2 年内不被官方标准改写 + 认同 +2/年；政权正统性 −2/年
                    {
                        if (st == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        if (world.Era < Era.Script) return PlayerCommandResult.Fail("ERA_NOT_READY", "需文字时代");
                        if (school.Standing < 6) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 6");
                        _schools.ChangeStanding(world, school, -6.0);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.StandardGuard, school.Id,
                            st.Id, 0, 1.0, world.Year, world.Year + 2);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.IdentityBonus, school.Id,
                            st.Id, 0, 2.0, world.Year, world.Year + 2);
                        Polity polity = world.Polities.FirstOrDefault(p => p.Id == st.PolityId);
                        if (polity != null)
                        {
                            ExclusiveEffectService.Add(world, ExclusiveEffectService.PolityLegitimacyDrain, school.Id,
                                polity.Id, 0, 2.0, world.Year, world.Year + 2);
                            _schools.ChangePolityRelation(world, school.Id, polity.Id, -3, world.Year, "刻石立碑：抗拒标准化");
                        }
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 在 " + st.Name + " 刻石立碑（名望 −6）：2 年内不被官方标准改写、认同 +2/年"
                            + (polity != null ? "；" + polity.Name + " 正统性 −2/年（2 年）" : ""),
                            school.Id, st.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "刻石立碑：" + st.Name + " 2 年内不被官方标准改写、认同 +2/年"
                            + (polity != null ? "；" + polity.Name + " 正统性 −2/年" : ""));
                    }
                case "baoyu_guardian": // 守师制：名望 4 + 支持 8 → 该聚落外来采纳 ×0.5（3 年）
                    {
                        if (st == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        if (world.Era < Era.Print) return PlayerCommandResult.Fail("ERA_NOT_READY", "需印刷时代");
                        double sup = _schools.Support(world, school.Id, st.Id);
                        if (sup < 8) return PlayerCommandResult.Fail("SUPPORT_TOO_LOW", "该聚落本派支持不足 8");
                        if (school.Standing < 4) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 4");
                        _schools.ChangeStanding(world, school, -4.0);
                        _schools.AddOrSetSupport(world, school.Id, st.Id, sup - 8);
                        ExclusiveEffectService.Add(world, ExclusiveEffectService.ConserveGuard, school.Id,
                            st.Id, 0, 0.5, world.Year, world.Year + 3);
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 在 " + st.Name + " 指定守师（名望 −4，支持 −8）：外来采纳 ×0.5（3 年）",
                            school.Id, st.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE", "守师制：" + st.Name + " 抵御外来词形/规则传播 ×0.5（3 年）");
                    }
                case "baoyu_voice": // 口音广播：名望 10 → 周边聚落外来采纳 ×0.9（3 年）
                    {
                        if (world.Era < Era.Broadcast) return PlayerCommandResult.Fail("ERA_NOT_READY", "需广播时代");
                        if (school.Standing < 10) return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望不足 10");
                        Settlement target = st ?? world.Settlements.FirstOrDefault();
                        if (target == null) return PlayerCommandResult.Fail("NO_SETTLEMENT", "目标聚落不存在");
                        _schools.ChangeStanding(world, school, -10.0);
                        foreach (var nb in NeighborSettlements(world, target.Id))
                            ExclusiveEffectService.Add(world, ExclusiveEffectService.ConserveGuard, school.Id,
                                nb.Id, 0, 0.9, world.Year, world.Year + 3);
                        _schools.AddEvent(world, world.Year, "EXCLUSIVE",
                            school.Name + " 口音广播（名望 −10）：以 " + target.Name + " 为中心，周边聚落外来采纳 ×0.9（3 年）",
                            school.Id, target.Id);
                        return PlayerCommandResult.Ok("EXCLUSIVE",
                            "口音广播：以 " + target.Name + " 为核心，周边聚落抵御外来词形（×0.9，3 年）");
                    }
                default:
                    return PlayerCommandResult.Fail("UNKNOWN_ACTION", "未知的专属行为");
            }
        }

        // ============ 争夺行为（对学派；同对象 5 年共享冷却；无花费、只有风险代价） ============

        public PlayerCommandResult Compete(School school, WorldState world, string actionCode, int targetSchoolId)
        {
            if (school == null) return PlayerCommandResult.Fail("NO_SCHOOL", "学派不存在");
            School rival = world.Schools.FirstOrDefault(s => s.Id == targetSchoolId && s.Id != school.Id
                && s.Status == SchoolStatus.Active);
            if (rival == null) return PlayerCommandResult.Fail("NO_TARGET", "目标学派不存在或不在册");
            string key = "COMPETE:" + Math.Min(school.Id, rival.Id) + ":" + Math.Max(school.Id, rival.Id);
            if (OnCooldown(world, world.Year, key, CompeteCooldownYears))
                return PlayerCommandResult.Fail("COMPETE_COOLDOWN", "与 " + rival.Name + " 的争夺冷却未满（5 年）");
            // v1.13 修复：冷却不再在 switch 之前就写入——否则“根本不能实施”的选择（名望不足、无政权可夺经、
            // 对方无支持/无许可可抢等）被拒绝后也会白白扣掉 5 年共享冷却。改为各分支先校验前置条件，
            // 只有真正执行了（含掷骰失败、被识破等有后果的尝试）才记冷却。

            switch ((actionCode ?? string.Empty).ToLowerInvariant())
            {
                case "debate": // 论辩已由 RivalChallenge 实现（走待办），这里给出提示
                    return PlayerCommandResult.Fail("USE_CHALLENGE", "论辩请使用“挑战”（创建对决待办）");
                case "seize_canon": // 夺经（v1.13）：不再直接改结果——只提升本派倾向、压低现任倾向；
                                   // 由该政权下次 10 年复盘按“国家学派”条件自行评估是否换派。
                    {
                        Polity polity = world.Polities.FirstOrDefault(p => p.Status == PolityStatus.Active
                            && p.AdoptedSchoolId.HasValue && p.AdoptedSchoolId.Value != school.Id);
                        if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "没有可夺经的政权");
                        if (school.Standing < rival.Standing + 10)
                            return PlayerCommandResult.Fail("STANDING_TOO_LOW", "名望需高于对方至少 10");
                        MarkCooldown(world, world.Year, key);
                        var relMine = _schools.GetOrCreatePolityRelation(world, school.Id, polity.Id);
                        relMine.CanonAffinityBonus = Math.Min(0.5, relMine.CanonAffinityBonus + 0.15);
                        relMine.CanonAffinityUntilYear = world.Year + 5;
                        _schools.ChangePolityRelation(world, school.Id, polity.Id, +8, world.Year, "夺经：向该政权游说改立本派");
                        _schools.ChangePolityRelation(world, polity.AdoptedSchoolId.Value, polity.Id, -8, world.Year, "夺经：被对手争夺国家学派地位");
                        _schools.AddEvent(world, world.Year, "COMPETED",
                            school.Name + " 对 " + polity.Name + " 展开夺经（倾向 ±8；将由该国下一次复盘按条件评估是否换派）", school.Id, null);
                        return PlayerCommandResult.Ok("COMPETED",
                            "夺经已展开：" + polity.Name + " 对本派倾向 +8、对现任 −8；是否换派由该国下次 10 年复盘按条件决定");
                    }
                case "poach": // 挖人：对手某聚落支持 −3、本派 +2（无花费）；可能报复
                    {
                        var sup = world.SchoolSupports.Where(s => s.SchoolId == rival.Id && s.Value > 0)
                            .OrderByDescending(s => s.Value).FirstOrDefault();
                        if (sup == null) return PlayerCommandResult.Fail("NO_SUPPORT", "对手没有可挖的信众");
                        MarkCooldown(world, world.Year, key);
                        double rv = _schools.Support(world, rival.Id, sup.SettlementId);
                        double mv = _schools.Support(world, school.Id, sup.SettlementId);
                        _schools.AddOrSetSupport(world, rival.Id, sup.SettlementId, Math.Max(0, rv - 3));
                        _schools.AddOrSetSupport(world, school.Id, sup.SettlementId, Math.Min(100, mv + 2));
                        _schools.AddEvent(world, world.Year, "COMPETED",
                            school.Name + " 挖走 " + rival.Name + " 在 " + (world.Settlements.FirstOrDefault(x => x.Id == sup.SettlementId)?.Name ?? "聚落") + " 的讲师（对方 −3，本派 +2）",
                            school.Id, sup.SettlementId);
                        return PlayerCommandResult.Ok("COMPETED", "挖人成功：对手该聚落支持 −3，本派 +2");
                    }
                case "report": // 举报：向某政权举报对手异端 → 该政权对对手镇压倾向 +1 级；被识破名望 −5
                    {
                        Polity polity = world.Polities.FirstOrDefault(p => p.Status == PolityStatus.Active
                            && world.Settlements.Any(s => s.PolityId == p.Id
                                && world.SchoolSupports.Any(x => x.SchoolId == rival.Id && x.SettlementId == s.Id && x.Value > 0)));
                        if (polity == null) return PlayerCommandResult.Fail("NO_POLITY", "找不到与对手有交集的政权");
                        MarkCooldown(world, world.Year, key);
                        double roll = HashRng.Uniform01(world.Seed, world.Year, "COMPETE_REPORT",
                            "polity:" + polity.Id, school.Id, 0);
                        if (roll < 0.60)
                        {
                            if (!polity.SuppressedSchoolIds.Contains(rival.Id))
                                polity.SuppressedSchoolIds.Add(rival.Id);
                            _schools.AddEvent(world, world.Year, "COMPETED",
                                school.Name + " 举报 " + rival.Name + " 为异端，政权 " + polity.Name + " 对其提高警惕", school.Id, null);
                            return PlayerCommandResult.Ok("COMPETED", "举报成功：该政权对 " + rival.Name + " 的镇压倾向提升");
                        }
                        _schools.ChangeStanding(world, school, -5.0);
                        if (!polity.SuppressedSchoolIds.Contains(school.Id))
                            polity.SuppressedSchoolIds.Add(school.Id);
                        _schools.AddEvent(world, world.Year, "COMPETED",
                            school.Name + " 举报被识破，名望 −5", school.Id, null);
                        return PlayerCommandResult.Ok("COMPETE_FAILED", "举报被识破：名望 −5，且被列入疑心名单");
                    }
                case "frame": // 裁赃：让对手在某聚落支持 −4；被识破名望 −8、关系 −20
                    {
                        var sup = world.SchoolSupports.Where(s => s.SchoolId == rival.Id && s.Value > 0)
                            .OrderByDescending(s => s.Value).FirstOrDefault();
                        if (sup == null) return PlayerCommandResult.Fail("NO_SUPPORT", "对手没有可裁赃的聚落");
                        MarkCooldown(world, world.Year, key);
                        double chance = 0.5 - Math.Min(0.35, rival.Standing / 200.0);
                        double roll = HashRng.Uniform01(world.Seed, world.Year, "COMPETE_FRAME",
                            "s:" + sup.SettlementId, school.Id, 0);
                        if (roll < chance)
                        {
                            _schools.AddOrSetSupport(world, rival.Id, sup.SettlementId, Math.Max(0, sup.Value - 4));
                            _schools.AddEvent(world, world.Year, "COMPETED",
                                school.Name + " 裁赃成功：对手在 " + (world.Settlements.FirstOrDefault(x => x.Id == sup.SettlementId)?.Name ?? "聚落") + " 支持 −4",
                                school.Id, sup.SettlementId);
                            return PlayerCommandResult.Ok("COMPETED", "裁赃成功：对手该聚落支持 −4");
                        }
                        _schools.ChangeStanding(world, school, -8.0);
                        var rel = _schools.GetOrCreateRelation(world, school.Id, rival.Id);
                        rel.RelationValue = Math.Max(-100, rel.RelationValue - 20);
                        _schools.AddEvent(world, world.Year, "COMPETED",
                            school.Name + " 裁赃被识破：名望 −8、关系 −20", school.Id, null);
                        return PlayerCommandResult.Ok("COMPETE_FAILED", "裁赃被识破：名望 −8，与对手关系 −20");
                    }
                case "grab_permit": // 抢许可：对手获许可/受任时，次年可抢同类许可（简化：直接判定）
                    {
                        bool rivalHasPermit = world.LanguageCommissions.Any(c => c.Active && c.SchoolId == rival.Id);
                        if (!rivalHasPermit)
                            return PlayerCommandResult.Fail("NO_PERMIT", "对手目前没有可抢的许可/受任");
                        MarkCooldown(world, world.Year, key);
                        double roll = HashRng.Uniform01(world.Seed, world.Year, "COMPETE_PERMIT",
                            "c:" + rival.Id, school.Id, 0);
                        if (roll < 0.5)
                        {
                            _schools.ChangeStanding(world, school, 3.0);
                            _schools.AddEvent(world, world.Year, "COMPETED",
                                school.Name + " 抢到 " + rival.Name + " 的许可", school.Id, null);
                            return PlayerCommandResult.Ok("COMPETED", "抢许可成功：名望 +3");
                        }
                        _schools.ChangeStanding(world, school, -2.0);
                        _schools.AddEvent(world, world.Year, "COMPETED",
                            school.Name + " 抢许可失败，名望 −2", school.Id, null);
                        return PlayerCommandResult.Ok("COMPETE_FAILED", "抢许可失败：名望 −2");
                    }
                default:
                    return PlayerCommandResult.Fail("UNKNOWN_ACTION", "未知的争夺行为");
            }
        }
    }
}
