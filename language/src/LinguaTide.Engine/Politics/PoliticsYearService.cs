using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Schools;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Politics
{
    /// <summary>
    /// P6 政治层 I：聚落级政治聚合、边境摩擦/关系、2 年外交窗口、战争战役与议和。
    /// 第一版先接通可复现外交与战争主干；文化/语言条款、自治复核与基础设施在后续步骤扩展。
    /// </summary>
    public sealed class PoliticsYearService
    {
        private const string PolicyRitual = "RITUAL";
        private const string PolicyRelief = "RELIEF";
        private const string PolicyRearm = "REARM";
        private const string PolicyReform = "REFORM";

        private sealed class ClauseOption
        {
            public PeaceClause Clause;
            public string Key;
            public double Score;
        }

        private readonly GameConfig _config;
        private readonly PoliticsConf _conf;
        private readonly DecisionEngine _decisions;
        private readonly SchoolService _schools;
        private readonly SchoolActionService _actions;
        private readonly LanguageEngine _language;
        private readonly SchoolReactionService _reactions;

        public PoliticsYearService(GameConfig config, IDecisionPolicy policy = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _conf = config.Balance.Politics;
            _decisions = new DecisionEngine(config, policy);
            _schools = new SchoolService(config);
            _actions = new SchoolActionService(config, _schools);
            _language = new LanguageEngine(config);
            _reactions = new SchoolReactionService(config, _schools);
        }

        /// <summary>
        /// P7：把互市/文化协定/同盟/宗藩与和约“开放边境通商”条款写入语言层的政治系数与条约倍率；
        /// 战争通路 0.20、封锁 0（7.5.5）；v1.6 7.2 的条约倍率按方向生效。
        /// </summary>
        public void AddLanguageModifiers(WorldState world, LanguageModifiers modifiers)
        {
            if (world == null || !world.PoliticsEnabled) return;
            // v1.9：被封锁聚落写入语言修正集（本地创新 ×2.5），并使其相连通路政治系数为 0（含同政权内部通路）。
            foreach (var s in world.Settlements)
                if (s.IsBlockaded) modifiers.BlockadedSettlements.Add(s.Id);
            modifiers.PoliticalCoefficient = (w, route) =>
            {
                Settlement a = w.Settlements.FirstOrDefault(s => s.Id == route.FromSettlementId);
                Settlement b = w.Settlements.FirstOrDefault(s => s.Id == route.ToSettlementId);
                if (a == null || b == null) return 1.0;
                if (a.IsBlockaded || b.IsBlockaded) return 0.0;
                if (a.PolityId == b.PolityId) return 1.0;
                if (IsAtWar(w, a.PolityId, b.PolityId)) return 0.20;
                PolityRelation relation = GetRelation(w, a.PolityId, b.PolityId);
                if (relation.Alliance) return 1.0;
                if (relation.TradeAgreement) return 0.9;
                if (TreatyMath.HasOpenTradeRoute(w, route.Id, w.Year)) return 0.9;
                return 0.6;
            };
            modifiers.TreatyMultiplier = (w, route) =>
            {
                Settlement a = w.Settlements.FirstOrDefault(s => s.Id == route.FromSettlementId);
                Settlement b = w.Settlements.FirstOrDefault(s => s.Id == route.ToSettlementId);
                if (a == null || b == null || a.PolityId == b.PolityId) return 1.0;
                double factor = 1.0;
                if (TreatyMath.RuleSpread(w, a.PolityId, b.PolityId) > 1.0
                    || TreatyMath.RuleSpread(w, b.PolityId, a.PolityId) > 1.0) factor *= 1.2;
                return factor;
            };
            modifiers.SpreadTreatyMultiplier = (w, source, target) =>
                TreatyMath.RuleSpread(w, source.PolityId, target.PolityId);
            modifiers.BorrowTreatyMultiplier = (w, source, target) =>
                TreatyMath.Borrow(w, source.PolityId, target.PolityId);
            modifiers.IsLocked = (settlementId, meaningId) =>
            {
                Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == settlementId);
                if (settlement == null) return false;
                if (settlement.AutonomyLevel >= 2) return false; // v1.12：自治聚落不覆盖
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == settlement.PolityId);
                if (polity == null) return false;
                return world.PolityLanguageActions.Any(a => a.State == PolityLanguageActionState.Active
                        && a.Type == PolityLanguageActionType.Orthography && a.PolityId == polity.Id)
                    && world.OrthographyLocks.Any(l => l.PolityId == polity.Id
                        && l.MeaningId == meaningId && l.State == "Active");
            };
            foreach (var action in world.PolityLanguageActions
                .Where(a => a.State == PolityLanguageActionState.Active).OrderBy(a => a.Id))
            {
                if (action.Type == PolityLanguageActionType.OfficialSchool && action.TargetSettlementId.HasValue)
                {
                    foreach (var settlement in world.Settlements.Where(s => s.Id == action.TargetSettlementId.Value))
                    {
                        modifiers.StandardizationSettlements.Add(settlement.Id);
                        double current;
                        modifiers.InnovationMultiplier.TryGetValue(settlement.Id, out current);
                        if (current == 0 || current > 0.3) modifiers.InnovationMultiplier[settlement.Id] = 0.3;
                    }
                }
                else if (action.Type == PolityLanguageActionType.StateMedia && action.PolityId > 0)
                {
                    foreach (var settlement in world.Settlements.Where(s => s.PolityId == action.PolityId))
                    {
                        modifiers.StandardizationSettlements.Add(settlement.Id);
                        double current;
                        modifiers.InnovationMultiplier.TryGetValue(settlement.Id, out current);
                        if (current == 0 || current > 0.8) modifiers.InnovationMultiplier[settlement.Id] = 0.8;
                    }
                }
            }
        }

        /// <summary>P7 5 年语言行政窗口：每政权至多一项新决策（官学/正字法/官方传播/双语）。</summary>
        public void RunLanguageAdministration(WorldState world, int year)
        {
            if (world == null || !world.PoliticsEnabled || year % 5 != 0) return;
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active)
                .OrderBy(p => p.Id))
            {
                StopExpiredLanguageActions(world, polity, year);
                if (polity.Legitimacy < 15) continue;
                if (year - polity.LastLanguageAdminYear < 5) continue;
                if (polity.Legitimacy >= 50 && TrySuppression(world, polity, year)) continue;
                if (TryLanguageDelegation(world, polity, year)) continue;
                if (polity.Legitimacy >= 40 && StartOfficialSchool(world, polity, year)) continue;
                if (polity.Legitimacy >= 50 && StartOrthography(world, polity, year)) continue;
                if (polity.Legitimacy >= 50 && year >= Timeline.PrintYear && StartStateMedia(world, polity, year)) continue;
                if (polity.Legitimacy >= 40 && StartBilingual(world, polity, year)) continue;
            }
        }

        private bool TrySuppression(WorldState world, Polity polity, int year)
        {
            if (world.Events.Any(e => e.Year == year && e.EventType == "CANON_ADOPTED"
                && e.PolityId == polity.Id)) return false;
            foreach (var settle in world.Settlements.Where(p => p.PolityId == polity.Id
                    && p.AutonomyLevel < 2 && !p.OccupiedByPolityId.HasValue
                    && !world.PolityLanguageActions.Any(a => a.Type == PolityLanguageActionType.Suppress
                        && a.TargetSettlementId == p.Id && a.StartYear > year - 5))
                .OrderBy(p => p.Id))
            {
                var candidates = world.Schools.Where(s => s.Status == SchoolStatus.Active
                        && s.Id != polity.AdoptedSchoolId
                        && world.Houses.Any(h => h.SchoolId == s.Id && h.SettlementId == settle.Id
                            && h.State != HouseState.Destroyed))
                    .Select(s => new { School = s, Support = SupportInSettlement(world, s.Id, settle.Id) })
                    .Where(x => x.Support >= 30
                        && !TreatyMath.HasOpenSchoolObligation(world, polity.Id, x.School.Id, year))
                    .OrderByDescending(x => x.Support).ThenBy(x => x.School.Id).ToList();
                if (candidates.Count == 0) continue;
                var target = candidates[0];
                var action = new PolityLanguageAction
                {
                    Id = world.NextLanguageActionId++,
                    PolityId = polity.Id,
                    Type = PolityLanguageActionType.Suppress,
                    TargetSettlementId = settle.Id,
                    TargetSchoolId = target.School.Id,
                    StartYear = year,
                    State = PolityLanguageActionState.Active,
                    AnnualLegitimacyCost = 0
                };
                world.PolityLanguageActions.Add(action);
                polity.LastLanguageAdminYear = year;
                polity.Legitimacy = Math.Max(0, polity.Legitimacy - 5);
                foreach (var house in world.Houses.Where(h => h.SchoolId == target.School.Id
                    && h.SettlementId == settle.Id
                    && h.State != HouseState.Destroyed))
                {
                    house.WarningYear = year;
                    house.PendingSeizureYear = year + 1;
                }
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "SUPPRESSION_WARNING",
                    Title = polity.Name + " 拟查封 " + target.School.Name + "（" + settle.Name + "）",
                    Description = "一年应对窗口；次年执行查封",
                    PolityId = polity.Id,
                    SettlementId = settle.Id
                });
                return true;
            }
            return false;
        }

        /// <summary>镇压执行：查封院舍、名望/支持下降，并可能触发反弹。</summary>
        public void SettleSuppressions(WorldState world, int year)
        {
            if (world == null || !world.PoliticsEnabled) return;
            foreach (var action in world.PolityLanguageActions.Where(a =>
                a.Type == PolityLanguageActionType.Suppress && a.State == PolityLanguageActionState.Active)
                .OrderBy(a => a.Id).ToList())
            {
                var houses = world.Houses.Where(h => h.SchoolId == action.TargetSchoolId
                    && h.PendingSeizureYear.HasValue && h.PendingSeizureYear.Value <= year
                    && h.State != HouseState.Destroyed && h.State != HouseState.Seized).ToList();
                if (houses.Count == 0)
                {
                    if (year > action.StartYear + 1)
                    {
                        action.State = PolityLanguageActionState.Exited;
                        action.EndYear = year;
                    }
                    continue;
                }
                int targetSettlementId = action.TargetSettlementId ?? 0;
                double supportBefore = action.TargetSchoolId.HasValue
                    ? SupportInSettlement(world, action.TargetSchoolId.Value, targetSettlementId) : 0;
                foreach (var house in houses)
                {
                    house.State = HouseState.Seized;
                    house.SeizedByPolityId = action.PolityId;
                    house.SeizedYear = year;
                    house.PendingSeizureYear = null;
                }
                School school = world.Schools.FirstOrDefault(s => s.Id == action.TargetSchoolId);
                if (school != null)
                {
                    school.Standing = Math.Max(0, school.Standing - 5);
                    foreach (var settlement in world.Settlements.Where(s => s.Id == targetSettlementId))
                        _schools.AddOrSetSupport(world, school.Id, settlement.Id,
                            Math.Max(0, _schools.Support(world, school.Id, settlement.Id) - 3));
                }
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == action.PolityId);
                if (polity != null && supportBefore >= 60)
                {
                    polity.Legitimacy = Math.Max(0, polity.Legitimacy - 5);
                    foreach (var settlement in world.Settlements.Where(s => s.Id == targetSettlementId))
                        settlement.PoliticalLoyalty = Math.Max(0, settlement.PoliticalLoyalty - 0.5);
                }
                action.State = PolityLanguageActionState.Exited;
                action.EndYear = year;
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "SCHOOL_SUPPRESSED",
                    Title = (polity != null ? polity.Name : "政权") + " 查封 " +
                        (school != null ? school.Name : "学派") + " 院舍",
                    Description = "院舍 Seized；名望 −5；支持 −3",
                    PolityId = action.PolityId,
                    SettlementId = action.TargetSettlementId
                });
            }
        }

        private double SupportInSettlement(WorldState world, int schoolId, int settlementId)
        {
            return world.SchoolSupports.Where(s => s.SchoolId == schoolId && s.SettlementId == settlementId)
                .Sum(s => s.Value);
        }

        private bool TryLanguageDelegation(WorldState world, Polity polity, int year)
        {
            var schoolConf = _config.Balance.School;
            if (schoolConf == null) return false;
            foreach (var settlementUnit in world.Settlements.Where(p => p.PolityId == polity.Id
                    && p.LinguisticIntegration < 0.55 && !p.OccupiedByPolityId.HasValue)
                .OrderBy(p => p.LinguisticIntegration).ThenBy(p => p.Id))
            {
                if (world.LanguageCommissions.Any(c => c.PolityId == polity.Id && c.SettlementId == settlementUnit.Id
                        && c.Type == CommissionTypeCode.LanguageDelegation && c.Active && c.EndYear > year))
                    continue;
                if (world.AppointmentOffers.Any(o => o.PolityId == polity.Id && o.SettlementId == settlementUnit.Id
                        && o.State == "Pending"))
                    continue;
                var candidates = world.Schools.Where(s => s.Status == SchoolStatus.Active
                        && s.Standing >= schoolConf.AppointmentMinStanding)
                    .Where(s => world.Houses.Any(h => h.SchoolId == s.Id && h.State != HouseState.Destroyed
                            && world.Settlements.Any(x => x.Id == h.SettlementId && x.PolityId == polity.Id))
                        || SupportInPolity(world, s.Id, polity.Id) >= schoolConf.AppointmentMinSupport)
                    .OrderByDescending(s => s.Doctrine == DoctrineCode.TongWen)
                    .ThenByDescending(s => s.Standing).ThenBy(s => s.Id).ToList();
                foreach (var school in candidates)
                {
                    var result = _reactions.OfferAppointment(world, school, polity.Id, settlementUnit.Id);
                    if (!result.Success) continue;
                    polity.LastLanguageAdminYear = year;
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "LANGUAGE_DELEGATION",
                        Title = polity.Name + " 向 " + school.Name + " 发出语言委托",
                        PolityId = polity.Id,
                        SettlementId = settlementUnit.Id
                    });
                    return true;
                }
            }
            return false;
        }

        private bool StartOfficialSchool(WorldState world, Polity polity, int year)
        {
            if (world.PolityLanguageActions.Count(a => a.State == PolityLanguageActionState.Active
                && a.Type == PolityLanguageActionType.OfficialSchool && a.PolityId == polity.Id) >= 3) return false;
            var standard = world.Settlements.FirstOrDefault(s => s.Id == polity.OfficialStandardSettlementId);
            if (standard == null) return false;
            var candidates = new List<Settlement>();
            foreach (var candidate in world.Settlements.Where(p => p.PolityId == polity.Id
                && p.AutonomyLevel < 2
                && !world.PolityLanguageActions.Any(a => a.State == PolityLanguageActionState.Active
                    && a.Type == PolityLanguageActionType.OfficialSchool && a.TargetSettlementId == p.Id)))
            {
                double match = OfficialMatchRate(world, candidate, standard);
                bool border = world.Routes.Any(r =>
                    {
                        var a = world.Settlements.FirstOrDefault(s => s.Id == r.FromSettlementId);
                        var b = world.Settlements.FirstOrDefault(s => s.Id == r.ToSettlementId);
                        if (a == null || b == null) return false;
                        return (a.Id == candidate.Id && b.PolityId != polity.Id) || (b.Id == candidate.Id && a.PolityId != polity.Id);
                    });
                double score = 0.40 * (1 - candidate.LinguisticIntegration)
                    + 0.30 * (1 - match)
                    + 0.20 * (candidate.AutonomyLevel < 2 ? 1.0 : 0.3)
                    + 0.10 * (border ? 1.0 : 0.0);
                if (score >= 0.35) candidates.Add(candidate);
            }
            if (candidates.Count == 0) return false;
            var settlementUnit = candidates.OrderByDescending(p => 0.4 * (1 - p.LinguisticIntegration)
                + 0.3 * (1 - OfficialMatchRate(world, p, standard))).ThenBy(p => p.Id).First();
            StartLanguageAction(world, polity, PolityLanguageActionType.OfficialSchool, year, 1.0,
                settlementUnit.Id, null);
            return true;
        }

        private double OfficialMatchRate(WorldState world, Settlement settlementUnit, Settlement standard)
        {
            var meanings = world.Meanings.Where(m => m.IsCore).Select(m => m.Id).ToList();
            var settlements = world.Settlements.Where(s => s.Id == settlementUnit.Id
                && s.Status == SettlementStatus.Active).ToList();
            if (settlements.Count == 0 || meanings.Count == 0) return 1.0;
            int total = 0, match = 0;
            foreach (var settlement in settlements)
                foreach (int meaningId in meanings)
                {
                    var source = world.Lexicon.FirstOrDefault(e => e.SettlementId == standard.Id
                        && e.MeaningId == meaningId);
                    var current = world.Lexicon.FirstOrDefault(e => e.SettlementId == settlement.Id
                        && e.MeaningId == meaningId);
                    if (source == null || current == null) continue;
                    total++;
                    if (source.CurrentForm == current.CurrentForm) match++;
                }
            return total == 0 ? 1.0 : match / (double)total;
        }

        private bool StartOrthography(WorldState world, Polity polity, int year)
        {
            if (world.PolityLanguageActions.Any(a => a.State == PolityLanguageActionState.Active
                && a.Type == PolityLanguageActionType.Orthography && a.PolityId == polity.Id)) return false;
            var standard = world.Settlements.FirstOrDefault(s => s.Id == polity.OfficialStandardSettlementId);
            if (standard == null) return false;
            var core = world.Meanings.Where(m => m.IsCore).OrderBy(m => m.Id).ToList();
            var settlementGroup = world.Settlements.Where(p => p.PolityId == polity.Id).OrderBy(p => p.Id).ToList();
            if (settlementGroup.Count == 0) return false;
            var diffsByMeaning = new Dictionary<int, int>();
            foreach (var meaning in core)
            {
                var source = world.Lexicon.FirstOrDefault(e => e.SettlementId == standard.Id
                    && e.MeaningId == meaning.Id);
                if (source == null) continue;
                int settlementCount = 0;
                foreach (var settlementUnit in settlementGroup)
                {
                    bool diff = world.Settlements.Where(s => s.Id == settlementUnit.Id
                            && s.Status == SettlementStatus.Active)
                        .Any(s => world.Lexicon.Any(e => e.SettlementId == s.Id && e.MeaningId == meaning.Id
                            && e.CurrentForm != source.CurrentForm));
                    if (diff) settlementCount++;
                }
                if (settlementCount > 0) diffsByMeaning[meaning.Id] = settlementCount;
            }
            int differingSettlements = 0;
            foreach (var settlementUnit in settlementGroup)
            {
                bool any = diffsByMeaning.Keys.Any(meaningId =>
                {
                    var source = world.Lexicon.FirstOrDefault(e => e.SettlementId == standard.Id
                        && e.MeaningId == meaningId);
                    return source != null && world.Settlements.Where(s => s.Id == settlementUnit.Id
                            && s.Status == SettlementStatus.Active)
                        .Any(s => world.Lexicon.Any(e => e.SettlementId == s.Id && e.MeaningId == meaningId
                            && e.CurrentForm != source.CurrentForm));
                });
                if (any) differingSettlements++;
            }
            if (differingSettlements / (double)settlementGroup.Count < 0.30) return false;
            var lockIds = diffsByMeaning.OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key).Select(kv => kv.Key).Take(10).ToList();
            if (lockIds.Count == 0) return false;
            var action = StartLanguageAction(world, polity, PolityLanguageActionType.Orthography, year, 2.0,
                standard.Id, null);
            action.LockedMeaningIds = lockIds;
            foreach (int meaningId in lockIds)
            {
                var entry = world.Lexicon.FirstOrDefault(e => e.SettlementId == standard.Id && e.MeaningId == meaningId);
                if (entry == null) continue;
                world.OrthographyLocks.Add(new OrthographyLock
                {
                    Id = world.NextOrthographyLockId++,
                    PolityId = polity.Id,
                    MeaningId = meaningId,
                    FormTokens = new List<string>(entry.FormTokens),
                    LockedYear = year,
                    State = "Active"
                });
            }
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "ORTHOGRAPHY_STARTED",
                Title = polity.Name + " 启动官方正字法（锁定 " + lockIds.Count + " 个核心词）",
                PolityId = polity.Id
            });
            return true;
        }

        private bool StartStateMedia(WorldState world, Polity polity, int year)
        {
            if (world.PolityLanguageActions.Any(a => a.State == PolityLanguageActionState.Active
                && a.Type == PolityLanguageActionType.StateMedia && a.PolityId == polity.Id)) return false;
            var standard = world.Settlements.FirstOrDefault(s => s.Id == polity.OfficialStandardSettlementId);
            if (standard == null) return false;
            int weakSettlements = world.Settlements.Count(p => p.PolityId == polity.Id
                && OfficialMatchRate(world, p, standard) < 0.70);
            if (weakSettlements < 2) return false;
            StartLanguageAction(world, polity, PolityLanguageActionType.StateMedia, year, 2.0,
                EffectiveCapitalId(world, polity), null);
            return true;
        }

        private bool StartBilingual(WorldState world, Polity polity, int year)
        {
            if (world.PolityLanguageActions.Count(a => a.State == PolityLanguageActionState.Active
                && a.Type == PolityLanguageActionType.BilingualAdmin && a.PolityId == polity.Id) >= 2) return false;
            var settlementUnit = world.Settlements.Where(p => p.PolityId == polity.Id
                    && p.LinguisticIntegration < 0.55 && !p.OccupiedByPolityId.HasValue
                    && !world.PolityLanguageActions.Any(a => a.State == PolityLanguageActionState.Active
                        && a.Type == PolityLanguageActionType.BilingualAdmin && a.TargetSettlementId == p.Id))
                .OrderBy(p => p.LinguisticIntegration).ThenBy(p => p.Id).FirstOrDefault();
            if (settlementUnit == null) return false;
            StartLanguageAction(world, polity, PolityLanguageActionType.BilingualAdmin, year, 1.0,
                settlementUnit.Id, null);
            return true;
        }

        private PolityLanguageAction StartLanguageAction(WorldState world, Polity polity,
            PolityLanguageActionType type, int year, double cost, int? settlementId,
            int? schoolId)
        {
            var action = new PolityLanguageAction
            {
                Id = world.NextLanguageActionId++,
                PolityId = polity.Id,
                Type = type,
                TargetSettlementId = settlementId,
                TargetSchoolId = schoolId,
                StartYear = year,
                State = PolityLanguageActionState.Active,
                AnnualLegitimacyCost = cost
            };
            world.PolityLanguageActions.Add(action);
            polity.LastLanguageAdminYear = year;
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "LANGUAGE_ADMIN_STARTED",
                Title = polity.Name + " 启动语言行政：" + type,
                PolityId = polity.Id,
                SettlementId = settlementId
            });
            return action;
        }

        private void StopExpiredLanguageActions(WorldState world, Polity polity, int year)
        {
            foreach (var action in world.PolityLanguageActions.Where(a => a.PolityId == polity.Id
                && a.State == PolityLanguageActionState.Active).OrderBy(a => a.Id).ToList())
            {
                bool stop = false;
                if (action.Type == PolityLanguageActionType.OfficialSchool)
                {
                    var settlementUnit = world.Settlements.FirstOrDefault(p => p.Id == action.TargetSettlementId);
                    action.ZeroAdoptionYears += 5;
                    stop = settlementUnit == null || settlementUnit.LinguisticIntegration >= 0.65
                        || settlementUnit.OccupiedByPolityId.HasValue || action.ZeroAdoptionYears >= 5;
                }
                else if (action.Type == PolityLanguageActionType.BilingualAdmin)
                {
                    var settlementUnit = world.Settlements.FirstOrDefault(p => p.Id == action.TargetSettlementId);
                    stop = settlementUnit == null || settlementUnit.LinguisticIntegration >= 0.65
                        || settlementUnit.OccupiedByPolityId.HasValue;
                }
                else if (action.Type == PolityLanguageActionType.Orthography)
                    stop = polity.Legitimacy < 25;
                else if (action.Type == PolityLanguageActionType.StateMedia)
                    stop = polity.Legitimacy < 30;
                if (!stop) continue;
                action.State = PolityLanguageActionState.Exited;
                action.EndYear = year;
                if (action.Type == PolityLanguageActionType.Orthography)
                {
                    foreach (var lockEntry in world.OrthographyLocks.Where(l => l.PolityId == polity.Id
                        && l.State == "Active"))
                    {
                        lockEntry.State = "Abolished";
                        lockEntry.AbolishedYear = year;
                    }
                }
            }
        }

        /// <summary>语言行政年度成本；与整合度惩罚合计封顶 −1.2/年，且语言项不把正统性打到 0。v1.12 补丁：生效满期奖励。</summary>
        public void SettleLanguageAdministrationCosts(WorldState world, int year)
        {
            if (world == null || !world.PoliticsEnabled) return;
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id))
            {
                double cost = world.PolityLanguageActions.Where(a => a.PolityId == polity.Id
                    && a.State == PolityLanguageActionState.Active).Sum(a => a.AnnualLegitimacyCost);
                if (cost > 0)
                {
                    double lowPenalty = world.Settlements.Any(p => p.PolityId == polity.Id
                        && p.LowLinguisticYears >= 3 && p.LinguisticIntegration < 0.50) ? 0.3 : 0.0;
                    double allowed = Math.Max(0, 1.2 - lowPenalty);
                    cost = Math.Min(cost, allowed);
                    polity.Legitimacy = Math.Max(0, polity.Legitimacy - cost);
                }
                // v1.12 补丁：语言行政见效奖励（每种行动按满期当年一次性结算）
                foreach (var action in world.PolityLanguageActions.Where(a => a.PolityId == polity.Id
                    && a.State == PolityLanguageActionState.Active).OrderBy(a => a.Id))
                {
                    int age = year - action.StartYear;
                    if (action.Type == PolityLanguageActionType.OfficialSchool && age == 5)
                    {
                        var target = world.Settlements.FirstOrDefault(s => s.Id == action.TargetSettlementId
                            && s.Status == SettlementStatus.Active && s.PolityId == polity.Id);
                        if (target != null && target.LinguisticIntegration >= 0.55
                            && !HasLegitimacyGain(world, polity.Id, "LANGUAGE_BENEFIT_OFFICIAL_SCHOOL"))
                            GainLegitimacy(world, polity, 2.0, "LANGUAGE_BENEFIT_OFFICIAL_SCHOOL", "官学见效", year);
                    }
                    else if (action.Type == PolityLanguageActionType.StateMedia && age == 5)
                    {
                        var members = world.Settlements.Where(s => s.Status == SettlementStatus.Active
                            && s.PolityId == polity.Id).ToList();
                        if (members.Count > 0 && members.Average(s => s.LinguisticIntegration) >= 0.55
                            && !HasLegitimacyGain(world, polity.Id, "LANGUAGE_BENEFIT_STATE_MEDIA"))
                            GainLegitimacy(world, polity, 2.0, "LANGUAGE_BENEFIT_STATE_MEDIA", "官方传播见效", year);
                    }
                    else if (action.Type == PolityLanguageActionType.Orthography && age == 10)
                    {
                        if (!HasLegitimacyGain(world, polity.Id, "LANGUAGE_BENEFIT_ORTHOGRAPHY"))
                            GainLegitimacy(world, polity, 3.0, "LANGUAGE_BENEFIT_ORTHOGRAPHY", "正字法见效", year);
                    }
                }
            }
        }

        private static bool HasLegitimacyGain(WorldState world, int polityId, string cause)
        {
            return world.Events.Any(e => e.EventType == "LEGITIMACY_GAIN" && e.PolityId == polityId
                && e.Description == cause);
        }

        private static void GainLegitimacy(WorldState world, Polity polity, double amount, string cause, string title, int year)
        {
            if (polity == null || polity.Status != PolityStatus.Active || amount <= 0) return;
            polity.Legitimacy = Math.Min(100.0, polity.Legitimacy + amount);
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "LEGITIMACY_GAIN",
                Title = polity.Name + " " + title + "，正统性 +" + amount.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                Description = cause,
                PolityId = polity.Id
            });
        }

        private static string PolicyDisplayName(string code)
        {
            switch (code)
            {
                case PolicyRitual: return "国典巡狩";
                case PolicyRelief: return "轻徭薄赋";
                case PolicyRearm: return "整军经武";
                case PolicyReform: return "整饬吏治";
                default: return "无";
            }
        }

        private static double PolicyMilitaryMul(string code)
        {
            switch (code)
            {
                case PolicyRitual: return 0.90;
                case PolicyRelief: return 0.85;
                case PolicyRearm: return 1.15;
                case PolicyReform: return 0.97;
                default: return 1.0;
            }
        }

        /// <summary>
        /// v1.12 补丁：每 10 年一次政权国策窗口（7.7.9）。同一时间只维持 1 项国策 10 年；
        /// 候选：不施行 / 国典巡狩 / 轻徭薄赋 / 整军经武 / 整饬吏治，按 7.7.1 HIGH 档抽样。
        /// </summary>
        public void RunPoliticalPolicies(WorldState world, int year)
        {
            if (world == null || !world.PoliticsEnabled || year % 10 != 0) return;
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id).ToList())
            {
                if (!string.IsNullOrEmpty(polity.ActivePolicy) && year < polity.PolicyEndYear) continue;
                if (!string.IsNullOrEmpty(polity.ActivePolicy) && year >= polity.PolicyEndYear)
                {
                    polity.ActivePolicy = "";
                }
                var members = world.Settlements.Where(s => s.Status == SettlementStatus.Active && s.PolityId == polity.Id)
                    .OrderBy(s => s.Id).ToList();
                double avgLoyalty = members.Count == 0 ? 60.0 : members.Average(s => s.PoliticalLoyalty);
                double avgTension = members.Count == 0 ? 0.0 : members.Average(s => s.Tension);
                bool atWar = polity.IsAtWar;
                double sNone = Clamp01(0.42 + (polity.Legitimacy >= 50 ? 0.08 : 0.0)
                    + (avgLoyalty >= 45 ? 0.08 : 0.0) - (atWar ? 0.18 : 0.0));
                double sRitual = Clamp01(0.22 + 0.50 * Math.Max(0.0, (45.0 - polity.Legitimacy) / 45.0)
                    + 0.10 * Math.Max(0.0, (45.0 - avgLoyalty) / 45.0));
                double sRelief = Clamp01(0.24 + 0.45 * Math.Max(0.0, (40.0 - avgLoyalty) / 40.0)
                    + 0.35 * avgTension + (members.Count(s => s.IndependenceYears >= 1) > 0 ? 0.12 : 0.0));
                double sRearm = Clamp01(0.16 + (atWar ? 0.42 : 0.03)
                    + 0.12 * Math.Max(0.0, (50.0 - polity.WarExhaustion) / 50.0)
                    + 0.08 * Math.Max(0.0, (40.0 - avgLoyalty) / 40.0));
                double sReform = Clamp01(0.20 + 0.42 * Math.Max(0.0, (40.0 - polity.Legitimacy) / 40.0)
                    + 0.22 * avgTension);
                var candidates = new List<DecisionCandidate>
                {
                    new DecisionCandidate { CandidateKey = "NONE", ActionCode = "NONE", TargetId = polity.Id, Score = sNone, Class = DecisionClass.High, Legal = true },
                    new DecisionCandidate { CandidateKey = PolicyRitual, ActionCode = PolicyRitual, TargetId = polity.Id, Score = sRitual, Class = DecisionClass.High, Legal = true },
                    new DecisionCandidate { CandidateKey = PolicyRelief, ActionCode = PolicyRelief, TargetId = polity.Id, Score = sRelief, Class = DecisionClass.High, Legal = true },
                    new DecisionCandidate { CandidateKey = PolicyRearm, ActionCode = PolicyRearm, TargetId = polity.Id, Score = sRearm, Class = DecisionClass.High, Legal = true },
                    new DecisionCandidate { CandidateKey = PolicyReform, ActionCode = PolicyReform, TargetId = polity.Id, Score = sReform, Class = DecisionClass.High, Legal = true }
                };
                DecisionOutcome outcome = _decisions.Decide(world, new DecisionRequest
                {
                    StageCode = "POLICY",
                    DecisionCode = "POLICY:" + polity.Id,
                    Year = year,
                    ActorId = polity.Id,
                    Threshold = 0.05,
                    Candidates = candidates
                });
                if (outcome.Chosen == null) continue;
                string chosen = outcome.Chosen.ActionCode;
                polity.LastPolicyYear = year;
                if (chosen == "NONE")
                {
                    polity.ActivePolicy = "";
                    polity.PolicyEndYear = year;
                    continue;
                }
                polity.ActivePolicy = chosen;
                polity.PolicyEndYear = year + 10;
                if (chosen == PolicyRitual)
                {
                    foreach (var st in members)
                        st.PoliticalLoyalty = Math.Min(100.0, st.PoliticalLoyalty + 4.0);
                }
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "POLICY_ENACTED",
                    Title = polity.Name + " 施行国策：" + PolicyDisplayName(chosen),
                    Description = chosen,
                    PolityId = polity.Id
                });
            }
        }

        /// <summary>v1.12 补丁：国策每年正统性流（恢复/扣减之前结算）。</summary>
        private static void ApplyPolicyLegitimacy(Polity polity)
        {
            if (polity == null || string.IsNullOrEmpty(polity.ActivePolicy)) return;
            if (polity.ActivePolicy == PolicyRitual || polity.ActivePolicy == PolicyReform)
                polity.Legitimacy = Math.Min(100.0, polity.Legitimacy + 0.5);
            else if (polity.ActivePolicy == PolicyRearm)
                polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 0.2);
        }

        public void ProcessWars(WorldState world, int year)
        {
            if (world == null || !world.PoliticsEnabled) return;
            // v1.7 7.5.3-9：每场活跃战争每个参战方每年疲惫 +6——无论当年是否打成战役（空转战争也累计）。
            foreach (var war in world.Wars.Where(w => w.State == WarState.Active).OrderBy(w => w.Id))
                IncreaseExhaustion(world, war, year);
            foreach (var war in world.Wars.Where(w => w.State == WarState.Active).OrderBy(w => w.Id))
                RunWarYear(world, war, year);
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active))
            {
                bool inWar = world.Wars.Any(w => w.State == WarState.Active
                    && world.WarParticipants.Any(p => p.WarId == w.Id && p.Active && p.PolityId == polity.Id));
                if (!inWar)
                    polity.WarExhaustion = Math.Max(0, polity.WarExhaustion - _conf.WarExhaustionRecovery);
            }
        }

        /// <summary>聚落级年度更新：每年更新每个聚落的 LinguisticIntegration / Tension / LowLinguisticYears。</summary>
        public void UpdateSettlements(WorldState world, int year)
        {
            if (world == null || !world.PoliticsEnabled) return;
            // v1.9 7.5.5 封锁（A 方案）：战时海路封锁，每年在战争结算之后重算。
            UpdateBlockades(world, year);
            foreach (var tempPol in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id).ToList())
                UpdateTemporaryCapital(world, tempPol, year);
            var settlementCounts = world.Settlements.Where(s => s.Status == SettlementStatus.Active)
                .GroupBy(p => p.PolityId).ToDictionary(g => g.Key, g => g.Count());
            foreach (var st in world.Settlements.Where(s => s.Status == SettlementStatus.Active).OrderBy(s => s.Id))
            {
                var owner = world.Polities.FirstOrDefault(p => p.Id == st.PolityId);
                if (owner == null || owner.Status != PolityStatus.Active) continue;
                // 聚落级 LinguisticIntegration：与官方标准源的有效互通度 /100
                var standard = world.Settlements.FirstOrDefault(x => x.Id == owner.OfficialStandardSettlementId);
                double li = 1.0;
                if (standard != null && standard.Id != st.Id)
                {
                    var route = world.Routes.FirstOrDefault(r => (r.FromSettlementId == st.Id && r.ToSettlementId == standard.Id)
                        || (r.ToSettlementId == st.Id && r.FromSettlementId == standard.Id));
                    if (route == null)
                    {
                        // 用通路网络的最短路（BFS 简单近似：经中途聚落按平均通行度）
                        li = 0.5;
                    }
                    else
                    {
                        li = Math.Max(0, Math.Min(1, route.Passability + route.InfraBonus));
                    }
                }
                st.LinguisticIntegration = li;
                // Tension：0.35×(LanguageIdentity/100) + 0.30×(1−PoliticalLoyalty/100) + 0.10×(1−Integration) + 0.10×CultureFragmentation + 0.15×(1−LinguisticIntegration)
                var adjRoutes = world.Routes.Where(r => r.FromSettlementId == st.Id || r.ToSettlementId == st.Id).ToList();
                double integration = adjRoutes.Count == 0 ? 0.0
                    : Math.Max(0, Math.Min(1, adjRoutes.Average(r => r.Passability + r.InfraBonus)));
                double frag = st.MixedCulture ? 0.5 : 0.0;
                st.Tension = 0.35 * (st.LanguageIdentity / 100.0)
                    + 0.30 * (1.0 - st.PoliticalLoyalty / 100.0)
                    + 0.10 * (1.0 - integration)
                    + 0.10 * frag
                    + 0.15 * (1.0 - st.LinguisticIntegration);
                st.Tension = Math.Max(0, Math.Min(1.0, st.Tension));
                // 7.5.6.4：过度扩张使每个聚落 Tension + 0.02×Overextension（上限 0.10）
                int ownerSettlementCount;
                if (settlementCounts.TryGetValue(st.PolityId, out ownerSettlementCount))
                {
                    int over = Math.Max(0, ownerSettlementCount - 6);
                    if (over > 0)
                        st.Tension = Math.Min(1.0, st.Tension + Math.Min(0.10, 0.02 * over));
                }
                // v1.12 补丁：国策对聚落 Tension 的每年修正
                if (owner.ActivePolicy == PolicyRelief)
                    st.Tension = Math.Max(0.0, st.Tension - 0.02);
                else if (owner.ActivePolicy == PolicyRearm)
                    st.Tension = Math.Min(1.0, st.Tension + 0.04);
                else if (owner.ActivePolicy == PolicyReform)
                    st.Tension = Math.Max(0.0, st.Tension - 0.01);
                if (st.LinguisticIntegration < 0.50) st.LowLinguisticYears++;
                else if (st.LinguisticIntegration >= 0.55 || st.LowLinguisticYears > 0) st.LowLinguisticYears = 0;
            }
            UpdatePolityStability(world, year);
        }

        /// <summary>
        /// v1.9 7.5.5 封锁（A 方案）：海岸/海岛聚落 S 所属政权与某敌国交战，
        /// 且存在一条可用通路，另一端是敌方（含其盟友、附庸等参战方）控制的海岸/海岛聚落（即封锁方港口），
        /// 则 S 被封锁；战后或通路不再由敌方控制即解除。每年重算，状态变化写事件。
        /// </summary>
        public void UpdateBlockades(WorldState world, int year)
        {
            if (world == null || !world.PoliticsEnabled) return;
            var activeSettlements = world.Settlements.Where(s => s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id).ToList();
            var owners = world.Polities.Where(p => p.Status == PolityStatus.Active)
                .ToDictionary(p => p.Id);
            var enemies = new Dictionary<int, HashSet<int>>();
            foreach (var war in world.Wars.Where(w => w.State == WarState.Active).OrderBy(w => w.Id))
            {
                var attackers = SideParticipants(world, war.Id, "Attacker");
                var defenders = SideParticipants(world, war.Id, "Defender");
                foreach (int a in attackers)
                {
                    foreach (int d in defenders)
                    {
                        if (a == d) continue;
                        if (!enemies.TryGetValue(a, out var ea)) { ea = new HashSet<int>(); enemies[a] = ea; }
                        if (!enemies.TryGetValue(d, out var ed)) { ed = new HashSet<int>(); enemies[d] = ed; }
                        ea.Add(d);
                        ed.Add(a);
                    }
                }
            }
            var byId = activeSettlements.ToDictionary(s => s.Id);
            var controller = new Dictionary<int, int>();
            foreach (var s in activeSettlements)
            {
                int ctrl = s.PolityId;
                if (s.OccupiedByPolityId.HasValue && owners.ContainsKey(s.OccupiedByPolityId.Value))
                    ctrl = s.OccupiedByPolityId.Value;
                controller[s.Id] = ctrl;
            }
            var routes = world.Routes.Where(r => !r.DisabledUntilYear.HasValue || r.DisabledUntilYear.Value < year).ToList();
            foreach (var s in activeSettlements)
            {
                bool was = s.IsBlockaded;
                bool now = false;
                bool coastal = s.Terrain == TerrainCode.Coast || s.Terrain == TerrainCode.Island;
                if (coastal && owners.ContainsKey(s.PolityId)
                    && enemies.TryGetValue(s.PolityId, out var foes) && foes.Count > 0)
                {
                    foreach (var route in routes)
                    {
                        int otherId = route.FromSettlementId == s.Id ? route.ToSettlementId
                            : route.ToSettlementId == s.Id ? route.FromSettlementId : 0;
                        if (otherId == 0) continue;
                        if (!byId.TryGetValue(otherId, out var other)) continue;
                        bool otherCoastal = other.Terrain == TerrainCode.Coast || other.Terrain == TerrainCode.Island;
                        if (!otherCoastal) continue;
                        if (foes.Contains(controller[other.Id])) { now = true; break; }
                    }
                }
                s.IsBlockaded = now;
                if (!was && now)
                {
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "BLOCKADE_START",
                        Title = s.Name + " 被封锁",
                        Description = "战时海路封锁：敌方控制其相邻海岸/海岛港口",
                        SettlementId = s.Id,
                        PolityId = s.PolityId
                    });
                }
                else if (was && !now)
                {
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "BLOCKADE_END",
                        Title = s.Name + " 解除封锁",
                        SettlementId = s.Id,
                        PolityId = s.PolityId
                    });
                }
            }
        }

        private void UpdatePolityStability(WorldState world, int year)
        {
            // v1.12：聚落级独立——相邻 2 个及以上聚落满足条件（v1.12 调参：认同≥62、忠诚≤40、自治≤1、正统性<40 或接壤外敌），
            //   连续 3 年 → 成组独立为新政权；仅当该政权聚落数 ≥ 4 才可发生独立。
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id).ToList())
            {
                var members = world.Settlements.Where(s => s.PolityId == polity.Id
                    && s.Status == SettlementStatus.Active).OrderBy(s => s.Id).ToList();
                if (members.Count < 4) continue;
                var memberIds = new HashSet<int>(members.Select(s => s.Id));
                // 找出满足条件的聚落
                var eligible = new HashSet<int>();
                foreach (var st in members)
                {
                    bool externalBorder = world.Routes.Any(r =>
                        (r.FromSettlementId == st.Id && memberIds.Contains(r.ToSettlementId)
                         && world.Settlements.Any(x => x.Id == r.ToSettlementId && x.PolityId != polity.Id))
                        || (r.ToSettlementId == st.Id && memberIds.Contains(r.FromSettlementId)
                            && world.Settlements.Any(x => x.Id == r.FromSettlementId && x.PolityId != polity.Id)));
                    bool ok = st.LanguageIdentity >= 62
                        && st.PoliticalLoyalty <= 40
                        && st.AutonomyLevel <= 1
                        && (polity.Legitimacy < 40 || externalBorder);
                    if (ok) eligible.Add(st.Id);
                }
                // 相邻（有直接通路）的合格聚落组成连通块，块内 ≥2 个聚落才算候选组
                var byId = world.Settlements.ToDictionary(s => s.Id);
                var visited = new HashSet<int>();
                foreach (var st in members)
                {
                    if (!eligible.Contains(st.Id) || visited.Contains(st.Id)) continue;
                    var group = new List<int>(); var q = new Queue<int>(); q.Enqueue(st.Id); visited.Add(st.Id);
                    while (q.Count > 0)
                    {
                        int cur = q.Dequeue(); group.Add(cur);
                        foreach (var r in world.Routes)
                        {
                            int other = r.FromSettlementId == cur ? r.ToSettlementId
                                : r.ToSettlementId == cur ? r.FromSettlementId : 0;
                            if (other == 0 || !eligible.Contains(other) || visited.Contains(other)) continue;
                            if (!memberIds.Contains(other)) continue;
                            visited.Add(other); q.Enqueue(other);
                        }
                    }
                    if (group.Count < 2) continue;
                    foreach (int id in group) byId[id].IndependenceYears++;
                    // v1.12 补丁：轻徭薄赋每年使合格组的独立进度额外 −1（净进度不增）
                    if (polity.ActivePolicy == PolicyRelief)
                        foreach (int id in group) byId[id].IndependenceYears = Math.Max(0, byId[id].IndependenceYears - 1);
                    var first = byId[group[0]];
                    if (first.IndependenceYears == 1)
                    {
                        world.Events.Add(new WorldEvent
                        {
                            Id = world.NextEventId++,
                            Year = year,
                            EventType = "INDEPENDENCE_WARNING",
                            Title = first.Name + " 等 " + group.Count + " 个聚落出现独立请愿",
                            Description = "连续满足 3 年将脱离 " + polity.Name,
                            PolityId = polity.Id
                        });
                    }
                    if (first.IndependenceYears >= 2)
                    {
                        CreateSuccessorFromSettlements(world, polity, group, year, "独立");
                        foreach (int id in group) byId[id].IndependenceYears = 0;
                    }
                }
                // 不合格聚落清零
                foreach (var st in members)
                    if (!eligible.Contains(st.Id)) st.IndependenceYears = 0;
            }

            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active)
                .OrderBy(p => p.Id).ToList())
            {
                var settlementGroup = world.Settlements.Where(p => p.PolityId == polity.Id && p.Status == SettlementStatus.Active).OrderBy(p => p.Id).ToList();
                if (settlementGroup.Count == 0)
                {
                    CollapsePolity(world, polity, year, "失去全部聚落");
                    continue;
                }
                // v1.12 补丁：连续和平年数（用于同质政权和平红利）
                if (polity.IsAtWar) polity.PeaceYears = 0;
                else if (polity.PeaceYears < 1000) polity.PeaceYears++;
                // 7.5.6.4 过度扩张：每年正统性 −0.15 × Overextension（v1.12：聚落数 − 6）。
                int overextension = Math.Max(0, settlementGroup.Count - 6);
                if (overextension > 0)
                    polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 0.15 * overextension);
                // v1.9 7.5.6.2：疲惫 ≥ 70 每年正统性 −1.0。
                if (polity.WarExhaustion >= _conf.WarExhaustionPeaceThreshold)
                    polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - _conf.ExhaustionLegitimacyPenalty);
                // v1.12 补丁：国策每年正统性流（先于归零判定）
                ApplyPolicyLegitimacy(polity);
                // 7.4 通路 3：正统性归零持续 1 年
                if (polity.Legitimacy <= 0) polity.ZeroLegitimacyYears++;
                else polity.ZeroLegitimacyYears = 0;
                if (polity.ZeroLegitimacyYears >= 1)
                {
                    CollapsePolity(world, polity, year, "正统性归零");
                    continue;
                }
                // 7.4 通路 4：失都倒计时（连续 3 年未能迁都）
                if (CapitalLost(world, polity)) polity.CapitalLostYears++;
                else polity.CapitalLostYears = 0;
                if (polity.CapitalLostYears >= 3)
                {
                    CollapsePolity(world, polity, year, "首府连续失陷");
                    continue;
                }
                // 7.4 通路 5：过半聚落同时处于独立请愿/动乱（IndependenceYears ≥ 2）
                int revolt = settlementGroup.Count(p => p.IndependenceYears >= 2);
                if (revolt * 2 > settlementGroup.Count)
                {
                    CollapsePolity(world, polity, year, "全面叛乱");
                    continue;
                }

                bool lowLanguage = settlementGroup.Any(p => p.LowLinguisticYears >= 3 && p.LinguisticIntegration < 0.50);
                if (lowLanguage)
                    polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 0.3);
                // v1.9 正统性恢复：和平、无过度扩张、无低语言整合惩罚、未被占领时 +1.0/年，上限 70。
                bool occupiedSettlement = settlementGroup.Any(p => p.OccupiedByPolityId.HasValue
                    && p.OccupiedByPolityId.Value != polity.Id);
                if (!polity.IsAtWar && overextension == 0 && !lowLanguage && !occupiedSettlement
                    && polity.Legitimacy < _conf.LegitimacyRecoveryCap)
                {
                    // v1.12 补丁：同质政权连续 3 年和平且无低整合 → 额外 +1.0/年（合计 +2.0/年，上限仍 70）
                    double recover = _conf.LegitimacyRecoveryPerYear;
                    bool homogeneous = settlementGroup.All(p => p.CultureId == polity.StateCultureId);
                    if (homogeneous && polity.PeaceYears >= 3) recover += 1.0;
                    polity.Legitimacy = Math.Min(_conf.LegitimacyRecoveryCap,
                        polity.Legitimacy + recover);
                }
                if (polity.Legitimacy < 6) polity.LowLegitimacyYears++;
                else polity.LowLegitimacyYears = 0;
                // 7.4 第二触发（v1.9 补齐）：某场战争中本方视角战争分数 ≤ −60 且自身战争疲惫 ≥ 50。
                bool desperateWar = false;
                foreach (var war in world.Wars.Where(w => w.State == WarState.Active))
                {
                    var part = world.WarParticipants.FirstOrDefault(x => x.WarId == war.Id
                        && x.Active && x.PolityId == polity.Id);
                    if (part == null) continue;
                    double sideScore = part.Side == "Attacker" ? war.WarScore : -war.WarScore;
                    if (sideScore <= -65 && polity.WarExhaustion >= 55) { desperateWar = true; break; }
                }
                if (polity.LowLegitimacyYears < _conf.CoupLowLegitimacyYears && !desperateWar) continue;
                if (polity.LastCoupYear.HasValue && year - polity.LastCoupYear.Value < 200) continue;
                var members = world.Settlements.Where(s => s.PolityId == polity.Id
                    && s.Status == SettlementStatus.Active).ToList();
                // v1.12：只有聚落数 ≥ 4 才触发政变分裂
                if (members.Count < 4) continue;
                // v1.12 补丁（A）：同质政权（无异文化聚落）不再政变——低正统性只走缓慢恢复、崩溃（正统性归零 / 全面叛乱）
                if (!members.Any(s2 => s2.CultureId != polity.StateCultureId)) continue;
                string coupCause = polity.LowLegitimacyYears >= _conf.CoupLowLegitimacyYears ? "低正统性" : "战争绝望";
                DoCoupSplit(world, polity, members, year, coupCause);
            }
        }

        /// <summary>
        /// v1.12（修订）：政变 → 国家分裂为两个：原主文化国 + 政变文化国（政变文化 = 非原主文化中人口最多）。
        /// 聚落按主文化归类；不连通小块就近并入对方（以双方各自最大连通块为核心做最近邻生长，保证双方连通）；
        /// 不要求聚落数量限制；双方首都各按本方境内 7.7.5 首府评分最高聚落确定（不再强制政变方取原首都）。
        /// </summary>
        private void DoCoupSplit(WorldState world, Polity polity, List<Settlement> members, int year, string cause = "低正统性")
        {
            int origCulture = polity.StateCultureId;
            var nonOrig = members.Where(s => s.CultureId != origCulture)
                .GroupBy(s => s.CultureId)
                .Select(g => new { CultureId = g.Key, Pop = g.Sum(s => (double)s.Population) })
                .OrderByDescending(x => x.Pop).ThenBy(x => x.CultureId).ToList();
            if (nonOrig.Count == 0)
            {
                // v1.12 补丁（A）：同质政权不政变（调用方已过滤；此处防御性返回）
                return;
            }
            int coupCulture = nonOrig[0].CultureId;
            // 归类：主文化 == 政变文化 → 新政变方；其余 → 原方
            var rebel = members.Where(s => s.CultureId == coupCulture).ToList();
            var loyal = members.Where(s => s.CultureId != coupCulture).ToList();
            if (rebel.Count == 0 || loyal.Count == 0) return;

            // 连通修正：按主文化形成连通块，双方各以最大块为核心，其余小块就近并入相邻一方（保证两方通路连通）。
            List<Settlement> rebelFixed;
            List<Settlement> loyalFixed;
            RepairCoupConnectivity(world, rebel, loyal, out rebelFixed, out loyalFixed);
            if (rebelFixed.Count == 0 || loyalFixed.Count == 0) return; // 防御：不可出现空方
            rebel = rebelFixed;
            loyal = loyalFixed;

            // 新政权（首都稍后按本方境内 7.7.5 首府评分最高者确定）
            var newPolity = new Polity
            {
                Id = world.NextPolityId++,
                Name = polity.Name + "·新",
                StateCultureId = coupCulture,
                CulturalPolicy = CulturalPolicy.Neutral,
                CapitalSettlementId = 0,
                OfficialStandardSettlementId = 0,
                Legitimacy = 50,
                WarExhaustion = 0,
                Status = PolityStatus.Active,
                LastDiplomacyYear = -100,
                LastGovernanceReviewYear = -100,
                LastLanguageAdminYear = -100,
                LastSchoolSupportYear = -100
            };
            world.Polities.Add(newPolity);
            // 应用归属（按主文化归类 + 连通修正，不再为首都位置强行划转原首都）
            foreach (var s in rebel) s.PolityId = newPolity.Id;
            foreach (var s in loyal) s.PolityId = polity.Id;
            // 政变方首都 = 本方境内按 7.7.5 首府评分最高者（不再强制取原首都）
            var newCapital = rebel.OrderByDescending(CapitalScore).ThenBy(s => s.Id).First();
            newPolity.CapitalSettlementId = newCapital.Id;
            newPolity.OfficialStandardSettlementId = newCapital.Id;
            // 原方：原首都仍在原方则保留，否则从本方按 7.7.5 评分最高者迁都
            int origCapitalId = polity.CapitalSettlementId;
            var oldCapital = loyal.FirstOrDefault(s => s.Id == origCapitalId)
                ?? loyal.OrderByDescending(CapitalScore).ThenBy(s => s.Id).First();
            polity.CapitalSettlementId = oldCapital.Id;
            polity.TemporaryCapitalSettlementId = null;
            polity.OfficialStandardSettlementId = oldCapital.Id;
            polity.StateCultureId = origCulture;
            polity.Legitimacy = 50;
            polity.LastCoupYear = year;
            polity.LowLegitimacyYears = 0;
            newPolity.LastCoupYear = year;
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "COUP",
                Title = polity.Name + " 政变分裂为 " + polity.Name + " 与 " + newPolity.Name,
                Description = "政变分裂（" + cause + "）：原主文化国与政变文化国分裂；双方首都各按本方境内 7.7.5 首府评分最高聚落确定",
                PolityId = polity.Id,
                PayloadJson = newPolity.Id.ToString()
            });
        }

        /// <summary>7.7.5 首府评分：政治忠诚 + 0.3×人口归一 + 0.3×声望。</summary>
        private static double CapitalScore(Settlement s)
        {
            return s.PoliticalLoyalty + 0.3 * ((double)s.Population / 300.0) + 0.3 * s.Prestige;
        }

        /// <summary>
        /// v1.12：政变分裂的连通修正——按主文化归类后，双方各自取人口最大的连通块为核心；
        /// 其余不连通小块按到双方核心的最近邻距离并入较近一方（同距时先到先得），保证双方各自连通。
        /// </summary>
        private static void RepairCoupConnectivity(WorldState world, List<Settlement> rebel, List<Settlement> loyal,
            out List<Settlement> rebelOut, out List<Settlement> loyalOut)
        {
            var all = rebel.Concat(loyal).ToList();
            var compOf = new Dictionary<int, int>();
            var compSide = new List<int>(); // 0 = 原归类政变方，1 = 原归类原方
            var comps = new List<List<Settlement>>();
            foreach (var sideGroup in new[] { rebel, loyal })
            {
                int sideFlag = sideGroup == rebel ? 0 : 1;
                var unvisited = new HashSet<int>(sideGroup.Select(s => s.Id));
                var byIdLocal = sideGroup.ToDictionary(s => s.Id);
                while (unvisited.Count > 0)
                {
                    int start = unvisited.Min();
                    var comp = new List<Settlement>();
                    var q = new Queue<int>();
                    q.Enqueue(start);
                    unvisited.Remove(start);
                    while (q.Count > 0)
                    {
                        int cur = q.Dequeue();
                        comp.Add(byIdLocal[cur]);
                        foreach (var r in world.Routes)
                        {
                            int other = r.FromSettlementId == cur ? r.ToSettlementId
                                : r.ToSettlementId == cur ? r.FromSettlementId : 0;
                            if (other != 0 && unvisited.Contains(other))
                            {
                                unvisited.Remove(other);
                                q.Enqueue(other);
                            }
                        }
                    }
                    int idx = comps.Count;
                    comps.Add(comp);
                    compSide.Add(sideFlag);
                    foreach (var s in comp) compOf[s.Id] = idx;
                }
            }
            int rebelCore = -1, loyalCore = -1;
            for (int i = 0; i < comps.Count; i++)
            {
                double pop = comps[i].Sum(s => (double)s.Population);
                int core = compSide[i] == 0 ? rebelCore : loyalCore;
                bool better;
                if (core < 0) better = true;
                else
                {
                    double corePop = comps[core].Sum(s => (double)s.Population);
                    better = pop > corePop + 1e-9
                        || (Math.Abs(pop - corePop) <= 1e-9
                            && (comps[i].Count > comps[core].Count
                                || (comps[i].Count == comps[core].Count
                                    && comps[i].Min(s => s.Id) < comps[core].Min(s => s.Id))));
                }
                if (!better) continue;
                if (compSide[i] == 0) rebelCore = i; else loyalCore = i;
            }
            if (rebelCore < 0 || loyalCore < 0)
            {
                rebelOut = new List<Settlement>(rebel);
                loyalOut = new List<Settlement>(loyal);
                return;
            }
            // 连通块邻接图（只在本次分裂的聚落集合内按通路连边）
            var memberIds = new HashSet<int>(all.Select(s => s.Id));
            var adj = new List<HashSet<int>>();
            for (int i = 0; i < comps.Count; i++) adj.Add(new HashSet<int>());
            foreach (var r in world.Routes)
            {
                if (!memberIds.Contains(r.FromSettlementId) || !memberIds.Contains(r.ToSettlementId)) continue;
                int ca = compOf[r.FromSettlementId], cb = compOf[r.ToSettlementId];
                if (ca == cb) continue;
                adj[ca].Add(cb);
                adj[cb].Add(ca);
            }
            // 多源 BFS：从双方核心出发向外生长，未归属块由先到达的一方接管（最近邻）
            var decided = new int[comps.Count];
            for (int i = 0; i < decided.Length; i++) decided[i] = -1;
            var queue = new Queue<int>();
            decided[rebelCore] = 0;
            queue.Enqueue(rebelCore);
            decided[loyalCore] = 1;
            queue.Enqueue(loyalCore);
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                foreach (int nb in adj[cur].OrderBy(x => x))
                {
                    if (decided[nb] != -1) continue;
                    decided[nb] = decided[cur];
                    queue.Enqueue(nb);
                }
            }
            rebelOut = new List<Settlement>();
            loyalOut = new List<Settlement>();
            for (int i = 0; i < comps.Count; i++)
            {
                int side = decided[i] == -1 ? compSide[i] : decided[i];
                if (side == 0) rebelOut.AddRange(comps[i]);
                else loyalOut.AddRange(comps[i]);
            }
        }

        private static bool IsSeatControlled(WorldState world, Settlement s, int polityId)
        {
            if (s == null || s.Status != SettlementStatus.Active || s.PolityId != polityId) return false;
            return !s.OccupiedByPolityId.HasValue || s.OccupiedByPolityId.Value == polityId;
        }

        /// <summary>v1.12：实际行政治所——有效临时首都优先，否则法理原都（CapitalSettlementId）。</summary>
        public static int EffectiveCapitalId(WorldState world, Polity polity)
        {
            if (polity == null) return 0;
            if (polity.TemporaryCapitalSettlementId.HasValue
                && polity.TemporaryCapitalSettlementId.Value != polity.CapitalSettlementId
                && IsSeatControlled(world, world.Settlements.FirstOrDefault(s => s.Id == polity.TemporaryCapitalSettlementId.Value), polity.Id))
                return polity.TemporaryCapitalSettlementId.Value;
            return polity.CapitalSettlementId;
        }

        private bool CapitalLost(WorldState world, Polity polity)
        {
            int seatId = EffectiveCapitalId(world, polity);
            Settlement capital = world.Settlements.FirstOrDefault(s => s.Id == seatId);
            if (capital == null || capital.Status != SettlementStatus.Active
                || capital.PolityId != polity.Id) return true;
            return capital.OccupiedByPolityId.HasValue && capital.OccupiedByPolityId.Value != polity.Id;
        }

        /// <summary>
        /// v1.12：原都被占时仅设/刷新临时首都（法理首都 CapitalSettlementId 不变）；
        /// 原都恢复则撤销临时首都。临时首都在实质上执行首都职能，战争条款判定仍按原都。
        /// </summary>
        private void UpdateTemporaryCapital(WorldState world, Polity polity, int year)
        {
            if (polity == null || polity.Status != PolityStatus.Active) return;
            Settlement original = world.Settlements.FirstOrDefault(s => s.Id == polity.CapitalSettlementId);
            bool originalUnavailable = original == null || original.Status != SettlementStatus.Active
                || original.PolityId != polity.Id || !IsSeatControlled(world, original, polity.Id);
            if (!originalUnavailable)
            {
                if (polity.TemporaryCapitalSettlementId.HasValue)
                {
                    polity.TemporaryCapitalSettlementId = null;
                    polity.CapitalLostYears = 0;
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "CAPITAL_RESTORED",
                        Title = polity.Name + " 原都恢复，撤销临时首都",
                        PolityId = polity.Id,
                        SettlementId = polity.CapitalSettlementId
                    });
                }
                return;
            }
            Settlement temp = polity.TemporaryCapitalSettlementId.HasValue
                ? world.Settlements.FirstOrDefault(s => s.Id == polity.TemporaryCapitalSettlementId.Value)
                : null;
            if (temp != null && temp.Id != polity.CapitalSettlementId && IsSeatControlled(world, temp, polity.Id))
            {
                polity.CapitalLostYears = 0;
                return;
            }
            List<Settlement> candidates = world.Settlements
                .Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active
                    && s.Id != polity.CapitalSettlementId && IsSeatControlled(world, s, polity.Id))
                .OrderByDescending(CapitalScore).ThenBy(s => s.Id).ToList();
            if (candidates.Count > 0)
            {
                Settlement best = candidates[0];
                polity.TemporaryCapitalSettlementId = best.Id;
                polity.CapitalLostYears = 0;
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "TEMPORARY_CAPITAL_SET",
                    Title = polity.Name + " 原都失陷，暂设临时首都 " + best.Name,
                    PolityId = polity.Id,
                    SettlementId = best.Id
                });
            }
            else
            {
                polity.TemporaryCapitalSettlementId = null;
            }
        }

        /// <summary>v1.12：由一组聚落（相邻聚落组）独立成新政权。</summary>
        private Polity CreateSuccessorFromSettlements(WorldState world, Polity old, List<int> memberIds, int year, string reason)
        {
            var members = world.Settlements.Where(s => memberIds.Contains(s.Id) && s.Status == SettlementStatus.Active).ToList();
            if (members.Count == 0) return null;
            var cap = members.OrderByDescending(s => s.Population + 0.3 * s.Prestige).ThenBy(s => s.Id).First();
            var successor = new Polity
            {
                Id = world.NextPolityId++,
                Name = cap.Name + "新邦",
                StateCultureId = cap.CultureId,
                CulturalPolicy = CulturalPolicy.Neutral,
                CapitalSettlementId = cap.Id,
                OfficialStandardSettlementId = cap.Id,
                Legitimacy = 50,
                WarExhaustion = 0,
                Status = PolityStatus.Active,
                LastDiplomacyYear = year,
                LastGovernanceReviewYear = year,
                LastLanguageAdminYear = -100,
                LastSchoolSupportYear = -100
            };
            world.Polities.Add(successor);
            foreach (var st in members)
            {
                st.PolityId = successor.Id;
                st.AutonomyLevel = 1;
                st.AutonomyBufferUntilYear = 0;
                st.OccupiedByPolityId = null;
                st.OccupiedSinceYear = null;
            }
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "SETTLEMENT_INDEPENDENCE",
                Title = cap.Name + " 等 " + members.Count + " 个聚落从 " + (old != null ? old.Name : "原政权") + " 分立（" + reason + "）",
                Description = "新政权 #" + successor.Id,
                PolityId = successor.Id
            });
            // 原政权若已无聚落 → 灭亡
            if (old != null && old.Status == PolityStatus.Active
                && !world.Settlements.Any(x => x.PolityId == old.Id && x.Status == SettlementStatus.Active))
                CollapsePolity(world, old, year, "失去全部聚落");
            return successor;
        }

    public void UpdateCulture(WorldState world, int year)
    {
        if (world == null || !world.PoliticsEnabled)
        {
            return;
        }
        foreach (Polity polity in from p in world.Polities
            where p.Status == PolityStatus.Active
            orderby p.Id
            select p)
        {
            if (polity.OverlordPolityId.HasValue)
            {
                Polity polity2 = world.Polities.FirstOrDefault((Polity p) => p.Id == polity.OverlordPolityId.Value && p.Status == PolityStatus.Active);
                if (polity2 != null && polity.StateCultureId == polity2.StateCultureId)
                {
                    polity.SameCultureYears++;
                }
                else if (polity2 != null)
                {
                    polity.SameCultureYears = 0;
                }
            }
            else
            {
                polity.SameCultureYears = 0;
            }
            List<Settlement> list = (from s in world.Settlements
                where s.PolityId == polity.Id && s.Status == SettlementStatus.Active
                orderby s.Id
                select s).ToList();
            if (list.Count == 0)
            {
                continue;
            }
            foreach (Settlement settlement in list)
            {
                // 7.7.5 高忠诚连续年数：PoliticalLoyalty > 75 则 +1，否则清零
                if (settlement.PoliticalLoyalty > 75.0) settlement.HighLoyaltyYears++;
                else settlement.HighLoyaltyYears = 0;
                if (settlement.CulturalAffinities == null || settlement.CulturalAffinities.Count == 0)
                {
                    settlement.CulturalAffinities = new Dictionary<int, double>();
                    foreach (CultureCircle culture2 in world.Cultures)
                    {
                        settlement.CulturalAffinities[culture2.Id] = ((culture2.Id == settlement.CultureId) ? 100 : 0);
                    }
                }
                Settlement settlementUnit = settlement; // 聚落级政治属性
                double num = Affinity(settlement, settlement.CultureId);
                bool flag = settlement.MixedCulture || world.Cultures.Any((CultureCircle c) => c.Id != settlement.CultureId && Affinity(settlement, c.Id) >= 35.0);
                double num2;
                if (polity.CulturalPolicy == CulturalPolicy.Assimilate)
                {
                    num2 = 3.0;
                }
                else
                {
                    num2 = ((polity.CulturalPolicy == CulturalPolicy.Plural) ? 0.2 : 1.0);
                }
                double num3;
                if (settlementUnit == null)
                {
                    num3 = 1.0;
                }
                else if (settlementUnit.AutonomyLevel <= 0)
                {
                    num3 = 1.2;
                }
                else
                {
                    num3 = ((settlementUnit.AutonomyLevel == 1) ? 1.0 : 0.5);
                }
                double num4 = (TreatyMath.HasCultureAutonomy(world, settlement.Id, year) ? 0.5 : 1.0);
                double num5 = Math.Max(0.25, num3 * num4);
                double num6;
                if (settlement.LanguageIdentity >= 70.0)
                {
                    num6 = 0.5;
                }
                else
                {
                    num6 = ((settlement.LanguageIdentity <= 25.0) ? 1.5 : 1.0);
                }
                double num7 = (flag ? 0.5 : 1.0);
                double num8 = 1.0;
                if (world.PolityRelations.Any((PolityRelation r) => r.CultureAgreement && (r.PolityAId == polity.Id || r.PolityBId == polity.Id)))
                {
                    num8 *= 0.8;
                }
                double num9 = 1.0;
                Settlement settlement2 = world.Settlements.FirstOrDefault((Settlement s) => s.Id == polity.OfficialStandardSettlementId);
                if (settlement2 != null && settlement2.CultureId == polity.StateCultureId && world.SchoolActions.Any((SchoolAction a) => a.State == SchoolActionState.Active && a.Type == SchoolActionType.TongWenLecture && world.Houses.Any((House h) => h.Id == a.HouseId && h.SettlementId == settlement.Id)))
                {
                    num9 = 1.2;
                }
                bool flag2 = world.PolityLanguageActions.Any((PolityLanguageAction a) => a.PolityId == polity.Id && a.State == PolityLanguageActionState.Active && a.Type == PolityLanguageActionType.OfficialSchool);
                bool flag3 = world.PolityLanguageActions.Any((PolityLanguageAction a) => a.PolityId == polity.Id && a.State == PolityLanguageActionState.Active && a.Type == PolityLanguageActionType.Orthography);
                bool flag4 = world.PolityLanguageActions.Any((PolityLanguageAction a) => a.PolityId == polity.Id && a.State == PolityLanguageActionState.Active && a.Type == PolityLanguageActionType.StateMedia);
                double num10 = 1.0 + (flag2 ? 0.25 : 0.0) + (flag3 ? 0.2 : 0.0) + (flag4 ? 0.35 : 0.0);
                double num11 = num5 * num6 * num7 * num8;
                double num12 = _conf.AssimilationLocalRate * num11;
                double num13 = _conf.AssimilationStateRate * num2 * num11 * num9 * num10;
                int primaryCultureId = settlement.CultureId;
                List<KeyValuePair<int, double>> list2 = (from kv in settlement.CulturalAffinities
                    where kv.Key != primaryCultureId && kv.Value > 0.0
                    orderby kv.Key
                    select kv).ToList();
                double num14 = list2.Sum((KeyValuePair<int, double> kv) => kv.Value);
                if (num14 > 0.0 && num12 > 0.0)
                {
                    double num15 = Affinity(settlement, primaryCultureId);
                    foreach (KeyValuePair<int, double> item in list2)
                    {
                        double num16 = Math.Min(num12 * item.Value / num14, item.Value);
                        if (!(num16 <= 0.0))
                        {
                            SetAffinity(settlement, item.Key, item.Value - num16);
                            num15 += num16;
                        }
                    }
                    SetAffinity(settlement, primaryCultureId, num15);
                }
                if (polity.StateCultureId != primaryCultureId && num13 > 0.0)
                {
                    List<KeyValuePair<int, double>> list3 = (from kv in settlement.CulturalAffinities
                        where kv.Key != polity.StateCultureId && kv.Value > 0.0
                        orderby kv.Key
                        select kv).ToList();
                    double num17 = list3.Sum((KeyValuePair<int, double> kv) => kv.Value);
                    if (num17 > 0.0)
                    {
                        double num18 = Affinity(settlement, polity.StateCultureId);
                        foreach (KeyValuePair<int, double> item2 in list3)
                        {
                            double num19 = Math.Min(num13 * item2.Value / num17, item2.Value);
                            if (!(num19 <= 0.0))
                            {
                                SetAffinity(settlement, item2.Key, item2.Value - num19);
                                num18 += num19;
                            }
                        }
                        SetAffinity(settlement, polity.StateCultureId, num18);
                    }
                }
                if (settlement.CulturalAffinities.Count > 0)
                {
                    foreach (int item3 in settlement.CulturalAffinities.Keys.OrderBy((int k) => k).ToList())
                    {
                        settlement.CulturalAffinities[item3] = Math.Round(settlement.CulturalAffinities[item3], 3);
                    }
                    double num20 = settlement.CulturalAffinities.Values.Sum();
                    if (Math.Abs(num20 - 100.0) > 1E-09)
                    {
                        int key = (from kv in settlement.CulturalAffinities
                            orderby kv.Value descending, kv.Key
                            select kv).First().Key;
                        settlement.CulturalAffinities[key] = Math.Round(settlement.CulturalAffinities[key] + (100.0 - num20), 3);
                    }
                }
                settlement.MixedCulture = Enumerable.Count(settlement.CulturalAffinities.Values, (double v) => v >= 35.0) > 1;
                double politicalLoyalty = settlement.PoliticalLoyalty;
                if (settlement.CultureId != polity.StateCultureId)
                {
                    if (polity.CulturalPolicy == CulturalPolicy.Assimilate)
                    {
                        settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty - 0.15);
                    }
                    else if (polity.CulturalPolicy == CulturalPolicy.Plural)
                    {
                        settlement.PoliticalLoyalty = Math.Min(100.0, settlement.PoliticalLoyalty + 0.1);
                    }
                }
                bool flag5 = settlement.OccupiedByPolityId.HasValue && settlement.OccupiedByPolityId.Value != settlement.PolityId;
                if (flag5)
                {
                    settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty - _conf.OccupationLoyaltyPenalty);
                }
                else if (polity.IsAtWar)
                {
                    settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty - _conf.WarLoyaltyPenalty);
                }
                if (!flag5 && polity.WarExhaustion >= _conf.WarExhaustionPeaceThreshold)
                {
                    settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty - _conf.ExhaustionLoyaltyPenalty);
                }
                if (polity.Legitimacy < 25.0)
                {
                    settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty - _conf.CriticalLegitimacyLoyaltyPenalty);
                }
                else if (polity.Legitimacy < 40.0)
                {
                    settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty - _conf.LowLegitimacyLoyaltyPenalty);
                }
                if (settlementUnit != null && settlementUnit.AutonomyLevel >= 2 && !flag5)
                {
                    settlement.PoliticalLoyalty = Math.Min(60.0, settlement.PoliticalLoyalty + 0.5);
                }
                if (!polity.IsAtWar && !flag5 && !settlement.IsBlockaded && settlement.PoliticalLoyalty < 60.0)
                {
                    settlement.PoliticalLoyalty = Math.Min(60.0, settlement.PoliticalLoyalty + 0.2);
                }
                // v1.12 补丁：国策每年忠诚修正（计入单年 |Δ|≤1.5 封顶）
                if (polity.ActivePolicy == PolicyRelief)
                    settlement.PoliticalLoyalty = Math.Min(100.0, settlement.PoliticalLoyalty + 0.4);
                else if (polity.ActivePolicy == PolicyRearm)
                    settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty - 0.3);
                else if (polity.ActivePolicy == PolicyReform)
                    settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty - 0.15);
                double num21 = settlement.PoliticalLoyalty - politicalLoyalty;
                if (num21 > 1.5)
                {
                    settlement.PoliticalLoyalty = politicalLoyalty + 1.5;
                }
                else if (num21 < -1.5)
                {
                    settlement.PoliticalLoyalty = politicalLoyalty - 1.5;
                }
                settlement.PoliticalLoyalty = Math.Max(0.0, Math.Min(100.0, settlement.PoliticalLoyalty));
                bool flag6 = false;
                if (Affinity(settlement, settlement.CultureId) < 30.0 && Affinity(settlement, polity.StateCultureId) >= 50.0)
                {
                    settlement.CultureShiftYears++;
                    if (settlement.CultureShiftYears >= 3)
                    {
                        int cultureId = settlement.CultureId;
                        settlement.CultureId = polity.StateCultureId;
                        settlement.CultureShiftYears = 0;
                        settlement.CultureLeadYears = 0;
                        settlement.PoliticalLoyalty = Math.Min(100.0, settlement.PoliticalLoyalty + 10.0);
                        flag6 = true;
                        world.Events.Add(new WorldEvent
                        {
                            Id = world.NextEventId++,
                            Year = year,
                            EventType = "CULTURE_SHIFT",
                            Title = settlement.Name + " 主文化由 #" + cultureId + " 转为 #" + polity.StateCultureId,
                            Description = "官方推广（政策/官学/正字法/官方媒体）；旧文化亲和度保留",
                            PolityId = polity.Id,
                            SettlementId = settlement.Id
                        });
                    }
                }
                else
                {
                    settlement.CultureShiftYears = 0;
                }
                if (flag6)
                {
                    continue;
                }
                int leadCulture = 0;
                if (settlement.CulturalAffinities.Count > 0)
                {
                    KeyValuePair<int, double> keyValuePair = (from kv in settlement.CulturalAffinities
                        orderby kv.Value descending, kv.Key
                        select kv).First();
                    if (keyValuePair.Key != settlement.CultureId && keyValuePair.Key != polity.StateCultureId && keyValuePair.Value >= Affinity(settlement, settlement.CultureId) + 10.0)
                    {
                        leadCulture = keyValuePair.Key;
                    }
                }
                if (leadCulture != 0)
                {
                    settlement.CultureLeadYears++;
                    if (settlement.CultureLeadYears >= 2)
                    {
                        int cultureId2 = settlement.CultureId;
                        settlement.CultureId = leadCulture;
                        settlement.CultureLeadYears = 0;
                        settlement.CultureShiftYears = 0;
                        CultureCircle cultureCircle = world.Cultures.FirstOrDefault((CultureCircle c) => c.Id == leadCulture);
                        if (cultureCircle != null && cultureCircle.Status == CultureStatus.Dormant)
                        {
                            cultureCircle.Status = CultureStatus.Active;
                        }
                        world.Events.Add(new WorldEvent
                        {
                            Id = world.NextEventId++,
                            Year = year,
                            EventType = "CULTURE_SHIFT",
                            Title = settlement.Name + " 主文化由 #" + cultureId2 + " 转为 #" + leadCulture,
                            Description = "MIGRATION；不附带政治忠诚 +10",
                            PolityId = polity.Id,
                            SettlementId = settlement.Id
                        });
                    }
                }
                else
                {
                    settlement.CultureLeadYears = 0;
                }
            }
            UpdateStateCultureCandidate(world, polity, list);
        }
        foreach (CultureCircle culture in world.Cultures)
        {
            if (!world.Settlements.Any((Settlement s) => s.Status == SettlementStatus.Active && s.CultureId == culture.Id))
            {
                culture.Status = CultureStatus.Dormant;
            }
        }
    }

    private void UpdateStateCultureCandidate(WorldState world, Polity polity, List<Settlement> members)
    {
        double total = Math.Max(1.0, ((IEnumerable<Settlement>)members).Sum((Func<Settlement, double>)((Settlement s) => s.Population)));
        var source = (from s in members
            group s by s.CultureId into g
            select new
            {
                Culture = g.Key,
                Share = ((IEnumerable<Settlement>)g).Sum((Func<Settlement, double>)((Settlement s) => s.Population)) / total
            } into x
            orderby x.Share descending, x.Culture
            select x).ToList();
        double num = (from x in source
            where x.Culture == polity.StateCultureId
            select x.Share).DefaultIfEmpty(0.0).First();
        var anon = (from x in source
            where x.Culture != polity.StateCultureId && x.Share >= 0.55
            orderby x.Share descending
            select x).FirstOrDefault();
        if (num < 0.35 && anon != null)
        {
            if (polity.StateCultureCandidateId == anon.Culture)
            {
                polity.StateCultureShareYears++;
                return;
            }
            polity.StateCultureCandidateId = anon.Culture;
            polity.StateCultureShareYears = 1;
        }
        else
        {
            polity.StateCultureCandidateId = null;
            polity.StateCultureShareYears = 0;
        }
    }

    private static double Affinity(Settlement settlement, int cultureId)
    {
        double value;
        return (settlement.CulturalAffinities != null && settlement.CulturalAffinities.TryGetValue(cultureId, out value)) ? value : 0.0;
    }

    private static void SetAffinity(Settlement settlement, int cultureId, double value)
    {
        if (settlement.CulturalAffinities == null)
        {
            settlement.CulturalAffinities = new Dictionary<int, double>();
        }
        settlement.CulturalAffinities[cultureId] = Math.Max(0.0, value);
    }

    public void RunCultureReview(WorldState world, int year)
    {
        if (world == null || !world.PoliticsEnabled || year % 10 != 0)
        {
            return;
        }
        foreach (Polity polity in from p in world.Polities
            where p.Status == PolityStatus.Active
            orderby p.Id
            select p)
        {
            if (polity.StateCultureCandidateId.HasValue && polity.StateCultureShareYears >= 5)
            {
                int stateCultureId = polity.StateCultureId;
                polity.StateCultureId = polity.StateCultureCandidateId.Value;
                polity.StateCultureCandidateId = null;
                polity.StateCultureShareYears = 0;
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "STATE_CULTURE_CHANGE",
                    Title = polity.Name + " 国家文化由 #" + stateCultureId + " 切换为 #" + polity.StateCultureId,
                    PolityId = polity.Id
                });
            }
            List<Settlement> list = (from s in world.Settlements
                where s.PolityId == polity.Id && s.Status == SettlementStatus.Active
                orderby s.Id
                select s).ToList();
            if (list.Count == 0)
            {
                continue;
            }
            double num = Math.Max(1.0, ((IEnumerable<Settlement>)list).Sum((Func<Settlement, double>)((Settlement s) => s.Population)));
            double num2 = list.Where((Settlement s) => s.CultureId == polity.StateCultureId).Sum((Func<Settlement, double>)((Settlement s) => s.Population)) / num;
            CultureCircle cultureCircle = world.Cultures.FirstOrDefault((CultureCircle c) => c.Id == polity.StateCultureId);
            double num3 = ((cultureCircle != null && (cultureCircle.Trait1 == CultureTraitCode.Inclusive || cultureCircle.Trait2 == CultureTraitCode.Inclusive)) ? 0.7 : 0.65);
            bool flag = world.PolityLanguageActions.Any((PolityLanguageAction a) => a.PolityId == polity.Id && a.State == PolityLanguageActionState.Active && (a.Type == PolityLanguageActionType.OfficialSchool || a.Type == PolityLanguageActionType.Orthography || a.Type == PolityLanguageActionType.StateMedia));
            CulturalPolicy culturalPolicy = ((polity.Legitimacy >= 50.0 && (num2 >= num3 || ((num2 >= _conf.OfficialPromotionMinShare) & flag))) ? CulturalPolicy.Assimilate : ((num2 < 0.5) ? CulturalPolicy.Plural : CulturalPolicy.Neutral));
            if (culturalPolicy != polity.CulturalPolicy)
            {
                polity.CulturalPolicy = culturalPolicy;
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "CULTURAL_POLICY",
                    Title = polity.Name + " 文化政策改为 " + culturalPolicy,
                    PolityId = polity.Id
                });
            }
            TrySupportCourtSchool(world, polity, year);
            DecisionRequest decisionRequest = new DecisionRequest
            {
                StageCode = "CULTURE_REVIEW",
                DecisionCode = "CANON",
                Year = year,
                ActorId = polity.Id,
                Threshold = 0.05,
                Candidates = new List<DecisionCandidate>()
            };
            School school = (polity.AdoptedSchoolId.HasValue ? world.Schools.FirstOrDefault((School s) => s.Id == polity.AdoptedSchoolId.Value) : null);
            double num4 = ((school != null) ? AdoptionScore(world, polity, school) : 0.0);
            foreach (School school2 in from s in world.Schools
                where s.Status == SchoolStatus.Active
                orderby s.Id
                select s)
            {
                if (school2.Id != polity.AdoptedSchoolId && school2.Standing >= 40.0 && (world.Houses.Any((House h) => h.SchoolId == school2.Id && h.State != HouseState.Destroyed && world.Settlements.Any((Settlement s) => s.Id == h.SettlementId && s.PolityId == polity.Id)) || SupportInPolity(world, school2.Id, polity.Id) >= 100.0))
                {
                    double num5 = AdoptionScore(world, polity, school2);
                    if ((school != null || !(num5 < 0.45)) && (school == null || !(num5 < num4 + 0.15)))
                    {
                        decisionRequest.Candidates.Add(new DecisionCandidate
                        {
                            CandidateKey = "ADOPT|" + school2.Id,
                            ActionCode = "ADOPT",
                            TargetId = school2.Id,
                            Score = Math.Min(1.0, num5),
                            Class = DecisionClass.High,
                            Legal = true
                        });
                    }
                }
            }
            DecisionOutcome outcome = _decisions.Decide(world, decisionRequest);
            if (outcome.Chosen == null)
            {
                continue;
            }
            School school3 = world.Schools.FirstOrDefault((School s) => s.Id == outcome.Chosen.TargetId);
            if (school3 == null)
            {
                continue;
            }
            CanonVersion currentCanon = _schools.GetCurrentCanon(world, school3.Id);
            if (currentCanon == null)
            {
                continue;
            }
            if (polity.AdoptedSchoolId.HasValue && polity.AdoptedSchoolId.Value != school3.Id)
            {
                School school4 = world.Schools.FirstOrDefault((School s) => s.Id == polity.AdoptedSchoolId.Value);
                polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 10.0);
                if (school4 != null)
                {
                    SchoolPolityRelation orCreatePolityRelation = _schools.GetOrCreatePolityRelation(world, school4.Id, polity.Id);
                    orCreatePolityRelation.Value = Math.Max(-100.0, orCreatePolityRelation.Value - 10.0);
                }
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "CANON_ABOLISHED",
                    Title = polity.Name + " 废经",
                    PolityId = polity.Id
                });
            }
            else
            {
                polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 5.0);
            }
            polity.AdoptedSchoolId = school3.Id;
            polity.AdoptedCanonVersion = currentCanon.Version;
            _schools.ChangeStanding(world, school3, 15.0);
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "CANON_ADOPTED",
                Title = polity.Name + " 采 " + school3.Name + " 经典 v" + currentCanon.Version,
                PolityId = polity.Id
            });
        }
        RunVassalReviews(world, year);
    }

    public void RunVassalReviews(WorldState world, int year)
    {
        if (world == null || !world.PoliticsEnabled || year % 10 != 0)
        {
            return;
        }
        foreach (Polity vassal in (from p in world.Polities
            where p.Status == PolityStatus.Active && p.OverlordPolityId.HasValue
            orderby p.Id
            select p).ToList())
        {
            Polity overlord = world.Polities.FirstOrDefault((Polity p) => p.Id == vassal.OverlordPolityId.Value && p.Status == PolityStatus.Active);
            if (overlord == null || overlord.Id == vassal.Id)
            {
                continue;
            }
            int num = world.Settlements.Count(p => p.PolityId == vassal.Id && p.Status == SettlementStatus.Active);
            int num2 = world.Settlements.Count(p => p.PolityId == overlord.Id && p.Status == SettlementStatus.Active);
            double value = GetRelation(world, vassal.Id, overlord.Id).Value;
            if (vassal.SameCultureYears >= _conf.VassalMergeYears && (vassal.Legitimacy < 35.0 || value >= 60.0) && num <= _conf.VassalMaxSettlements && num2 <= _conf.OverlordMaxSettlements && !vassal.IsAtWar && !overlord.IsAtWar)
            {
                double score = Clamp01(0.4 + 0.2 * Clamp01(value / 100.0) + 0.2 * (1.0 - vassal.Legitimacy / 100.0) + 0.1 * Math.Max(0.0, 1.0 - (double)num / 6.0));
                double score2 = Clamp01(0.45 + 0.15 * (vassal.Legitimacy / 100.0) + 0.1 * (1.0 - Clamp01(value / 100.0)) + 0.1 * Math.Max(0.0, 1.0 - (double)num / 6.0));
                DecisionOutcome decisionOutcome = _decisions.Decide(world, new DecisionRequest
                {
                    StageCode = "VASSAL_MERGE",
                    DecisionCode = "MERGE:" + vassal.Id,
                    Year = year,
                    ActorId = overlord.Id,
                    Threshold = 0.05,
                    Candidates = new List<DecisionCandidate>
                    {
                        new DecisionCandidate
                        {
                            CandidateKey = "ANNEX",
                            ActionCode = "ANNEX",
                            TargetId = vassal.Id,
                            Score = score,
                            Class = DecisionClass.High,
                            Legal = true
                        },
                        new DecisionCandidate
                        {
                            CandidateKey = "KEEP",
                            ActionCode = "KEEP",
                            TargetId = vassal.Id,
                            Score = score2,
                            Class = DecisionClass.High,
                            Legal = true
                        }
                    }
                });
                if (decisionOutcome.Chosen != null && decisionOutcome.Chosen.ActionCode == "ANNEX")
                {
                    AnnexVassal(world, overlord, vassal, year);
                    continue;
                }
            }
            bool protectionBroken = vassal.ProtectionBroken;
            bool flag = overlord.Legitimacy < 25.0;
            bool flag2 = overlord.LastDefeatYear.HasValue && year - overlord.LastDefeatYear.Value <= 10;
            if (protectionBroken || flag || flag2)
            {
                double score3 = Clamp01(0.4 + (protectionBroken ? 0.25 : 0.0) + 0.2 * Clamp01((50.0 - overlord.Legitimacy) / 50.0) + (flag2 ? 0.15 : 0.0));
                double score4 = Clamp01(0.35 + (protectionBroken ? 0.0 : 0.15) + 0.15 * (vassal.Legitimacy / 100.0) + 0.1 * Clamp01(value / 100.0));
                DecisionOutcome decisionOutcome2 = _decisions.Decide(world, new DecisionRequest
                {
                    StageCode = "VASSAL_INDEPENDENCE",
                    DecisionCode = "INDEPENDENCE:" + vassal.Id,
                    Year = year,
                    ActorId = vassal.Id,
                    Threshold = 0.05,
                    Candidates = new List<DecisionCandidate>
                    {
                        new DecisionCandidate
                        {
                            CandidateKey = "INDEPENDENT",
                            ActionCode = "INDEPENDENT",
                            TargetId = overlord.Id,
                            Score = score3,
                            Class = DecisionClass.High,
                            Legal = true
                        },
                        new DecisionCandidate
                        {
                            CandidateKey = "STAY",
                            ActionCode = "STAY",
                            TargetId = overlord.Id,
                            Score = score4,
                            Class = DecisionClass.High,
                            Legal = true
                        }
                    }
                });
                if (decisionOutcome2.Chosen != null && decisionOutcome2.Chosen.ActionCode == "INDEPENDENT")
                {
                    ReleaseVassal(world, vassal, overlord, year, _conf.VassalIndepTruceYears, "宗主保护失效");
                }
            }
        }
    }

    private static double Clamp01(double value)
    {
        return Math.Max(0.0, Math.Min(1.0, value));
    }

    private void AnnexVassal(WorldState world, Polity overlord, Polity vassal, int year)
    {
        if (vassal == null || vassal.Status != PolityStatus.Active)
        {
            return;
        }
        foreach (var settlement in world.Settlements.Where(s => s.PolityId == vassal.Id && s.Status == SettlementStatus.Active).OrderBy(s => s.Id).ToList())
        {
            settlement.PolityId = overlord.Id;
            settlement.OccupiedByPolityId = null;
            settlement.OccupiedSinceYear = null;
            settlement.PoliticalLoyalty = Math.Min(settlement.PoliticalLoyalty, 20.0);
            if (settlement.CultureId != overlord.StateCultureId)
            {
                settlement.AutonomyLevel = 2;
                settlement.AutonomyBufferUntilYear = year + 10;
            }
            else
            {
                settlement.AutonomyLevel = 1;
                settlement.AutonomyBufferUntilYear = 0;
            }
        }
        vassal.OverlordPolityId = null;
        vassal.ProtectionBroken = false;
        CollapsePolity(world, vassal, year, "被宗主吞并");
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "VASSAL_ANNEXED",
            Title = overlord.Name + " 合并附庸 " + vassal.Name,
            Description = "同国家文化连续 " + vassal.SameCultureYears + " 年；附庸转为历史",
            PolityId = overlord.Id
        });
    }

    private void ReleaseVassal(WorldState world, Polity vassal, Polity overlord, int year, int truceYears, string reason)
    {
        vassal.OverlordPolityId = null;
        vassal.ProtectionBroken = false;
        vassal.SameCultureYears = 0;
        foreach (Treaty item in world.Treaties.Where((Treaty t) => t.Active && t.Type == TreatyType.Vassal && ((t.PolityAId == vassal.Id && t.PolityBId == overlord.Id) || (t.PolityAId == overlord.Id && t.PolityBId == vassal.Id))))
        {
            item.Active = false;
            item.EndYear = year;
        }
        PolityRelation relation = GetRelation(world, vassal.Id, overlord.Id);
        relation.Value = Math.Max(-100.0, relation.Value - 20.0);
        if (truceYears > 0)
        {
            world.Truces.Add(new Truce
            {
                Id = world.NextTruceId++,
                PolityAId = Math.Min(vassal.Id, overlord.Id),
                PolityBId = Math.Max(vassal.Id, overlord.Id),
                StartYear = year,
                EndYear = year + truceYears
            });
        }
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "VASSAL_INDEPENDENCE",
            Title = vassal.Name + " 脱离 " + overlord.Name + " 独立（" + reason + "）",
            Description = "关系 −20；停战 " + truceYears + " 年",
            PolityId = vassal.Id
        });
    }

    private void TrySupportCourtSchool(WorldState world, Polity polity, int year)
    {
        if (polity.Legitimacy < 40.0 || year - polity.LastSchoolSupportYear < 20 || Enumerable.Count(world.Schools, (School s) => s.Status == SchoolStatus.Active) >= 4)
        {
            return;
        }
        List<School> list = world.Schools.Where((School s) => s.Status == SchoolStatus.Active).ToList();
        School school = (polity.AdoptedSchoolId.HasValue ? world.Schools.FirstOrDefault((School s) => s.Id == polity.AdoptedSchoolId.Value) : null);
        if (list.Count != 0 && (school == null || school.Status == SchoolStatus.Active) && !(list.Max((School s) => s.Standing) < 40.0))
        {
            return;
        }
        Settlement capital = world.Settlements.FirstOrDefault((Settlement s) => s.Id == EffectiveCapitalId(world, polity) && s.Status == SettlementStatus.Active);
        if (capital == null)
        {
            return;
        }
        int num = ((_config.Balance.School == null) ? 2 : _config.Balance.School.LectureSlots);
        if (Enumerable.Count(world.Houses, (House h) => h.SettlementId == capital.Id && h.Type == HouseType.Academy && h.State != HouseState.Destroyed) >= num)
        {
            return;
        }
        DoctrineCode doctrineCode = ((!world.Settlements.Any(p => p.PolityId == polity.Id && p.Status == SettlementStatus.Active && p.LinguisticIntegration < 0.55)) ? (world.Wars.Any((War w) => w.State == WarState.Active && world.WarParticipants.Any((WarParticipant p) => p.WarId == w.Id && p.PolityId == polity.Id && p.Active)) ? DoctrineCode.BaoYu : DoctrineCode.TongYi) : DoctrineCode.TongWen);
        School school2 = _schools.CreateAiSchool(world, doctrineCode, capital.Id, polity.Name + "宫廷" + (_config.Doctrines[doctrineCode].Name ?? doctrineCode.ToString()) + "派");
        if (school2 != null)
        {
            school2.Standing = 30.0;
            _schools.AddOrSetSupport(world, school2.Id, capital.Id, 40.0);
            polity.LastSchoolSupportYear = year;
            polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 5.0);
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "COURT_SCHOOL_FOUNDED",
                Title = polity.Name + " 扶植宫廷学派 " + school2.Name,
                PolityId = polity.Id,
                SettlementId = capital.Id
            });
        }
    }

    private double AdoptionScore(WorldState world, Polity polity, School school)
    {
        double num = Math.Max(1.0, world.Settlements.Where((Settlement s) => s.PolityId == polity.Id && s.Status == SettlementStatus.Active).Sum((Func<Settlement, double>)((Settlement s) => s.Population)));
        double num2 = SupportInPolity(world, school.Id, polity.Id);
        int num3 = _schools.CanonAgreementCount(world, school, polity, out var comparable);
        double num4 = ((comparable > 0) ? ((double)num3 / (double)comparable) : 0.0);
        Settlement start = world.Settlements.FirstOrDefault((Settlement s) => s.Id == school.StartSettlementId);
        CultureCircle cultureCircle = ((start != null) ? world.Cultures.FirstOrDefault((CultureCircle c) => c.Id == start.CultureId) : null);
        bool flag = cultureCircle != null && cultureCircle.Id == polity.StateCultureId;
        Polity polity2 = ((start != null) ? world.Polities.FirstOrDefault((Polity p) => p.Id == start.PolityId) : null);
        bool flag2 = polity2 != null && polity2.Id != polity.Id && GetRelation(world, polity2.Id, polity.Id).Alliance;
        return 0.4 * (school.Standing / 100.0) + 0.3 * Math.Min(1.0, num2 / num) + 0.2 * num4 + 0.1 * (double)((flag | flag2) ? 1 : 0);
    }

    private double SupportInPolity(WorldState world, int schoolId, int polityId)
    {
        double num = 0.0;
        foreach (SchoolSupport support in world.SchoolSupports.Where((SchoolSupport s) => s.SchoolId == schoolId))
        {
            Settlement settlement = world.Settlements.FirstOrDefault((Settlement s) => s.Id == support.SettlementId && s.PolityId == polityId);
            if (settlement != null)
            {
                num += (double)settlement.Population * support.Value / 100.0;
            }
        }
        return num;
    }

    /// <summary>v1.12 7.7.5：每政权每 5 年一次聚落级「自治复核」。</summary>
    /// <remarks>
    /// 复核顺序：0) 语言委托（见 RunLanguageAdministration，每 5 年同窗口）；
    /// 1) 安抚：某聚落 PoliticalLoyalty &lt; 35、LanguageIdentity ≥ 60、AutonomyLevel &lt; 2 → 自治 +1，消耗正统性 5；
    /// 2) 整合：某聚落 PoliticalLoyalty &gt; 75 连续 ≥5 年、正统性 ≥ 60、未处于战争、AutonomyLevel &gt; 0 → 自治 -1（不得违反 10 年自治缓冲）；
    /// 3) 新征服/割让聚落按口径 B 设自治 2 级 + 10 年缓冲（在割让/吞并时设置，此处只保底）。
    /// </remarks>
    public void RunAutonomyReviews(WorldState world, int year)
    {
        if (world == null || !world.PoliticsEnabled)
        {
            return;
        }
        foreach (Polity polity in (from p in world.Polities
            where p.Status == PolityStatus.Active
            orderby p.Id
            select p).ToList())
        {
            if (year - polity.LastGovernanceReviewYear < 5)
            {
                continue;
            }
            // v1.12：复核单位为聚落。
            var members = world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id).ToList();
            if (members.Count == 0) { polity.LastGovernanceReviewYear = year; continue; }

            var request = new DecisionRequest
            {
                StageCode = "AUTONOMY_REVIEW",
                DecisionCode = "AUTONOMY",
                Year = year,
                ActorId = polity.Id,
                Threshold = 0.05,
                Candidates = new List<DecisionCandidate>()
            };
            // 1) 安抚：低忠诚 + 高语言认同 + 非直辖 + 非缓冲期
            foreach (var st in members)
            {
                if (st.AutonomyLevel < 2 && st.AutonomyBufferUntilYear <= year
                    && st.PoliticalLoyalty < 35.0 && st.LanguageIdentity >= 60.0
                    && st.Id != EffectiveCapitalId(world, polity))
                {
                    request.Candidates.Add(new DecisionCandidate
                    {
                        CandidateKey = "APPEASE|" + st.Id,
                        ActionCode = "APPEASE",
                        TargetId = st.Id,
                        Score = Math.Min(1.0, (35.0 - st.PoliticalLoyalty) / 35.0),
                        Class = DecisionClass.Open,
                        Legal = true
                    });
                }
            }
            // 2) 整合：高忠诚 + 正统性 ≥ 60 + 非战争 + 非条约语言自治保护
            if (request.Candidates.Count == 0)
            {
                foreach (var st in members)
                {
                    if (st.AutonomyLevel > 0 && st.AutonomyBufferUntilYear <= year
                        && st.HighLoyaltyYears >= 5 && polity.Legitimacy >= 60.0 && !polity.IsAtWar
                        && !TreatyMath.HasLanguageAutonomy(world, st.Id, year))
                    {
                        request.Candidates.Add(new DecisionCandidate
                        {
                            CandidateKey = "INTEGRATE|" + st.Id,
                            ActionCode = "INTEGRATE",
                            TargetId = st.Id,
                            Score = Math.Min(1.0, st.PoliticalLoyalty / 100.0),
                            Class = DecisionClass.Open,
                            Legal = true
                        });
                    }
                }
            }
            var outcome = _decisions.Decide(world, request);
            polity.LastGovernanceReviewYear = year;
            if (outcome.Chosen == null)
            {
                continue;
            }
            var target = members.FirstOrDefault(s => s.Id == outcome.Chosen.TargetId);
            if (target == null) continue;
            if (outcome.Chosen.ActionCode == "APPEASE")
            {
                target.AutonomyLevel = Math.Min(2, target.AutonomyLevel + 1);
                polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 5.0);
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "AUTONOMY_APPEASED",
                    Title = polity.Name + " 提升 " + target.Name + " 自治等级",
                    PolityId = polity.Id,
                    SettlementId = target.Id
                });
            }
            else if (outcome.Chosen.ActionCode == "INTEGRATE")
            {
                target.AutonomyLevel = Math.Max(0, target.AutonomyLevel - 1);
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "AUTONOMY_INTEGRATED",
                    Title = polity.Name + " 收紧 " + target.Name + " 自治",
                    PolityId = polity.Id,
                    SettlementId = target.Id
                });
            }
        }
    }

    public void UpdateRelationsAndFriction(WorldState world, int year)
    {
        if (world == null || !world.PoliticsEnabled)
        {
            return;
        }
        UpdatePeaceClauses(world, year);
        foreach (Route item in world.Routes.Where((Route r) => r.TensionUntilYear.HasValue && r.TensionUntilYear.Value < year))
        {
            item.Tension = 0.0;
            item.TensionUntilYear = null;
        }
        foreach (PolityRelation item2 in from r in world.PolityRelations
            orderby r.PolityAId, r.PolityBId
            select r)
        {
            if (!item2.TradeAgreement && !item2.CultureAgreement && !item2.Alliance)
            {
                if (item2.Value > 0.0)
                {
                    item2.Value = Math.Max(0.0, item2.Value - 1.0);
                }
                if (item2.Value < 0.0)
                {
                    item2.Value = Math.Min(0.0, item2.Value + 1.0);
                }
            }
            item2.LastUpdatedYear = year;
        }
        foreach (PolityRelation item3 in from r in world.PolityRelations
            orderby r.PolityAId, r.PolityBId
            select r)
        {
            int[] array = new int[2] { item3.PolityAId, item3.PolityBId };
            foreach (int hegemonId in array)
            {
                Polity polity = world.Polities.FirstOrDefault((Polity x) => x.Id == hegemonId && x.Status == PolityStatus.Active);
                if (polity != null)
                {
                    double num2 = ShareOfSettlements(world, hegemonId);
                    if (num2 > 0.3)
                    {
                        double num3 = ((num2 > 0.5) ? 4 : 2);
                        item3.Value = Math.Max(-100.0, item3.Value - num3);
                    }
                }
            }
        }
        foreach (CasusBelli item4 in from c in world.CasusBellis
            where c.Active && c.ExpiresYear.HasValue && c.ExpiresYear.Value < year
            orderby c.Id
            select c)
        {
            item4.Active = false;
        }
        foreach (Route route in world.Routes.OrderBy((Route r) => r.Id))
        {
            Settlement settlement = world.Settlements.FirstOrDefault((Settlement s) => s.Id == route.FromSettlementId);
            Settlement settlement2 = world.Settlements.FirstOrDefault((Settlement s) => s.Id == route.ToSettlementId);
            if (settlement != null && settlement2 != null && settlement.PolityId != settlement2.PolityId && PolitiesActive(world, settlement.PolityId, settlement2.PolityId) && !IsAtWar(world, settlement.PolityId, settlement2.PolityId))
            {
                double num4 = HashRng.Uniform01(world.Seed, year, "POL_BORDER", "route:" + route.Id, route.Id, 0);
                if (!(num4 >= _conf.BorderFrictionChance))
                {
                    PolityRelation relation = GetRelation(world, settlement.PolityId, settlement2.PolityId);
                    relation.Value = Math.Max(-100.0, relation.Value - _conf.BorderFrictionRelationPenalty);
                    AddCasus(world, settlement.PolityId, settlement2.PolityId, "BORDER_FRICTION", year, settlement.Id);
                    AddCasus(world, settlement2.PolityId, settlement.PolityId, "BORDER_FRICTION", year, settlement2.Id);
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "BORDER_FRICTION",
                        Title = "边境摩擦：" + settlement.Name + " 与 " + settlement2.Name + " 关系恶化",
                        Description = "边境摩擦使双方获得宣战理由",
                        SettlementId = settlement.Id
                    });
                }
            }
        }
        TryMistranslationDisputes(world, year);
        UpdateLanguageCasusBellis(world, year);
    }

    public void UpdateLanguageCasusBellis(WorldState world, int year)
    {
        if (world == null || !world.PoliticsEnabled)
        {
            return;
        }
        foreach (Settlement settlement in from s in world.Settlements
            where s.Status == SettlementStatus.Active
            orderby s.Id
            select s)
        {
            Polity ruler = world.Polities.FirstOrDefault((Polity p) => p.Id == settlement.PolityId && p.Status == PolityStatus.Active);
            if (ruler == null || settlement.CultureId == ruler.StateCultureId)
            {
                settlement.LanguageCasusYears = 0;
                continue;
            }
            Polity claimant = (from p in world.Polities
                where p.Status == PolityStatus.Active && p.Id != ruler.Id && p.StateCultureId == settlement.CultureId
                orderby GetRelation(world, ruler.Id, p.Id).Value descending, p.Id
                select p).FirstOrDefault();
            // v1.12：官学按聚落选择（OfficialSchool 以 TargetSettlementId 判定；无 TargetSettlementId 时视为全境正字法/官学）。
            bool flag = world.PolityLanguageActions.Any((PolityLanguageAction a) => a.State == PolityLanguageActionState.Active && a.PolityId == ruler.Id && (a.Type == PolityLanguageActionType.Orthography || (a.Type == PolityLanguageActionType.OfficialSchool && (!a.TargetSettlementId.HasValue || a.TargetSettlementId == settlement.Id)))) || world.SchoolActions.Any((SchoolAction a) => a.Type == SchoolActionType.TongWenLecture && (a.State == SchoolActionState.Active || a.State == SchoolActionState.Withdrawing) && world.Houses.Any((House h) => h.Id == a.HouseId && h.SettlementId == settlement.Id));
            if (claimant == null || settlement.LanguageIdentity < 60.0 || settlement.PoliticalLoyalty >= 40.0 || !flag || StandardFormsEqual(world, ruler, claimant))
            {
                settlement.LanguageCasusYears = 0;
                continue;
            }
            settlement.LanguageCasusYears++;
            if (settlement.LanguageCasusYears >= 2)
            {
                CasusBelli casusBelli = world.CasusBellis.FirstOrDefault((CasusBelli c) => c.Type == "LANGUAGE_CASUS_BELLI" && c.ClaimantPolityId == claimant.Id && c.TargetPolityId == ruler.Id && c.SettlementId == settlement.Id && c.Active);
                if (casusBelli != null)
                {
                    casusBelli.ExpiresYear = year + 1;
                    continue;
                }
                world.CasusBellis.Add(new CasusBelli
                {
                    Id = world.NextCasusBelliId++,
                    ClaimantPolityId = claimant.Id,
                    TargetPolityId = ruler.Id,
                    Type = "LANGUAGE_CASUS_BELLI",
                    SettlementId = settlement.Id,
                    CreatedYear = year,
                    ExpiresYear = year + 1,
                    Active = true
                });
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "LANGUAGE_CASUS_BELLI",
                    Title = claimant.Name + " 因 " + settlement.Name + " 的语言同化获得对 " + ruler.Name + " 的宣称",
                    Description = "文化圈 " + settlement.CultureId + "；语言认同 ≥60、政治忠诚 <40 连续 2 年",
                    PolityId = ruler.Id,
                    SettlementId = settlement.Id
                });
            }
        }
    }

    private static bool StandardFormsEqual(WorldState world, Polity a, Polity b)
    {
        foreach (WorldMeaning meaning in world.Meanings.Where((WorldMeaning m) => m.IsCore))
        {
            LexiconEntry lexiconEntry = world.Lexicon.FirstOrDefault((LexiconEntry e) => e.SettlementId == a.OfficialStandardSettlementId && e.MeaningId == meaning.Id);
            LexiconEntry lexiconEntry2 = world.Lexicon.FirstOrDefault((LexiconEntry e) => e.SettlementId == b.OfficialStandardSettlementId && e.MeaningId == meaning.Id);
            if (lexiconEntry == null || lexiconEntry2 == null || lexiconEntry.CurrentForm != lexiconEntry2.CurrentForm)
            {
                return false;
            }
        }
        return true;
    }

    private void TryMistranslationDisputes(WorldState world, int year)
    {
        LanguageModifiers modifiers = new LanguageModifiers();
        AddLanguageModifiers(world, modifiers);
        foreach (Route route in world.Routes.OrderBy((Route r) => r.Id))
        {
            Settlement settlement = world.Settlements.FirstOrDefault((Settlement s) => s.Id == route.FromSettlementId);
            Settlement settlement2 = world.Settlements.FirstOrDefault((Settlement s) => s.Id == route.ToSettlementId);
            if (settlement == null || settlement2 == null || IsAtWar(world, settlement.PolityId, settlement2.PolityId) || (settlement.PolityId != settlement2.PolityId && !PolitiesActive(world, settlement.PolityId, settlement2.PolityId)))
            {
                continue;
            }
            double num = LanguageMath.CEff(world, route, modifiers);
            if (num < 0.2 || Effective(world, settlement.Id, settlement2.Id) >= 45)
            {
                continue;
            }
            double num2 = HashRng.Uniform01(world.Seed, year, "MISTRANSLATION", "route:" + route.Id, route.Id, 0);
            if (!(num2 >= 0.04))
            {
                if (settlement.PolityId != settlement2.PolityId)
                {
                    PolityRelation relation = GetRelation(world, settlement.PolityId, settlement2.PolityId);
                    relation.Value = Math.Max(-100.0, relation.Value - 5.0);
                }
                if (!route.TensionUntilYear.HasValue || route.TensionUntilYear.Value < year)
                {
                    route.Tension = Math.Min(1.0, route.Tension + 0.15);
                }
                route.TensionUntilYear = year + 5;
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "MISTRANSLATION",
                    Title = "误译纠纷：" + settlement.Name + " 与 " + settlement2.Name + "（" + route.Id + " 号通路）",
                    Description = "关系 −5；通路摩擦 +0.15，持续 5 年",
                    SettlementId = settlement.Id
                });
            }
        }
    }

    private int Effective(WorldState world, int a, int b)
    {
        if (a == b)
        {
            return 100;
        }
        int formIntelligibility = _language.GetFormIntelligibility(world, a, b);
        return Math.Min(100, formIntelligibility + (int)Math.Round(_actions.EffectiveIntelligibilityBonus(world, a, b)));
    }

    public void RunDiplomacy(WorldState world, int year)
    {
        if (world == null || !world.PoliticsEnabled)
        {
            return;
        }
        foreach (Polity item in from p in world.Polities
            where p.Status == PolityStatus.Active
            orderby p.Id
            select p)
        {
            if (year % Math.Max(1, _conf.DiplomacyIntervalYears) != 0 || year - item.LastDiplomacyYear < _conf.DiplomacyIntervalYears)
            {
                continue;
            }
            if (item.OverlordPolityId.HasValue)
            {
                TryVassalIndependence(world, item, year);
                continue;
            }
            DecisionRequest request = BuildDiplomacyRequest(world, item, year);
            DecisionOutcome decisionOutcome = _decisions.Decide(world, request);
            if (decisionOutcome.Chosen != null)
            {
                ExecuteDiplomacy(world, item, decisionOutcome.Chosen, year);
                item.LastDiplomacyYear = year;
            }
        }
    }

    private void TryVassalIndependence(WorldState world, Polity vassal, int year)
    {
        Polity polity = world.Polities.FirstOrDefault((Polity p) => p.Id == vassal.OverlordPolityId.Value && p.Status == PolityStatus.Active);
        if (polity == null || polity.Id == vassal.Id || vassal.WarExhaustion >= 30 || vassal.Legitimacy < 40.0 || HasTruce(world, vassal.Id, polity.Id, year))
        {
            return;
        }
        double num = EstimateWarRatio(world, vassal, polity, year);
        double num2 = (IsMartial(world, vassal) ? Math.Max(0.9, _conf.IndepWarMinRatio - 0.05) : _conf.IndepWarMinRatio);
        if (!(num < num2) && (polity.WarExhaustion >= 40 || polity.Legitimacy < 50.0 || vassal.ProtectionBroken))
        {
            double score = Clamp01(0.35 + 0.15 * Math.Min(2.0, num) / 2.0 + (vassal.ProtectionBroken ? 0.2 : 0.0) + ((polity.Legitimacy < 35.0) ? 0.15 : 0.0) + 0.1 * Clamp01((double)polity.WarExhaustion / 100.0));
            DecisionRequest request = new DecisionRequest
            {
                StageCode = "INDEPENDENCE",
                DecisionCode = "WAR:" + polity.Id,
                Year = year,
                ActorId = vassal.Id,
                Threshold = 0.05,
                Candidates = new List<DecisionCandidate>
                {
                    new DecisionCandidate
                    {
                        CandidateKey = "INDEPENDENCE|" + polity.Id,
                        ActionCode = "WAR",
                        TargetId = polity.Id,
                        Score = score,
                        Class = DecisionClass.High,
                        Legal = true
                    }
                }
            };
            DecisionOutcome decisionOutcome = _decisions.Decide(world, request);
            vassal.LastDiplomacyYear = year;
            if (decisionOutcome.Chosen != null)
            {
                DeclareWar(world, vassal, polity, year, "INDEPENDENCE", independenceWar: true);
            }
        }
    }

    private DecisionRequest BuildDiplomacyRequest(WorldState world, Polity polity, int year)
    {
        DecisionRequest decisionRequest = new DecisionRequest
        {
            StageCode = "DIPLOMACY",
            DecisionCode = "WINDOW",
            Year = year,
            ActorId = polity.Id,
            Threshold = 0.05,
            Candidates = new List<DecisionCandidate>()
        };
        if (IsAtWar(world, polity.Id, 0))
        {
            return decisionRequest;
        }
        foreach (Polity item in from p in world.Polities
            where p.Status == PolityStatus.Active && p.Id != polity.Id && !p.OverlordPolityId.HasValue
            orderby p.Id
            select p)
        {
            PolityRelation relation = GetRelation(world, polity.Id, item.Id);
            int num = ((polity.Id >= item.Id) ? 1 : (-1));
            if (!item.IsAtWar && !IsAtWar(world, polity.Id, item.Id) && !HasTruce(world, polity.Id, item.Id, year) && !relation.Alliance && !IsAtWar(world, polity.Id, item.Id) && (relation.Value >= 50.0 || IsCommonThreatAlly(world, polity, item)))
            {
                decisionRequest.Candidates.Add(Candidate("ALLY|" + item.Id, polity.Id, item.Id, "ALLY", 0.6, DecisionClass.Mid));
            }
        }
        if (decisionRequest.Candidates.Count > 0)
        {
            return decisionRequest;
        }
        foreach (Polity other in from p in world.Polities
            where p.Status == PolityStatus.Active && p.Id != polity.Id && p.OverlordPolityId != polity.Id
            orderby p.Id
            select p)
        {
            if (IsAtWar(world, polity.Id, other.Id) || HasTruceCovering(world, polity.Id, other.Id, year))
            {
                continue;
            }
            PolityRelation relation2 = GetRelation(world, polity.Id, other.Id);
            if (relation2.Alliance)
            {
                continue;
            }
            bool flag = world.CasusBellis.Any((CasusBelli c) => c.Active && c.ClaimantPolityId == polity.Id && c.TargetPolityId == other.Id);
            bool flag2 = AreAdjacent(world, polity.Id, other.Id);
            if ((!flag && (!flag2 || !(relation2.Value <= -20.0))) || polity.Legitimacy < 40.0 || polity.WarExhaustion >= 30)
            {
                continue;
            }
            double num2 = EstimateWarRatio(world, polity, other, year);
            double num3 = (IsMartial(world, polity) ? 0.95 : 1.05);
            if (!(num2 < num3))
            {
                double num4 = ComputeWarEv(world, polity, other, year, num2);
                if (!(num4 <= 0.0))
                {
                    double score = Math.Min(1.0, 0.35 + 0.1 * Math.Min(2.0, num2) / 2.0 + (flag ? 0.25 : 0.0) + 0.15 * Math.Max(0.0, Math.Min(1.0, num4)));
                    decisionRequest.Candidates.Add(Candidate("WAR|" + other.Id, polity.Id, other.Id, "WAR", score, DecisionClass.High));
                }
            }
        }
        if (decisionRequest.Candidates.Count > 0)
        {
            return decisionRequest;
        }
        foreach (Polity item2 in from p in world.Polities
            where p.Status == PolityStatus.Active && p.Id != polity.Id && !p.OverlordPolityId.HasValue
            orderby p.Id
            select p)
        {
            if (!IsAtWar(world, polity.Id, item2.Id) && !HasTruce(world, polity.Id, item2.Id, year) && AreAdjacent(world, polity.Id, item2.Id))
            {
                PolityRelation relation3 = GetRelation(world, polity.Id, item2.Id);
                double num5 = (HasTrait(world, polity, CultureTraitCode.Mercantile) ? (-10) : 0);
                if (!relation3.TradeAgreement && relation3.Value >= num5)
                {
                    decisionRequest.Candidates.Add(Candidate("TRADE|" + item2.Id, polity.Id, item2.Id, "TRADE", 0.3, DecisionClass.Open));
                }
                if (!relation3.CultureAgreement && relation3.Value >= 30.0)
                {
                    decisionRequest.Candidates.Add(Candidate("CULTURE|" + item2.Id, polity.Id, item2.Id, "CULTURE", 0.35, DecisionClass.Open));
                }
            }
        }
        return decisionRequest;
    }

    private DecisionCandidate Candidate(string key, int actorId, int targetId, string action, double score, DecisionClass cls)
    {
        return new DecisionCandidate
        {
            CandidateKey = key,
            ActionCode = action,
            TargetId = targetId,
            Score = score,
            Class = cls,
            Legal = true
        };
    }

    private void ExecuteDiplomacy(WorldState world, Polity actor, DecisionCandidate chosen, int year)
    {
        Polity other = world.Polities.FirstOrDefault((Polity p) => p.Id == chosen.TargetId);
        if (other == null)
        {
            return;
        }
        if (chosen.ActionCode == "WAR")
        {
            string text = (from c in world.CasusBellis
                where c.Active && c.ClaimantPolityId == actor.Id && c.TargetPolityId == other.Id
                orderby c.CreatedYear descending, c.Id
                select c.Type).FirstOrDefault();
            if (string.IsNullOrEmpty(text))
            {
                text = "HOSTILE_RELATION";
            }
            DeclareWar(world, actor, other, year, text);
            return;
        }
        PolityRelation relation = GetRelation(world, actor.Id, other.Id);
        if (chosen.ActionCode == "ALLY")
        {
            relation.Alliance = true;
            MakeTreaty(world, actor.Id, other.Id, TreatyType.Alliance, year, "DIPLOMACY");
            AddDiplomacyEvent(world, year, "ALLIANCE", actor, other);
        }
        else if (chosen.ActionCode == "TRADE")
        {
            relation.TradeAgreement = true;
            MakeTreaty(world, actor.Id, other.Id, TreatyType.Trade, year, "DIPLOMACY");
            AddDiplomacyEvent(world, year, "TRADE", actor, other);
        }
        else if (chosen.ActionCode == "CULTURE")
        {
            relation.CultureAgreement = true;
            MakeTreaty(world, actor.Id, other.Id, TreatyType.Culture, year, "DIPLOMACY");
            AddDiplomacyEvent(world, year, "CULTURE_PACT", actor, other);
        }
    }

    private void MakeTreaty(WorldState world, int a, int b, TreatyType type, int year, string source)
    {
        world.Treaties.Add(new Treaty
        {
            Id = world.NextTreatyId++,
            Type = type,
            PolityAId = Math.Min(a, b),
            PolityBId = Math.Max(a, b),
            StartYear = year,
            EndYear = 9999,
            Active = true,
            Source = source
        });
    }

    private void AddDiplomacyEvent(WorldState world, int year, string type, Polity a, Polity b)
    {
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = type,
            Title = a.Name + " 与 " + b.Name + " 缔结" + type,
            Description = type,
            PolityId = a.Id
        });
    }

    public void DeclareWar(WorldState world, Polity attacker, Polity defender, int year, string casus, bool independenceWar = false)
    {
        if (IsAtWar(world, attacker.Id, defender.Id))
        {
            return;
        }
        bool flag = independenceWar || casus == "INDEPENDENCE";
        if ((!flag && attacker.OverlordPolityId.HasValue) || (!flag && defender.OverlordPolityId == attacker.Id) || (flag && defender.Id != attacker.OverlordPolityId) || HasTruceCovering(world, attacker.Id, defender.Id, year))
        {
            return;
        }
        War war = new War
        {
            Id = world.NextWarId++,
            AttackerLeaderId = attacker.Id,
            DefenderLeaderId = defender.Id,
            StartYear = year,
            State = WarState.Active,
            WarScore = 0.0,
            InitiativeSide = "Attacker",
            CasusBelli = casus
        };
        world.Wars.Add(war);
        world.WarParticipants.Add(new WarParticipant
        {
            WarId = war.Id,
            PolityId = attacker.Id,
            Side = "Attacker",
            JoinedYear = year,
            Active = true
        });
        world.WarParticipants.Add(new WarParticipant
        {
            WarId = war.Id,
            PolityId = defender.Id,
            Side = "Defender",
            JoinedYear = year,
            Active = true
        });
        attacker.IsAtWar = true;
        defender.IsAtWar = true;
        attacker.Legitimacy = Math.Max(0.0, attacker.Legitimacy - _conf.WarLegitimacyCost);
        if (!flag)
        {
            foreach (Polity item in VassalsOf(world, attacker.Id))
            {
                AddWarParticipant(world, war, item.Id, "Attacker", year, "VASSAL_JOINED");
            }
        }
        foreach (Polity item2 in VassalsOf(world, defender.Id))
        {
            AddWarParticipant(world, war, item2.Id, "Defender", year, "VASSAL_JOINED");
        }
        if (!flag && defender.OverlordPolityId.HasValue && defender.OverlordPolityId.Value != attacker.Id)
        {
            DecideOverlordAid(world, war, attacker, defender, year);
        }
        foreach (PolityRelation item3 in from r in world.PolityRelations
            where r.Alliance && (r.PolityAId == defender.Id || r.PolityBId == defender.Id)
            orderby r.PolityAId
            select r)
        {
            int allyId = ((item3.PolityAId == defender.Id) ? item3.PolityBId : item3.PolityAId);
            if (allyId == attacker.Id)
            {
                continue;
            }
            Polity ally = world.Polities.FirstOrDefault((Polity p) => p.Id == allyId && p.Status == PolityStatus.Active);
            if (ally != null && !GetRelation(world, attacker.Id, ally.Id).Alliance)
            {
                if (HasTruce(world, attacker.Id, ally.Id, year) || ally.WarExhaustion >= 70)
                {
                    item3.Alliance = false;
                    PolityRelation relation = GetRelation(world, defender.Id, ally.Id);
                    relation.Value = Math.Max(-100.0, relation.Value - 20.0);
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "ALLIANCE_BROKEN",
                        Title = ally.Name + " 拒绝支援 " + defender.Name,
                        Description = "同盟破裂，关系 −20",
                        PolityId = ally.Id
                    });
                }
                else if (!world.WarParticipants.Any((WarParticipant p) => p.WarId == war.Id && p.PolityId == ally.Id))
                {
                    world.WarParticipants.Add(new WarParticipant
                    {
                        WarId = war.Id,
                        PolityId = ally.Id,
                        Side = "Defender",
                        JoinedYear = year,
                        Active = true
                    });
                    ally.IsAtWar = true;
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "ALLY_JOINED",
                        Title = ally.Name + " 作为盟友加入 " + defender.Name + " 的防御战",
                        PolityId = ally.Id
                    });
                }
            }
        }
        PolityRelation relation2 = GetRelation(world, attacker.Id, defender.Id);
        relation2.TradeAgreement = false;
        relation2.CultureAgreement = false;
        relation2.Alliance = false;
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "WAR_DECLARED",
            Title = attacker.Name + " 向 " + defender.Name + " 宣战（" + casus + "）",
            Description = "战争分数从 0 开始",
            PolityId = attacker.Id
        });
    }

    private void DecideOverlordAid(WorldState world, War war, Polity attacker, Polity vassal, int year)
    {
        Polity overlord = world.Polities.FirstOrDefault((Polity p) => p.Id == vassal.OverlordPolityId.Value && p.Status == PolityStatus.Active);
        if (overlord == null || overlord.Id == attacker.Id || overlord.Id == vassal.Id || world.WarParticipants.Any((WarParticipant p) => p.WarId == war.Id && p.PolityId == overlord.Id))
        {
            return;
        }
        bool flag = overlord.WarExhaustion >= _conf.OverlordAidExhaustionCap;
        bool flag2 = HasTruce(world, overlord.Id, attacker.Id, year);
        if (flag | flag2)
        {
            AbandonVassal(world, overlord, vassal, year, flag ? "宗主疲惫不堪" : "受停战约束");
            return;
        }
        double value = GetRelation(world, overlord.Id, vassal.Id).Value;
        int num = Math.Max(1, world.Settlements.Count(p => p.PolityId == overlord.Id && p.Status == SettlementStatus.Active));
        int num2 = world.Settlements.Count(p => p.PolityId == vassal.Id && p.Status == SettlementStatus.Active);
        int num3 = Enumerable.Count(world.Wars, (War w) => w.State == WarState.Active && world.WarParticipants.Any((WarParticipant p) => p.WarId == w.Id && p.Active && p.PolityId == overlord.Id));
        double score = Clamp01(0.2 + 0.25 * Clamp01((value + 100.0) / 200.0) + ((overlord.StateCultureId == vassal.StateCultureId) ? 0.15 : 0.0) + 0.2 * (1.0 - (double)overlord.WarExhaustion / 100.0) + 0.1 * Clamp01((double)num2 / (double)num));
        double score2 = Clamp01(0.4 + 0.2 * ((double)overlord.WarExhaustion / 100.0) + 0.15 * Clamp01((double)num3 / 2.0) + ((value < 0.0) ? 0.15 : 0.0) + 0.1 * (1.0 - Clamp01((double)num2 / (double)num)));
        DecisionOutcome decisionOutcome = _decisions.Decide(world, new DecisionRequest
        {
            StageCode = "OVERLORD_AID",
            DecisionCode = "AID:" + war.Id,
            Year = year,
            ActorId = overlord.Id,
            Threshold = 0.05,
            Candidates = new List<DecisionCandidate>
            {
                new DecisionCandidate
                {
                    CandidateKey = "JOIN",
                    ActionCode = "JOIN",
                    TargetId = vassal.Id,
                    Score = score,
                    Class = DecisionClass.High,
                    Legal = true
                },
                new DecisionCandidate
                {
                    CandidateKey = "ABSTAIN",
                    ActionCode = "ABSTAIN",
                    TargetId = vassal.Id,
                    Score = score2,
                    Class = DecisionClass.High,
                    Legal = true
                }
            }
        });
        if (decisionOutcome.Chosen != null && decisionOutcome.Chosen.ActionCode == "JOIN")
        {
            AddWarParticipant(world, war, overlord.Id, "Defender", year, "OVERLORD_JOINED");
        }
        else
        {
            AbandonVassal(world, overlord, vassal, year, "宗主拒绝援助");
        }
    }

    private void AbandonVassal(WorldState world, Polity overlord, Polity vassal, int year, string reason)
    {
        vassal.ProtectionBroken = true;
        PolityRelation relation = GetRelation(world, overlord.Id, vassal.Id);
        relation.Value = Math.Max(-100.0, relation.Value - 20.0);
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "OVERLORD_ABANDONED",
            Title = overlord.Name + " 未援助附庸 " + vassal.Name + "（" + reason + "）",
            Description = "附庸关系 −20；ProtectionBroken 置位，可触发无血独立与独立战争评估",
            PolityId = overlord.Id
        });
    }

    private bool HasTruceCovering(WorldState world, int a, int b, int year)
    {
        if (HasTruce(world, a, b, year))
        {
            return true;
        }
        Polity polity = world.Polities.FirstOrDefault((Polity p) => p.Id == b);
        return polity != null && polity.OverlordPolityId.HasValue && HasTruce(world, a, polity.OverlordPolityId.Value, year);
    }

    private List<Polity> VassalsOf(WorldState world, int overlordId)
    {
        return (from p in world.Polities
            where p.Status == PolityStatus.Active && p.OverlordPolityId == overlordId && p.Id != overlordId
            orderby p.Id
            select p).ToList();
    }

    private void AddWarParticipant(WorldState world, War war, int polityId, string side, int year, string eventType)
    {
        if (!world.WarParticipants.Any((WarParticipant p) => p.WarId == war.Id && p.PolityId == polityId))
        {
            Polity polity = world.Polities.FirstOrDefault((Polity p) => p.Id == polityId && p.Status == PolityStatus.Active);
            if (polity != null)
            {
                world.WarParticipants.Add(new WarParticipant
                {
                    WarId = war.Id,
                    PolityId = polityId,
                    Side = side,
                    JoinedYear = year,
                    Active = true
                });
                polity.IsAtWar = true;
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = eventType,
                    Title = polity.Name + ((eventType == "OVERLORD_JOINED") ? " 作为宗主加入保卫附庸的战争" : " 作为附庸随宗主参战"),
                    Description = "战争 #" + war.Id + "，阵营 " + side,
                    PolityId = polityId
                });
            }
        }
    }

    /// <summary>v1.12 7.5.3：每年战争流程（目标聚落级）。</summary>
    private void RunWarYear(WorldState world, War war, int year)
    {
        Polity attacker = world.Polities.FirstOrDefault(p => p.Id == war.AttackerLeaderId);
        Polity defender = world.Polities.FirstOrDefault(p => p.Id == war.DefenderLeaderId);
        if (attacker == null || defender == null || attacker.Status != PolityStatus.Active || defender.Status != PolityStatus.Active)
        {
            EndWar(world, war, year, WarState.EndedByCollapse);
            return;
        }
        string side = war.InitiativeSide == "Defender" ? "Defender" : "Attacker";
        string otherSide = side == "Attacker" ? "Defender" : "Attacker";
        Polity leader = side == "Attacker" ? attacker : defender;
        Polity otherLeader = side == "Attacker" ? defender : attacker;
        List<int> active = SideParticipants(world, war.Id, side);
        List<int> others = SideParticipants(world, war.Id, otherSide);
        if (active.Count == 0 || others.Count == 0)
        {
            ForceSettle(world, war, year, attacker, defender);
            return;
        }
        // 目标聚落：对方阵营控制、未被己方阵营占用/占用未被己方控制、且己方阵营可达（占领聚落可作推进跳板）。
        List<Settlement> targets = world.Settlements.Where(x => x.Status == SettlementStatus.Active
                && others.Contains(x.PolityId)
                && (!x.OccupiedByPolityId.HasValue || !active.Contains(x.OccupiedByPolityId.Value))
                && CanReachSettlementFromSide(world, active, x))
            .OrderBy(x => x.Id).ToList();
        if (targets.Count == 0)
        {
            ForceSettle(world, war, year, attacker, defender);
            return;
        }
        double avgPop = AverageSettlementPopulation(world);
        List<DecisionCandidate> candidates = new List<DecisionCandidate>();
        foreach (Settlement s in targets)
        {
            double defVal = DefenseOfSettlement(world, s);
            double score = 0.3 * (1.0 - Math.Min(1.0, defVal))
                + 0.2 * (1.0 - s.PoliticalLoyalty / 100.0)
                + 0.2 * Math.Min(1.0, s.Population / Math.Max(1.0, 2.0 * avgPop))
                + 0.2 * (s.Id == EffectiveCapitalId(world, otherLeader) ? 1.0 : 0.0)
                + 0.1 * RouteTForSide(world, active, s);
            candidates.Add(new DecisionCandidate
            {
                CandidateKey = "WAR_TARGET|" + s.Id,
                ActionCode = "SETTLEMENT",
                TargetId = s.Id,
                Score = Math.Max(0.0, Math.Min(1.0, score)),
                Class = DecisionClass.Mid,
                Legal = true
            });
        }
        DecisionOutcome targetOutcome = _decisions.Decide(world, new DecisionRequest
        {
            StageCode = "WAR_TARGET",
            DecisionCode = "WAR:" + war.Id,
            Year = year,
            ActorId = leader.Id,
            Threshold = 0.05,
            Candidates = candidates
        });
        if (targetOutcome.Chosen == null)
        {
            ForceSettle(world, war, year, attacker, defender);
            return;
        }
        Settlement target = targets.FirstOrDefault(s => s.Id == targetOutcome.Chosen.TargetId);
        if (target == null)
        {
            ForceSettle(world, war, year, attacker, defender);
            return;
        }
        double sideStrength = SideStrength(world, war.Id, side);
        double otherStrength = SideStrength(world, war.Id, otherSide);
        double routeT = RouteTForSide(world, active, target);
        double leaderLegit = 0.8 + 0.4 * leader.Legitimacy / 100.0;
        double otherLegit = 0.8 + 0.4 * otherLeader.Legitimacy / 100.0;
        double leaderExh = 1.0 - Math.Min(100.0, SideAvgExhaustion(world, war.Id, side)) / 200.0;
        double otherExh = 1.0 - Math.Min(100.0, SideAvgExhaustion(world, war.Id, otherSide)) / 200.0;
        double rndAttack = 0.85 + 0.3 * HashRng.Uniform01(world.Seed, year, "WAR_BATTLE", "attack:" + war.Id + ":" + side, leader.Id, 0);
        double rndDefend = 0.85 + 0.3 * HashRng.Uniform01(world.Seed, year, "WAR_BATTLE", "defend:" + war.Id + ":" + otherSide, otherLeader.Id, 0);
        double defBonus = DefenseOfSettlement(world, target)
            + (target.Id == EffectiveCapitalId(world, otherLeader) ? _conf.CapitalDefenseBonus : 0.0);
        double attack = sideStrength * (0.4 + 0.6 * routeT) * leaderLegit * rndAttack * leaderExh;
        double defense = otherStrength * (1.0 + defBonus) * otherLegit * rndDefend * otherExh;
        double margin = Math.Abs(attack - defense) / Math.Max(1.0, Math.Max(attack, defense));
        double delta = Math.Max(4.0, Math.Min(12.0, Math.Round(20.0 * margin)));
        bool attackWins = attack > defense;
        bool initiativeWins = attackWins == (side == "Attacker");
        war.WarScore = Math.Max(-100.0, Math.Min(100.0, war.WarScore + (initiativeWins ? delta : -delta)));
        war.InitiativeSide = initiativeWins ? "Attacker" : "Defender";
        war.LastBattleYear = year;
        // 战损：胜方 5–10%，败方 10–20% 的投入兵力；等量扣人口（按各参战方未占领聚落人口比例分摊）。
        double winCasRate = 0.05 + 0.05 * HashRng.Uniform01(world.Seed, year, "WAR_CAS", "win:" + war.Id, war.Id, 0);
        double loseCasRate = 0.10 + 0.10 * HashRng.Uniform01(world.Seed, year, "WAR_CAS", "lose:" + war.Id, war.Id, 0);
        int winCas = (int)Math.Floor((attackWins ? sideStrength : otherStrength) * winCasRate);
        int loseCas = (int)Math.Floor((attackWins ? otherStrength : sideStrength) * loseCasRate);
        if (attackWins)
        {
            PopulationService.ApplyCasualties(world, active, winCas);
            PopulationService.ApplyCasualties(world, others, loseCas);
        }
        else
        {
            PopulationService.ApplyCasualties(world, others, winCas);
            PopulationService.ApplyCasualties(world, active, loseCas);
        }
        // 占领判定（目标聚落）
        if (attackWins && margin >= _conf.OccupationThreshold)
        {
            if (target.OccupiedByPolityId.HasValue && others.Contains(target.OccupiedByPolityId.Value))
            {
                if (active.Contains(target.PolityId))
                {
                    target.OccupiedByPolityId = null;
                    target.OccupiedSinceYear = null;
                }
                else
                {
                    target.OccupiedByPolityId = leader.Id;
                    target.OccupiedSinceYear = year;
                }
            }
            else if (!target.OccupiedByPolityId.HasValue || !active.Contains(target.OccupiedByPolityId.Value))
            {
                target.OccupiedByPolityId = leader.Id;
                target.OccupiedSinceYear = year;
                target.PoliticalLoyalty = Math.Min(target.PoliticalLoyalty, 20.0);
            }
            foreach (var p in world.Polities.Where(x => x.Status == PolityStatus.Active).OrderBy(x => x.Id).ToList())
                UpdateTemporaryCapital(world, p, year);
        }
        PopulationService.MoveRefugeeFromSettlement(world, year, target);
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "WAR_BATTLE",
            Title = leader.Name + (attackWins ? " 战胜 " : " 战败于 ") + otherLeader.Name + "，战争分数 " + war.WarScore.ToString("F0"),
            Description = "主动方 " + side + "；目标聚落 #" + target.Id + "（" + target.Name + "），胜差 " + margin.ToString("P0"),
            PolityId = leader.Id,
            SettlementId = target.Id
        });
        // 崩溃检查：首府沦陷 + 战争分数 ≤ −70
        foreach (int pid2 in others)
        {
            Polity p = world.Polities.FirstOrDefault(x => x.Id == pid2 && x.Status == PolityStatus.Active);
            if (p != null)
            {
                bool capitalLost = CapitalOccupiedByEnemy(world, p, active);
                double sideScore = p.Id == war.AttackerLeaderId ? war.WarScore : -war.WarScore;
                if (capitalLost && sideScore <= -70.0) CollapsePolity(world, p, year, "首都沦陷且战败");
            }
        }
        foreach (int pid3 in active)
        {
            Polity p = world.Polities.FirstOrDefault(x => x.Id == pid3 && x.Status == PolityStatus.Active);
            if (p != null)
            {
                bool capitalLost = CapitalOccupiedByEnemy(world, p, others);
                double sideScore = p.Id == war.AttackerLeaderId ? war.WarScore : -war.WarScore;
                if (capitalLost && sideScore <= -70.0) CollapsePolity(world, p, year, "首都沦陷且战败");
            }
        }
        CheckPeace(world, war, year, attacker, defender);
    }

    private bool CapitalOccupiedByEnemy(WorldState world, Polity polity, List<int> enemySide)
    {
        // v1.12：首府沦陷按实际行政治所（临时首都有效时看临时首都；战争条款另按原都，见 IsCapitalOccupiedBySide）。
        Settlement capital = world.Settlements.FirstOrDefault((Settlement s) => s.Id == EffectiveCapitalId(world, polity));
        if (capital == null)
        {
            return true;
        }
        return capital.OccupiedByPolityId.HasValue && enemySide.Contains(capital.OccupiedByPolityId.Value);
    }

    private void RelocateCapitalIfLost(WorldState world, Polity polity, int year)
    {
        Settlement oldCapital = world.Settlements.FirstOrDefault((Settlement s) => s.Id == polity.CapitalSettlementId);
        if (oldCapital != null && oldCapital.PolityId == polity.Id && IsSeatControlled(world, oldCapital, polity.Id))
        {
            polity.CapitalLostYears = 0;
            return;
        }
        // v1.12：法理首都失陷/被割让时的正式迁都：优先接任有效临时首都，否则选评分最高的可控聚落。
        List<Settlement> source = world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active
                && s.Id != polity.CapitalSettlementId && IsSeatControlled(world, s, polity.Id)).ToList();
        if (source.Count == 0)
        {
            polity.TemporaryCapitalSettlementId = null;
            return;
        }
        Settlement best = null;
        if (polity.TemporaryCapitalSettlementId.HasValue)
            best = source.FirstOrDefault(s => s.Id == polity.TemporaryCapitalSettlementId.Value);
        if (best == null)
            best = source.OrderByDescending(CapitalScore).ThenBy(s => s.Id).First();
        Settlement previous = oldCapital;
        polity.CapitalSettlementId = best.Id;
        polity.TemporaryCapitalSettlementId = null;
        polity.OfficialStandardSettlementId = best.Id;
        polity.CapitalLostYears = 0;
        // 新首府成为直辖（自治 0 级）；原首府若仍在己方且为直辖，恢复普通 1 级。
        best.AutonomyLevel = Math.Min(best.AutonomyLevel, 1);
        if (previous != null && previous.PolityId == polity.Id && previous.AutonomyLevel == 0 && previous.Id != best.Id)
            previous.AutonomyLevel = 1;
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "CAPITAL_RELOCATED",
            Title = polity.Name + " 迁都至 " + best.Name,
            PolityId = polity.Id,
            SettlementId = best.Id
        });
    }

    public void CheckPeace(WorldState world, War war, int year, Polity attacker, Polity defender)
    {
        double warScore = war.WarScore;
        int warExhaustion = attacker.WarExhaustion;
        int warExhaustion2 = defender.WarExhaustion;
        if (warExhaustion >= _conf.StandoffExhaustion && warExhaustion2 >= _conf.StandoffExhaustion && Math.Abs(warScore) <= _conf.StandoffWarScore)
        {
            EndWar(world, war, year, WarState.EndedByPeace);
            return;
        }
        bool flag = warScore <= 0.0 - _conf.SueScoreLine || warExhaustion >= _conf.SueExhaustion;
        bool flag2 = 0.0 - warScore <= 0.0 - _conf.SueScoreLine || warExhaustion2 >= _conf.SueExhaustion;
        if (flag || flag2)
        {
            Polity polity;
            Polity polity2;
            double num;
            if (warScore >= 0.0)
            {
                polity = attacker;
                polity2 = defender;
                num = warScore;
            }
            else
            {
                polity = defender;
                polity2 = attacker;
                num = 0.0 - warScore;
            }
            bool flag3 = IsCapitalOccupiedBySide(world, war, polity2, polity.Id);
            bool flag4 = (num >= 75.0) & flag3;
            if (polity.WarExhaustion >= _conf.PressExhaustionLimit || flag4 || !ChoosePress(world, war, year, polity, polity2, num, flag3))
            {
                ApplyTerms(world, war, year, polity, polity2, num, flag3);
            }
        }
    }

    private void ForceSettle(WorldState world, War war, int year, Polity attacker, Polity defender)
    {
        double warScore = war.WarScore;
        Polity polity;
        Polity polity2;
        double s;
        if (warScore >= 0.0)
        {
            polity = attacker;
            polity2 = defender;
            s = warScore;
        }
        else
        {
            polity = defender;
            polity2 = attacker;
            s = 0.0 - warScore;
        }
        bool capitalOccupied = IsCapitalOccupiedBySide(world, war, polity2, polity.Id);
        List<int> leaderSide = SideOfLeader(world, war, polity.Id);
        string side = ((war.AttackerLeaderId == polity2.Id) ? "Attacker" : "Defender");
        List<int> trailerIds = SideParticipants(world, war.Id, side);
        List<Settlement> trailerSettlements = world.Settlements.Where(x => x.Status == SettlementStatus.Active && trailerIds.Contains(x.PolityId)).ToList();
        if (trailerSettlements.Count > 0 && trailerSettlements.All(x => x.OccupiedByPolityId.HasValue && leaderSide.Contains(x.OccupiedByPolityId.Value)))
        {
            s = 100.0;
            capitalOccupied = true;
        }
        ApplyTerms(world, war, year, polity, polity2, s, capitalOccupied);
    }

    private static double SettlementTierValue(double s)
    {
        if (s < 30.0)
        {
            return 0.10;
        }
        if (s < 55.0)
        {
            return 0.45;
        }
        if (s < 75.0)
        {
            return 0.70;
        }
        return 1.00;
    }

    private static double NextSettlementTierValue(double s)
    {
        if (s < 30.0)
        {
            return 0.45;
        }
        if (s < 55.0)
        {
            return 0.70;
        }
        return 1.00;
    }

    private bool ChoosePress(WorldState world, War war, int year, Polity leader, Polity trailer, double sW, bool capitalOccupied)
    {
        double val = 0.3 + 0.7 * SettlementTierValue(sW);
        double num = EstimateWarRatio(world, leader, trailer, year);
        double val2 = Clamp01(0.3 + 0.25 * (double)(capitalOccupied ? 1 : 0) + 0.25 * Math.Min(1.0, Math.Max(0.0, num - 1.0)) + 0.2 * (1.0 - (double)leader.WarExhaustion / 100.0));
        val2 = Math.Max(0.1, Math.Min(1.0, val2));
        double val3 = 0.3 + 0.7 * NextSettlementTierValue(sW) * val2;
        DecisionOutcome decisionOutcome = _decisions.Decide(world, new DecisionRequest
        {
            StageCode = "PEACE_SETTLE",
            DecisionCode = "SETTLE:" + war.Id,
            Year = year,
            ActorId = leader.Id,
            Threshold = 0.05,
            Candidates = new List<DecisionCandidate>
            {
                new DecisionCandidate
                {
                    CandidateKey = "ACCEPT",
                    ActionCode = "ACCEPT",
                    TargetId = trailer.Id,
                    Score = Math.Min(1.0, val),
                    Class = DecisionClass.High,
                    Legal = true
                },
                new DecisionCandidate
                {
                    CandidateKey = "PRESS",
                    ActionCode = "PRESS",
                    TargetId = trailer.Id,
                    Score = Math.Min(1.0, val3),
                    Class = DecisionClass.High,
                    Legal = true
                }
            }
        });
        return decisionOutcome.Chosen != null && decisionOutcome.Chosen.ActionCode == "PRESS";
    }

    private bool IsCapitalOccupiedBySide(WorldState world, War war, Polity loser, int leaderId)
    {
        // v1.12：战争条款“控制首都”按法理原都（CapitalSettlementId）判定，临时首都（TemporaryCapitalSettlementId）不计。
        if (loser.CapitalSettlementId <= 0)
        {
            return false;
        }
        Settlement capital = world.Settlements.FirstOrDefault((Settlement s) => s.Id == loser.CapitalSettlementId);
        if (capital == null)
        {
            return false;
        }
        // v1.12：占领在聚落级。
        if (!capital.OccupiedByPolityId.HasValue) return false;
        if (capital.OccupiedByPolityId.Value == leaderId) return true;
        string side = ((war.AttackerLeaderId == leaderId) ? "Attacker" : "Defender");
        return SideParticipants(world, war.Id, side).Contains(capital.OccupiedByPolityId.Value);
    }

    private List<int> SideOfLeader(WorldState world, War war, int leaderId)
    {
        string side = ((war.AttackerLeaderId == leaderId) ? "Attacker" : "Defender");
        List<int> list = SideParticipants(world, war.Id, side);
        if (!list.Contains(leaderId))
        {
            list.Add(leaderId);
        }
        return list;
    }

    private bool ApplyTerms(WorldState world, War war, int year, Polity winner, Polity loser, double s, bool capitalOccupied)
    {
        if (war.CasusBelli == "INDEPENDENCE" && winner.Id == war.AttackerLeaderId)
        {
            EndWar(world, war, year, WarState.EndedByPeace);
            if (s >= 40.0)
            {
                ReleaseVassal(world, winner, loser, year, 0, "独立战争胜利");
                loser.Legitimacy = Math.Max(0.0, loser.Legitimacy - 10.0);
                loser.LastDefeatYear = year;
                GainLegitimacy(world, winner, 5.0, "WAR_VICTORY_INDEPENDENCE", "独立战争胜利", year);
            }
            return true;
        }
        List<int> winnerSide = SideOfLeader(world, war, winner.Id);
        List<Settlement> loserMembers = world.Settlements
            .Where(x => x.Status == SettlementStatus.Active && x.PolityId == loser.Id)
            .OrderBy(x => x.Id).ToList();
        List<Settlement> occupiedByWinner = loserMembers
            .Where(x => x.OccupiedByPolityId.HasValue && winnerSide.Contains(x.OccupiedByPolityId.Value))
            .ToList();
        // v1.12 补丁：全境被占 → 直接灭国（败方无聚落可留；不按分数档、不做附庸/灭国抽样）
        if (loserMembers.Count > 0 && occupiedByWinner.Count >= loserMembers.Count)
        {
            EndWar(world, war, year, WarState.EndedByPeace);
            AnnexPolity(world, winner, loser, year, "全境被占");
            GainLegitimacy(world, winner, 10.0, "WAR_VICTORY_ANNEX", "全境被占灭国", year);
            return true;
        }
        // < 30：白和——归还全部被占聚落 + 1 项语言/文化条款（无合法条款时纯白和）
        if (s < 30.0)
        {
            return WhitePeaceWithClause(world, war, year, winner, loser);
        }
        // ≥ 75 且控制败方首都（未全境被占）：胜方保留全部已占聚落、败方迁都、败方附庸化
        if (s >= 75.0 && capitalOccupied)
        {
            bool cededTop = CedeAllOccupied(world, winner, loser, occupiedByWinner, year);
            if (!world.Settlements.Any(x => x.Status == SettlementStatus.Active && x.PolityId == loser.Id))
            {
                EndWar(world, war, year, WarState.EndedByPeace);
                AnnexPolity(world, winner, loser, year, "全境被占");
                GainLegitimacy(world, winner, 10.0, "WAR_VICTORY_ANNEX", "全境被占灭国", year);
                return true;
            }
            if (cededTop) MarkDefeat(loser, year);
            Vassalize(world, war, year, winner, loser);
            GainLegitimacy(world, winner, 10.0, "WAR_VICTORY_VASSALIZE", "附庸化", year);
            return true;
        }
        // 30–74：按实际占领割让全部被占聚落；55–74 另加 1 项语言/文化条款
        bool ceded = CedeAllOccupied(world, winner, loser, occupiedByWinner, year);
        bool clauseSigned = false;
        if (s >= 55.0)
        {
            clauseSigned = TrySignClause(world, winner, loser, year);
        }
        if (ceded) MarkDefeat(loser, year);
        else if (clauseSigned) loser.LastDefeatYear = year;
        if (s >= 55.0 && (ceded || clauseSigned))
            GainLegitimacy(world, winner, 8.0, "WAR_VICTORY_55_74", "和约获胜（55–74 档）", year);
        else if (s >= 30.0 && ceded)
            GainLegitimacy(world, winner, 5.0, "WAR_VICTORY_30_54", "和约获胜（30–54 档）", year);
        EndWar(world, war, year, WarState.EndedByPeace);
        return true;
    }

    /// <summary>
    /// v1.12 补丁：和约占即割——胜方阵营实际占领的败方聚落全部割给胜方。
    /// 若割让后败方剩余聚落不连通（被占领地切断），非主连通块一并归胜方，保证败方保留一个连通块。
    /// </summary>
    private bool CedeAllOccupied(WorldState world, Polity winner, Polity loser, List<Settlement> occupiedByWinner, int year)
    {
        if (occupiedByWinner == null || occupiedByWinner.Count == 0) return false;
        var cededIds = new HashSet<int>(occupiedByWinner.Select(x => x.Id));
        List<Settlement> loserMembers = world.Settlements
            .Where(x => x.Status == SettlementStatus.Active && x.PolityId == loser.Id)
            .OrderBy(x => x.Id).ToList();
        List<int> remaining = loserMembers.Where(x => !cededIds.Contains(x.Id)).Select(x => x.Id).ToList();
        if (remaining.Count > 0)
        {
            var comps = SettlementComponents(world, remaining);
            if (comps.Count > 1)
            {
                var keep = comps.OrderByDescending(c => c.Count)
                    .ThenByDescending(c => c.Contains(loser.CapitalSettlementId) ? 1 : 0)
                    .ThenBy(c => c.Min()).First();
                foreach (var comp in comps)
                {
                    if (ReferenceEquals(comp, keep)) continue;
                    foreach (int id in comp) cededIds.Add(id);
                }
            }
        }
        foreach (int id in cededIds.OrderBy(x => x))
        {
            Settlement st = world.Settlements.FirstOrDefault(x => x.Id == id
                && x.Status == SettlementStatus.Active && x.PolityId == loser.Id);
            if (st != null) CedeSettlement(world, st, winner, year);
        }
        return cededIds.Count > 0;
    }

    /// <summary>按通路把聚落集合拆成连通分量（孤立点自成一块）。</summary>
    private static List<List<int>> SettlementComponents(WorldState world, List<int> ids)
    {
        var set = new HashSet<int>(ids);
        var seen = new HashSet<int>();
        var comps = new List<List<int>>();
        foreach (int start in ids)
        {
            if (seen.Contains(start)) continue;
            var comp = new List<int>();
            var q = new Queue<int>();
            q.Enqueue(start); seen.Add(start);
            while (q.Count > 0)
            {
                int cur = q.Dequeue(); comp.Add(cur);
                foreach (Route r in world.Routes)
                {
                    int other = r.FromSettlementId == cur ? r.ToSettlementId
                        : r.ToSettlementId == cur ? r.FromSettlementId : 0;
                    if (other == 0 || !set.Contains(other) || seen.Contains(other)) continue;
                    seen.Add(other); q.Enqueue(other);
                }
            }
            comp.Sort();
            comps.Add(comp);
        }
        return comps;
    }

    private static void MarkDefeat(Polity loser, int year)
    {
        loser.Legitimacy = Math.Max(0.0, loser.Legitimacy - 10.0);
        loser.LastDefeatYear = year;
    }

    private static void ApplyWhitePeaceExhaustion(Polity winner, Polity loser)
    {
        if (winner.WarExhaustion >= 70 && loser.WarExhaustion < 70)
        {
            winner.Legitimacy = Math.Max(0.0, winner.Legitimacy - 5.0);
        }
        else if (loser.WarExhaustion >= 70 && winner.WarExhaustion < 70)
        {
            loser.Legitimacy = Math.Max(0.0, loser.Legitimacy - 5.0);
        }
    }

    private bool WhitePeaceWithClause(WorldState world, War war, int year, Polity winner, Polity loser)
    {
        ApplyWhitePeaceExhaustion(winner, loser);
        TrySignClause(world, winner, loser, year);
        EndWar(world, war, year, WarState.EndedByPeace);
        return true;
    }

    private School PickOpenSchool(WorldState world, Polity winner)
    {
        if (winner.AdoptedSchoolId.HasValue)
        {
            School school = world.Schools.FirstOrDefault((School s) => s.Id == winner.AdoptedSchoolId.Value && s.Status == SchoolStatus.Active);
            if (school != null)
            {
                return school;
            }
        }
        return (from s in world.Schools
            where s.Status == SchoolStatus.Active && world.Houses.Any((House h) => h.SchoolId == s.Id && h.State != HouseState.Destroyed && world.Settlements.Any((Settlement x) => x.Id == h.SettlementId && x.PolityId == winner.Id))
            orderby s.Standing descending, s.Id
            select s).FirstOrDefault();
    }

    /// <summary>v1.12：和约条款候选均按聚落（PeaceClause.ClauseSettlementId）列出。</summary>
    private List<ClauseOption> BuildClauseOptions(WorldState world, Polity winner, Polity loser, int year)
    {
        List<ClauseOption> list = new List<ClauseOption>();
        List<Settlement> members = world.Settlements.Where(s => s.Status == SettlementStatus.Active && s.PolityId == loser.Id)
            .OrderBy(s => s.Id).ToList();
        foreach (Settlement item in members)
        {
            if (item.AutonomyLevel < 2 && !TreatyMath.HasLanguageAutonomy(world, item.Id, year))
            {
                double val = 0.3 + 0.3 * (item.LanguageIdentity / 100.0)
                    + 0.25 * (1.0 - item.PoliticalLoyalty / 100.0)
                    + 0.15 * (item.CultureId != winner.StateCultureId ? 1 : 0);
                list.Add(new ClauseOption
                {
                    Clause = new PeaceClause
                    {
                        Kind = "LANGUAGE_AUTONOMY",
                        ClauseSettlementId = item.Id
                    },
                    Key = "CLAUSE|LANGUAGE_AUTONOMY|" + item.Id,
                    Score = Math.Max(0.0, Math.Min(1.0, val))
                });
            }
            if (item.CultureId != winner.StateCultureId && !TreatyMath.HasCultureAutonomy(world, item.Id, year))
            {
                double val2 = 0.25 + 0.25 * (1.0 - item.PoliticalLoyalty / 100.0)
                    + 0.2 * (item.CultureId != loser.StateCultureId ? 1 : 0)
                    + 0.2 * (item.MixedCulture ? 0.5 : 0.0)
                    + 0.1 * (item.AutonomyLevel < 2 ? 1 : 0);
                list.Add(new ClauseOption
                {
                    Clause = new PeaceClause
                    {
                        Kind = "CULTURE_AUTONOMY",
                        ClauseSettlementId = item.Id
                    },
                    Key = "CLAUSE|CULTURE_AUTONOMY|" + item.Id,
                    Score = Math.Max(0.0, Math.Min(1.0, val2))
                });
            }
        }
        foreach (Route route in world.Routes.OrderBy((Route r) => r.Id))
        {
            Settlement settlement = world.Settlements.FirstOrDefault((Settlement s) => s.Id == route.FromSettlementId);
            Settlement settlement2 = world.Settlements.FirstOrDefault((Settlement s) => s.Id == route.ToSettlementId);
            if (settlement != null && settlement2 != null && ((settlement.PolityId == winner.Id && settlement2.PolityId == loser.Id) || (settlement2.PolityId == winner.Id && settlement.PolityId == loser.Id)) && !TreatyMath.HasOpenTradeRoute(world, route.Id, year))
            {
                double num = Math.Max(0.0, Math.Min(1.0, route.Passability + route.InfraBonus - route.Tension));
                bool flag = settlement.Id == winner.CapitalSettlementId || settlement2.Id == winner.CapitalSettlementId || settlement.Id == loser.CapitalSettlementId || settlement2.Id == loser.CapitalSettlementId;
                double val3 = 0.3 + 0.45 * num + 0.15 * (flag ? 1 : 0) + 0.1 * (HasTrait(world, winner, CultureTraitCode.Mercantile) ? 1 : 0);
                list.Add(new ClauseOption
                {
                    Clause = new PeaceClause
                    {
                        Kind = "OPEN_TRADE_ROUTE",
                        RouteId = route.Id
                    },
                    Key = "CLAUSE|OPEN_TRADE_ROUTE|" + route.Id,
                    Score = Math.Max(0.0, Math.Min(1.0, val3))
                });
            }
        }
        School school = PickOpenSchool(world, winner);
        if (school != null)
        {
            foreach (Settlement settlementUnit in members)
            {
                if (world.LanguageCommissions.Any((LanguageCommission c) => c.PolityId == loser.Id && c.SchoolId == school.Id && c.SettlementId == settlementUnit.Id && c.Type == CommissionTypeCode.LecturingPermit && c.Active && c.EndYear > year))
                {
                    continue;
                }
                double num2 = Math.Min(1.0, SupportInSettlement(world, school.Id, settlementUnit.Id) / 60.0);
                bool flag2 = world.Houses.Any((House h) => h.SchoolId == school.Id && h.State != HouseState.Destroyed && h.SettlementId == settlementUnit.Id);
                double val4 = 0.3 + 0.35 * num2 + 0.2 * (settlementUnit.LinguisticIntegration < 0.55 ? 1 : 0) + 0.15 * (flag2 ? 1 : 0);
                list.Add(new ClauseOption
                {
                    Clause = new PeaceClause
                    {
                        Kind = "OPEN_SCHOOL",
                        ClauseSettlementId = settlementUnit.Id,
                        SchoolId = school.Id
                    },
                    Key = "CLAUSE|OPEN_SCHOOL|" + settlementUnit.Id + "|" + school.Id,
                    Score = Math.Max(0.0, Math.Min(1.0, val4))
                });
            }
        }
        return list;
    }

    private bool TrySignClause(WorldState world, Polity winner, Polity loser, int year)
    {
        List<ClauseOption> list = BuildClauseOptions(world, winner, loser, year);
        if (list.Count == 0)
        {
            return false;
        }
        DecisionRequest request = new DecisionRequest
        {
            StageCode = "PEACE_TERMS",
            DecisionCode = "CLAUSE:" + loser.Id,
            Year = year,
            ActorId = winner.Id,
            Threshold = 0.05,
            Candidates = list.Select((ClauseOption o) => new DecisionCandidate
            {
                CandidateKey = o.Key,
                ActionCode = o.Clause.Kind,
                TargetId = (o.Clause.ClauseSettlementId ?? o.Clause.RouteId.GetValueOrDefault()),
                SecondaryId = o.Clause.SchoolId,
                Score = o.Score,
                Class = DecisionClass.High,
                Legal = true
            }).ToList()
        };
        DecisionOutcome outcome = _decisions.Decide(world, request);
        if (outcome.Chosen == null)
        {
            return false;
        }
        ClauseOption clauseOption = list.FirstOrDefault((ClauseOption o) => o.Key == outcome.Chosen.CandidateKey);
        if (clauseOption == null)
        {
            return false;
        }
        SignPeaceTerms(world, winner, loser, year, new List<PeaceClause> { clauseOption.Clause });
        return true;
    }

    public Treaty SignPeaceTerms(WorldState world, Polity winner, Polity loser, int year, List<PeaceClause> clauses)
    {
        int num = year + _conf.PeaceClauseYears;
        PeaceTerms terms = new PeaceTerms
        {
            WinnerPolityId = winner.Id,
            LoserPolityId = loser.Id,
            StartYear = year,
            EndYear = num,
            Clauses = clauses
        };
        string text = TreatyMath.Serialize(terms);
        Treaty treaty = new Treaty
        {
            Id = world.NextTreatyId++,
            Type = TreatyType.PeaceClause,
            PolityAId = winner.Id,
            PolityBId = loser.Id,
            StartYear = year,
            EndYear = num,
            Active = true,
            TermsJson = text,
            Source = "WAR_PEACE"
        };
        world.Treaties.Add(treaty);
        foreach (PeaceClause clause in clauses)
        {
            if (clause.Kind == "OPEN_SCHOOL" && clause.ClauseSettlementId.HasValue && clause.SchoolId.HasValue)
            {
                world.LanguageCommissions.Add(new LanguageCommission
                {
                    Id = world.NextCommissionId++,
                    SchoolId = clause.SchoolId.Value,
                    PolityId = loser.Id,
                    SettlementId = clause.ClauseSettlementId.Value,
                    Type = CommissionTypeCode.LecturingPermit,
                    StartYear = year,
                    EndYear = num,
                    Active = true,
                    Fulfilled = false,
                    Source = "PEACE_TREATY",
                    TreatyId = treaty.Id
                });
            }
            else if (clause.Kind == "LANGUAGE_AUTONOMY" && clause.ClauseSettlementId.HasValue)
            {
                Settlement settlement = world.Settlements.FirstOrDefault(s => s.Id == clause.ClauseSettlementId.Value);
                if (settlement != null && settlement.PolityId == loser.Id)
                {
                    settlement.AutonomyLevel = 2;
                    settlement.AutonomyBufferUntilYear = Math.Max(settlement.AutonomyBufferUntilYear, num);
                }
            }
        }
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "PEACE_TERMS_SIGNED",
            Title = loser.Name + " 与 " + winner.Name + " 的和约附加条款生效",
            Description = string.Join(",", clauses.Select((PeaceClause c) => c.Kind)) + "；持续至第 " + num + " 年",
            PolityId = loser.Id,
            PayloadJson = text
        });
        return treaty;
    }

    public void UpdatePeaceClauses(WorldState world, int year)
    {
        if (world == null || !world.PoliticsEnabled)
        {
            return;
        }
        foreach (Treaty item in (from t in world.Treaties
            where t.Type == TreatyType.PeaceClause
            orderby t.Id
            select t).ToList())
        {
            if (!item.Active)
            {
                continue;
            }
            if (item.EndYear <= year)
            {
                item.Active = false;
                continue;
            }
            PeaceTerms terms = TreatyMath.Parse(item);
            if (terms == null)
            {
                item.Active = false;
                item.EndYear = year;
                continue;
            }
            Polity polity = world.Polities.FirstOrDefault((Polity p) => p.Id == terms.WinnerPolityId);
            Polity polity2 = world.Polities.FirstOrDefault((Polity p) => p.Id == terms.LoserPolityId);
            if (polity == null || polity2 == null || polity.Status != PolityStatus.Active || polity2.Status != PolityStatus.Active)
            {
                item.Active = false;
                item.EndYear = year;
                continue;
            }
            string text = FindClauseBreach(world, terms, polity, polity2, year);
            if (text != null)
            {
                ApplyClauseBreach(world, item, terms, polity, polity2, year, text);
            }
        }
    }

    private string FindClauseBreach(WorldState world, PeaceTerms terms, Polity winner, Polity loser, int year)
    {
        if (terms.Clauses == null)
        {
            return null;
        }
        foreach (PeaceClause clause in terms.Clauses)
        {
            if (clause == null)
            {
                continue;
            }
            Settlement settlementUnit = (clause.ClauseSettlementId.HasValue ? world.Settlements.FirstOrDefault(s => s.Id == clause.ClauseSettlementId.Value) : null);
            switch (clause.Kind)
            {
            case "OPEN_SCHOOL":
            {
                if (world.PolityLanguageActions.Any((PolityLanguageAction a) => a.PolityId == loser.Id && a.Type == PolityLanguageActionType.Suppress && a.TargetSchoolId == clause.SchoolId && a.StartYear >= terms.StartYear && a.State != PolityLanguageActionState.Revoked))
                {
                    return "镇压条约保护的学派";
                }
                LanguageCommission languageCommission = world.LanguageCommissions.FirstOrDefault((LanguageCommission c) => c.PolityId == loser.Id && c.SchoolId == clause.SchoolId && c.SettlementId == clause.ClauseSettlementId && c.Type == CommissionTypeCode.LecturingPermit && c.Source == "PEACE_TREATY");
                if (languageCommission == null || !languageCommission.Active || languageCommission.EndYear < terms.EndYear)
                {
                    return "取消开放官学许可";
                }
                break;
            }
            case "LANGUAGE_AUTONOMY":
                if (settlementUnit == null || settlementUnit.PolityId != loser.Id || settlementUnit.AutonomyLevel >= 2)
                {
                    break;
                }
                return "降低语言自治等级";
            case "CULTURE_AUTONOMY":
                if (settlementUnit == null || settlementUnit.PolityId != loser.Id)
                {
                    break;
                }
                break;
            case "OPEN_TRADE_ROUTE":
            {
                Route route = world.Routes.FirstOrDefault((Route r) => r.Id == clause.RouteId);
                if (route == null)
                {
                    break;
                }
                Settlement settlement = world.Settlements.FirstOrDefault((Settlement s) => s.Id == route.FromSettlementId);
                Settlement settlement2 = world.Settlements.FirstOrDefault((Settlement s) => s.Id == route.ToSettlementId);
                if (settlement != null && settlement2 != null)
                {
                    bool flag = settlement.PolityId == winner.Id || settlement.PolityId == loser.Id;
                    bool flag2 = settlement2.PolityId == winner.Id || settlement2.PolityId == loser.Id;
                    if (flag && flag2 && settlement.PolityId != settlement2.PolityId && (settlement.IsBlockaded || settlement2.IsBlockaded || (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value > year)))
                    {
                        return "封锁或阻断通商通路";
                    }
                }
                break;
            }
            }
        }
        return null;
    }

    private void ApplyClauseBreach(WorldState world, Treaty treaty, PeaceTerms terms, Polity winner, Polity loser, int year, string reason)
    {
        treaty.Active = false;
        treaty.EndYear = year;
        PolityRelation relation = GetRelation(world, winner.Id, loser.Id);
        relation.Value = Math.Max(-100.0, relation.Value - _conf.ClauseBreachRelationPenalty);
        AddCasus(world, winner.Id, loser.Id, "TREATY_BREACH", year, null);
        foreach (LanguageCommission item in world.LanguageCommissions.Where((LanguageCommission c) => c.TreatyId == treaty.Id && c.Active))
        {
            item.Active = false;
            item.EndYear = year;
        }
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "PEACE_CLAUSE_VIOLATED",
            Title = loser.Name + " 违反和约条款（" + reason + "）",
            Description = "关系 −" + _conf.ClauseBreachRelationPenalty + "；" + winner.Name + " 获得 10 年宣称；条款终止",
            PolityId = loser.Id
        });
    }

    public bool DeclareTreatyBreach(WorldState world, int winnerId, int loserId, int year)
    {
        if (world == null)
        {
            return false;
        }
        Treaty treaty = (from t in world.Treaties
            where t.Active && t.Type == TreatyType.PeaceClause
            orderby t.Id
            select t).FirstOrDefault((Treaty t) =>
        {
            PeaceTerms peaceTerms = TreatyMath.Parse(t);
            return peaceTerms != null && peaceTerms.WinnerPolityId == winnerId && peaceTerms.LoserPolityId == loserId;
        });
        if (treaty == null)
        {
            return false;
        }
        PeaceTerms terms = TreatyMath.Parse(treaty);
        Polity polity = world.Polities.FirstOrDefault((Polity p) => p.Id == winnerId);
        Polity polity2 = world.Polities.FirstOrDefault((Polity p) => p.Id == loserId);
        if (polity == null || polity2 == null)
        {
            return false;
        }
        ApplyClauseBreach(world, treaty, terms, polity, polity2, year, "战胜国宣告违约");
        return true;
    }

    private void Vassalize(WorldState world, War war, int year, Polity winner, Polity loser)
    {
        if (loser.OverlordPolityId == winner.Id)
        {
            EndWar(world, war, year, WarState.EndedByPeace);
            AnnexVassal(world, winner, loser, year);
            return;
        }
        if (loser.OverlordPolityId.HasValue)
        {
            int oldOverlordId = loser.OverlordPolityId.Value;
            foreach (Treaty item in world.Treaties.Where((Treaty t) => t.Active && t.Type == TreatyType.Vassal && ((t.PolityAId == loser.Id && t.PolityBId == oldOverlordId) || (t.PolityAId == oldOverlordId && t.PolityBId == loser.Id))).ToList())
            {
                item.Active = false;
                item.EndYear = year;
            }
            PolityRelation relation = GetRelation(world, oldOverlordId, loser.Id);
            relation.Value = Math.Max(-100.0, relation.Value - 20.0);
        }
        loser.OverlordPolityId = winner.Id;
        loser.ProtectionBroken = false;
        loser.SameCultureYears = 0;
        foreach (PolityRelation item2 in (from r in world.PolityRelations
            where r.Alliance && (r.PolityAId == loser.Id || r.PolityBId == loser.Id)
            orderby r.PolityAId, r.PolityBId
            select r).ToList())
        {
            int otherId = ((item2.PolityAId == loser.Id) ? item2.PolityBId : item2.PolityAId);
            if (otherId == winner.Id)
            {
                continue;
            }
            item2.Alliance = false;
            foreach (Treaty item3 in world.Treaties.Where((Treaty t) => t.Active && t.Type == TreatyType.Alliance && ((t.PolityAId == loser.Id && t.PolityBId == otherId) || (t.PolityAId == otherId && t.PolityBId == loser.Id))))
            {
                item3.Active = false;
                item3.EndYear = year;
            }
        }
        PolityRelation relation2 = GetRelation(world, winner.Id, loser.Id);
        relation2.TradeAgreement = false;
        relation2.CultureAgreement = false;
        relation2.Alliance = false;
        world.Treaties.Add(new Treaty
        {
            Id = world.NextTreatyId++,
            Type = TreatyType.Vassal,
            PolityAId = Math.Min(winner.Id, loser.Id),
            PolityBId = Math.Max(winner.Id, loser.Id),
            StartYear = year,
            EndYear = 9999,
            Active = true,
            Source = "WAR_PEACE"
        });
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "VASSALIZED",
            Title = loser.Name + " 成为 " + winner.Name + " 的附庸",
            Description = "战争分数 " + war.WarScore.ToString("F0"),
            PolityId = winner.Id
        });
        EndWar(world, war, year, WarState.EndedByPeace);
    }

    private void AnnexPolity(WorldState world, Polity winner, Polity loser, int year, string reason)
    {
        if (loser == null || winner == null || loser.Id == winner.Id || loser.Status != PolityStatus.Active)
        {
            return;
        }
        if (loser.OverlordPolityId.HasValue && loser.OverlordPolityId.Value != winner.Id)
        {
            int oldOverlordId = loser.OverlordPolityId.Value;
            foreach (Treaty item in world.Treaties.Where((Treaty t) => t.Active && t.Type == TreatyType.Vassal && ((t.PolityAId == loser.Id && t.PolityBId == oldOverlordId) || (t.PolityAId == oldOverlordId && t.PolityBId == loser.Id))).ToList())
            {
                item.Active = false;
                item.EndYear = year;
            }
            PolityRelation relation = GetRelation(world, oldOverlordId, loser.Id);
            relation.Value = Math.Max(-100.0, relation.Value - 20.0);
        }
        foreach (var settlement in world.Settlements.Where(s => s.Status == SettlementStatus.Active && s.PolityId == loser.Id)
            .OrderBy(s => s.Id).ToList())
        {
            settlement.PolityId = winner.Id;
            settlement.OccupiedByPolityId = null;
            settlement.OccupiedSinceYear = null;
            settlement.PoliticalLoyalty = Math.Min(settlement.PoliticalLoyalty, 20.0);
            // 口径 B：异文化聚落 → 自治 2 级 + 10 年缓冲；同文化 → 普通 1 级。
            if (settlement.CultureId != winner.StateCultureId)
            {
                settlement.AutonomyLevel = 2;
                settlement.AutonomyBufferUntilYear = year + 10;
            }
            else
            {
                settlement.AutonomyLevel = 1;
                settlement.AutonomyBufferUntilYear = 0;
            }
        }
        loser.OverlordPolityId = null;
        loser.ProtectionBroken = false;
        loser.SameCultureYears = 0;
        CollapsePolity(world, loser, year, reason);
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "POLITY_ANNEXED",
            Title = winner.Name + " 灭 " + loser.Name,
            Description = "和约灭国：败方全部聚落并入战胜国；败方转为历史，不设继承政权",
            PolityId = winner.Id
        });
    }

    /// <summary>v1.12：聚落级割让；reason 非空时用于事件标题（如“边界调整”）。</summary>
    public void CedeSettlement(WorldState world, Settlement settlement, Polity winner, int year, string reason = null)
    {
        Polity loser = world.Polities.FirstOrDefault((Polity p) => p.Id == settlement.PolityId);
        bool flag = loser != null && settlement.Id == loser.CapitalSettlementId;
        settlement.PolityId = winner.Id;
        settlement.OccupiedByPolityId = null;
        settlement.OccupiedSinceYear = null;
        settlement.PoliticalLoyalty = Math.Min(settlement.PoliticalLoyalty, 20.0);
        if (settlement.CultureId != winner.StateCultureId)
        {
            settlement.AutonomyLevel = 2;
            settlement.AutonomyBufferUntilYear = year + 10;
        }
        else
        {
            settlement.AutonomyLevel = 1;
            settlement.AutonomyBufferUntilYear = 0;
        }
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "SETTLEMENT_CEDED",
            Title = string.IsNullOrEmpty(reason)
                ? "聚落 #" + settlement.Id + "（" + settlement.Name + "）割让给 " + winner.Name
                : reason + "：" + settlement.Name + " 割让给 " + winner.Name,
            Description = "原属 " + ((loser != null) ? loser.Name : "?"),
            PolityId = winner.Id,
            SettlementId = settlement.Id
        });
        if (loser != null && loser.Status == PolityStatus.Active)
        {
            if (flag)
            {
                RelocateCapitalIfLost(world, loser, year);
            }
            if (!world.Settlements.Any(s => s.Status == SettlementStatus.Active && s.PolityId == loser.Id))
            {
                CollapsePolity(world, loser, year, "失去全部聚落");
            }
            else
            {
                UpdateTemporaryCapital(world, loser, year);
            }
        }
    }

    private void CollapsePolity(WorldState world, Polity polity, int year, string reason)
    {
        if (polity == null || polity.Status != PolityStatus.Active)
        {
            return;
        }
        polity.Status = PolityStatus.Historical;
        polity.IsAtWar = false;
        foreach (War item in (from w in world.Wars
            where w.State == WarState.Active && world.WarParticipants.Any((WarParticipant p) => p.WarId == w.Id && p.Active && p.PolityId == polity.Id)
            orderby w.Id
            select w).ToList())
        {
            EndWar(world, item, year, WarState.EndedByCollapse);
        }
        foreach (PolityLanguageAction item2 in from a in world.PolityLanguageActions
            where a.PolityId == polity.Id && a.State == PolityLanguageActionState.Active
            orderby a.Id
            select a)
        {
            item2.State = PolityLanguageActionState.Revoked;
            item2.EndYear = year;
        }
        foreach (LanguageCommission item3 in from c in world.LanguageCommissions
            where c.PolityId == polity.Id && c.Active
            orderby c.Id
            select c)
        {
            item3.Active = false;
            item3.EndYear = year;
        }
        foreach (Treaty item4 in from t in world.Treaties
            where t.Active && (t.PolityAId == polity.Id || t.PolityBId == polity.Id)
            orderby t.Id
            select t)
        {
            item4.Active = false;
            item4.EndYear = year;
        }
        foreach (Polity item5 in VassalsOf(world, polity.Id))
        {
            item5.OverlordPolityId = null;
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "VASSAL_RELEASED",
                Title = item5.Name + " 因宗主 " + polity.Name + " 灭亡而恢复独立",
                PolityId = item5.Id
            });
        }
        polity.OverlordPolityId = null;
        polity.AdoptedSchoolId = null;
        polity.AdoptedCanonVersion = null;
        // v1.12：灭亡后聚落重新归属——被敌方占领的聚落归占领者，其余聚落成立继承政权（按聚落组，连同不连通分量各成一国）。
        var remaining = world.Settlements.Where(s => s.Status == SettlementStatus.Active && s.PolityId == polity.Id)
            .OrderBy(s => s.Id).ToList();
        var successors = new List<List<Settlement>>();
        foreach (var s in remaining)
        {
            if (s.OccupiedByPolityId.HasValue && s.OccupiedByPolityId.Value != polity.Id)
            {
                Polity occupier = world.Polities.FirstOrDefault(x => x.Id == s.OccupiedByPolityId.Value && x.Status == PolityStatus.Active);
                if (occupier != null)
                {
                    s.PolityId = occupier.Id;
                    s.OccupiedByPolityId = null;
                    s.OccupiedSinceYear = null;
                    s.PoliticalLoyalty = Math.Min(s.PoliticalLoyalty, 20.0);
                    if (s.CultureId != occupier.StateCultureId)
                    {
                        s.AutonomyLevel = 2;
                        s.AutonomyBufferUntilYear = year + 10;
                    }
                    else
                    {
                        s.AutonomyLevel = 1;
                        s.AutonomyBufferUntilYear = 0;
                    }
                    continue;
                }
            }
            successors.Add(new List<Settlement> { s });
        }
        // 将未归属的聚落按连通分量分成若干继承政权
        var unassigned = successors.SelectMany(g => g).ToList();
        var seen = new HashSet<int>();
        foreach (var seed in unassigned)
        {
            if (seen.Contains(seed.Id)) continue;
            var comp = new List<int>();
            var q = new Queue<int>();
            q.Enqueue(seed.Id); seen.Add(seed.Id);
            while (q.Count > 0)
            {
                int cur = q.Dequeue(); comp.Add(cur);
                foreach (var r in world.Routes)
                {
                    int other = r.FromSettlementId == cur ? r.ToSettlementId : r.ToSettlementId == cur ? r.FromSettlementId : 0;
                    if (other == 0 || seen.Contains(other)) continue;
                    if (unassigned.Any(x => x.Id == other)) { seen.Add(other); q.Enqueue(other); }
                }
            }
            CreateSuccessorFromSettlements(world, polity, comp, year, "继承");
        }
        // 若还有未归属聚落（不连通分量已处理），兜底逐聚落成立继承政权
        foreach (var s in world.Settlements.Where(x => x.Status == SettlementStatus.Active && x.PolityId == polity.Id).ToList())
        {
            CreateSuccessorFromSettlements(world, polity, new List<int> { s.Id }, year, "继承");
        }
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "POLITY_COLLAPSED",
            Title = polity.Name + " 灭亡（" + reason + "）",
            Description = "聚落被吞并或成立继承政权；语言行政、委托、采经典、条约与战争终止",
            PolityId = polity.Id
        });
    }

        private void EndWar(WorldState world, War war, int year, WarState state)
        {
            if (war.State != WarState.Active) return;
            war.State = state;
            war.EndYear = year;
            foreach (var participant in world.WarParticipants.Where(p => p.WarId == war.Id))
                participant.Active = false;
            // 结束战争后按“是否仍参与其他活跃战争”重算所有参战方（含附庸/盟友）的 IsAtWar。
            var participantIds = world.WarParticipants.Where(p => p.WarId == war.Id)
                .Select(p => p.PolityId).Distinct().OrderBy(id => id).ToList();
            foreach (int polityId in participantIds)
            {
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == polityId);
                if (polity == null) continue;
                polity.IsAtWar = world.Wars.Any(w => w.State == WarState.Active
                    && world.WarParticipants.Any(p => p.WarId == w.Id && p.Active && p.PolityId == polityId));
                if (polity.Status == PolityStatus.Active
                    && (polityId == war.AttackerLeaderId || polityId == war.DefenderLeaderId))
                    polity.LastWarEndYear = year;
            }
            if (state == WarState.EndedByPeace || state == WarState.EndedByTimeout)
            {
                // 和约/停战：归还全部占领——按本战全部参战方（含附庸与盟友）清理，而非只清两位领袖。
                foreach (var settlement in world.Settlements.Where(p => p.OccupiedByPolityId.HasValue
                    && participantIds.Contains(p.OccupiedByPolityId.Value)).ToList())
                {
                    settlement.OccupiedByPolityId = null;
                    settlement.OccupiedSinceYear = null;
                }
                foreach (int participantPolityId in participantIds)
                {
                    Polity participantPolity = world.Polities.FirstOrDefault(x => x.Id == participantPolityId && x.Status == PolityStatus.Active);
                    if (participantPolity != null) UpdateTemporaryCapital(world, participantPolity, year);
                }
                world.Truces.Add(new Truce
                {
                    Id = world.NextTruceId++,
                    PolityAId = Math.Min(war.AttackerLeaderId, war.DefenderLeaderId),
                    PolityBId = Math.Max(war.AttackerLeaderId, war.DefenderLeaderId),
                    StartYear = year,
                    EndYear = year + _conf.TruceYears
                });
            }
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "WAR_ENDED",
                Title = "战争 #" + war.Id + " 结束: " + state,
                Description = "战争分数 " + war.WarScore.ToString("F0"),
                PolityId = war.AttackerLeaderId
            });
        }

        private void IncreaseExhaustion(WorldState world, War war, int year)
        {
            foreach (var participant in world.WarParticipants.Where(p => p.WarId == war.Id && p.Active))
            {
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == participant.PolityId);
                if (polity != null)
                {
                    int add = _conf.WarExhaustionPerYear;
                    if (polity.ActivePolicy == PolicyRearm) add = Math.Max(0, add - 1);
                    polity.WarExhaustion = Math.Min(100, polity.WarExhaustion + add);
                }
            }
        }

        private int CountWars(WorldState world, int polityId)
        {
            return Math.Max(1, world.Wars.Count(w => w.State == WarState.Active
                && world.WarParticipants.Any(p => p.WarId == w.Id && p.Active && p.PolityId == polityId)));
        }

        private double SideStrength(WorldState world, int warId, string side)
        {
            double total = 0;
            foreach (var participant in world.WarParticipants.Where(p => p.WarId == warId
                && p.Side == side && p.Active).OrderBy(p => p.PolityId))
                total += MilitaryStrength(world, participant.PolityId)
                    / Math.Max(1, CountWars(world, participant.PolityId));
            return total;
        }

        public double MilitaryStrength(WorldState world, int polityId)
        {
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == polityId);
            double eraMul = EraMul(world.Era);
            double training = polity != null && IsMartial(world, polity) ? 1.10 : 1.0;
            double total = 0;
            foreach (var settlement in world.Settlements.Where(s => s.Status == SettlementStatus.Active
                && s.PolityId == polityId).OrderBy(s => s.Id))
            {
                if (settlement.OccupiedByPolityId.HasValue
                    && settlement.OccupiedByPolityId.Value != polityId) continue;
                double li = settlement.LinguisticIntegration;
                li = Math.Max(0, Math.Min(1, li));
                double langMul = 0.95 + 0.10 * li;
                double loyalty = Math.Max(0, Math.Min(100, settlement.PoliticalLoyalty));
                total += Math.Floor(settlement.Population * _conf.MilitaryPopulationRate * loyalty / 100.0
                    * eraMul * training * langMul);
            }
            return total * PolicyMilitaryMul(polity == null ? "" : polity.ActivePolicy);
        }

        private static double EraMul(Era era)
        {
            switch (era)
            {
                case Era.Script: return 1.05;
                case Era.Print: return 1.10;
                case Era.Broadcast: return 1.15;
                default: return 1.00;
            }
        }

        private List<int> SideParticipants(WorldState world, int warId, string side)
        {
            return world.WarParticipants.Where(p => p.WarId == warId && p.Active && p.Side == side)
                .Select(p => p.PolityId).OrderBy(x => x).ToList();
        }

        private double SideAvgExhaustion(WorldState world, int warId, string side)
        {
            var ids = SideParticipants(world, warId, side);
            if (ids.Count == 0) return 0;
            double sum = 0;
            foreach (int id in ids)
            {
                Polity p = world.Polities.FirstOrDefault(x => x.Id == id);
                if (p != null) sum += p.WarExhaustion;
            }
            return sum / ids.Count;
        }

        /// <summary>v1.12：己方阵营控制 = 本国所有，或该聚落被己方阵营（含盟友/附庸）占领（被占聚落可作推进跳板）。</summary>
        private bool IsSideControlledSettlement(WorldState world, List<int> sidePolityIds, Settlement settlement)
        {
            if (settlement == null || settlement.Status != SettlementStatus.Active) return false;
            if (sidePolityIds.Contains(settlement.PolityId)) return true;
            return settlement.OccupiedByPolityId.HasValue
                && sidePolityIds.Contains(settlement.OccupiedByPolityId.Value);
        }

        private bool CanReachSettlementFromSide(WorldState world, List<int> sidePolityIds, Settlement target)
        {
            if (target == null || target.Status != SettlementStatus.Active) return false;
            foreach (var route in world.Routes)
            {
                if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= 9999) continue;
                Settlement from = world.Settlements.FirstOrDefault(s => s.Id == route.FromSettlementId);
                Settlement to = world.Settlements.FirstOrDefault(s => s.Id == route.ToSettlementId);
                if (from == null || to == null) continue;
                if (IsSideControlledSettlement(world, sidePolityIds, from) && to.Id == target.Id) return true;
                if (IsSideControlledSettlement(world, sidePolityIds, to) && from.Id == target.Id) return true;
            }
            return false;
        }

        private double RouteTForSide(WorldState world, List<int> sidePolityIds, Settlement target)
        {
            double best = -1;
            foreach (var route in world.Routes)
            {
                if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= 9999) continue;
                Settlement from = world.Settlements.FirstOrDefault(s => s.Id == route.FromSettlementId);
                Settlement to = world.Settlements.FirstOrDefault(s => s.Id == route.ToSettlementId);
                if (from == null || to == null) continue;
                bool reach = (IsSideControlledSettlement(world, sidePolityIds, from) && to.Id == target.Id)
                    || (IsSideControlledSettlement(world, sidePolityIds, to) && from.Id == target.Id);
                if (!reach) continue;
                best = Math.Max(best, route.Passability + route.InfraBonus);
            }
            return best < 0 ? 0.3 : Math.Min(1.0, best);
        }

        private static double AverageSettlementPopulation(WorldState world)
        {
            var active = world.Settlements.Where(s => s.Status == SettlementStatus.Active).ToList();
            if (active.Count == 0) return 100;
            return Math.Max(1, active.Average(s => (double)s.Population));
        }

        public PolityRelation GetRelation(WorldState world, int a, int b)
        {
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            var relation = world.PolityRelations.FirstOrDefault(r => r.PolityAId == lo && r.PolityBId == hi);
            if (relation != null) return relation;
            relation = new PolityRelation { PolityAId = lo, PolityBId = hi, Value = 0 };
            world.PolityRelations.Add(relation);
            return relation;
        }

        public bool IsAtWar(WorldState world, int polityId, int otherId)
        {
            if (polityId == 0) return world.Wars.Any(w => w.State == WarState.Active
                && world.WarParticipants.Any(p => p.Active && p.PolityId == 0));
            return world.Wars.Any(w => w.State == WarState.Active
                && world.WarParticipants.Any(p => p.WarId == w.Id && p.Active && p.PolityId == polityId)
                && (otherId == 0 || world.WarParticipants.Any(p => p.WarId == w.Id && p.Active
                    && p.PolityId == otherId)));
        }

        private bool HasTruce(WorldState world, int a, int b, int year)
        {
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            return world.Truces.Any(t => t.PolityAId == lo && t.PolityBId == hi && t.EndYear > year);
        }

        private bool PolitiesActive(WorldState world, int a, int b)
        {
            return world.Polities.Any(p => p.Id == a && p.Status == PolityStatus.Active)
                && world.Polities.Any(p => p.Id == b && p.Status == PolityStatus.Active);
        }

        private bool AreAdjacent(WorldState world, int a, int b)
        {
            return world.Routes.Any(r =>
                world.Settlements.Any(s => s.Id == r.FromSettlementId && s.PolityId == a)
                && world.Settlements.Any(s => s.Id == r.ToSettlementId && s.PolityId == b)
                || world.Settlements.Any(s => s.Id == r.FromSettlementId && s.PolityId == b)
                && world.Settlements.Any(s => s.Id == r.ToSettlementId && s.PolityId == a));
        }

        private bool IsMartial(WorldState world, Polity polity)
        {
            CultureCircle culture = world.Cultures.FirstOrDefault(c => c.Id == polity.StateCultureId);
            return culture != null && (culture.Trait1 == CultureTraitCode.Martial
                || culture.Trait2 == CultureTraitCode.Martial);
        }

        private bool HasTrait(WorldState world, Polity polity, CultureTraitCode trait)
        {
            CultureCircle culture = world.Cultures.FirstOrDefault(c => c.Id == polity.StateCultureId);
            return culture != null && (culture.Trait1 == trait || culture.Trait2 == trait);
        }

        private bool CanReachSettlement(WorldState world, int polityId, Settlement target)
        {
            return world.Routes.Any(r =>
                world.Settlements.Any(s => s.Id == r.FromSettlementId && s.PolityId == polityId)
                && r.ToSettlementId == target.Id
                || world.Settlements.Any(s => s.Id == r.ToSettlementId && s.PolityId == polityId)
                && r.FromSettlementId == target.Id);
        }

        private double RouteT(WorldState world, int polityId, Settlement target)
        {
            var values = world.Routes.Where(r =>
                world.Settlements.Any(s => s.Id == r.FromSettlementId && s.PolityId == polityId) && r.ToSettlementId == target.Id
                || world.Settlements.Any(s => s.Id == r.ToSettlementId && s.PolityId == polityId) && r.FromSettlementId == target.Id)
                .Select(r => r.Passability + r.InfraBonus).ToList();
            return values.Count == 0 ? 0.3 : Math.Min(1.0, values.Max());
        }

        private double DefenseOfSettlement(WorldState world, Settlement settlement)
        {
            if (settlement == null || settlement.Status != SettlementStatus.Active) return 0;
            return _config.Terrain(settlement.Terrain).DefenseBonus;
        }

        /// <summary>v1.12：反霸权份额 = 该政权聚落数 / 全球活跃聚落数。</summary>
        private double ShareOfSettlements(WorldState world, int polityId)
        {
            var active = world.Settlements.Where(s => s.Status == SettlementStatus.Active).ToList();
            int total = active.Count;
            if (total == 0) return 0;
            return active.Count(s => s.PolityId == polityId) / (double)total;
        }

        private bool IsCommonThreatAlly(WorldState world, Polity a, Polity b)
        {
            foreach (var heg in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id))
            {
                if (heg.Id == a.Id || heg.Id == b.Id) continue;
                if (ShareOfSettlements(world, heg.Id) > 0.30
                    && AreAdjacent(world, a.Id, heg.Id) && AreAdjacent(world, b.Id, heg.Id))
                    return true;
            }
            return false;
        }

        private double SelfConfidence(WorldState world, Polity self, int year)
        {
            double m = 1.0;
            bool longPeace = !self.LastWarEndYear.HasValue ? year >= 10
                : year - self.LastWarEndYear.Value >= 10;
            if (longPeace) m *= 1.08;
            if (self.LastDefeatYear.HasValue && year - self.LastDefeatYear.Value <= 10) m *= 0.90;
            if (self.WarExhaustion >= 50) m *= 0.90;
            return m;
        }

        /// <summary>7.5.6.3：对目标政权按“假设忠诚 60”估算的兵力（不读真实忠诚；被占领省计 0）。</summary>
        public double EstimateBaseStrength(WorldState world, int polityId)
        {
            double total = 0;
            foreach (var s in world.Settlements.Where(x => x.Status == SettlementStatus.Active
                && x.PolityId == polityId).OrderBy(x => x.Id))
            {
                if (s.OccupiedByPolityId.HasValue && s.OccupiedByPolityId.Value != polityId) continue;
                total += Math.Floor(s.Population * _conf.MilitaryPopulationRate * 60 / 100.0);
            }
            return total;
        }

        private List<int> SelfSideIds(WorldState world, Polity self)
        {
            var ids = new List<int> { self.Id };
            foreach (var vassal in VassalsOf(world, self.Id)) ids.Add(vassal.Id);
            return ids;
        }

        public double EstimateEnemyStrength(WorldState world, Polity self, Polity target, int year)
        {
            double baseEst = EstimateBaseStrength(world, target.Id);
            PolityRelation rel = GetRelation(world, self.Id, target.Id);
            bool adjacent = AreAdjacent(world, self.Id, target.Id);
            int lagYears = rel.TradeAgreement || rel.Alliance ? 2 : adjacent ? 6 : 10;
            PolityIntel intel = world.PolityIntel.FirstOrDefault(i => i.PolityId == self.Id
                && i.TargetPolityId == target.Id);
            if (intel == null || year - intel.ObservedYear >= lagYears)
            {
                if (intel == null)
                {
                    intel = new PolityIntel { PolityId = self.Id, TargetPolityId = target.Id };
                    world.PolityIntel.Add(intel);
                }
                intel.ObservedYear = year;
                intel.ObservedStrength = baseEst; // 假设忠诚 60 的估算（不读真实忠诚）
            }
            double bias = 0.85 + 0.30 * HashRng.Uniform01(world.Seed, 0, "INTEL_PERSPECTIVE",
                Math.Min(self.Id, target.Id) + ">" + Math.Max(self.Id, target.Id),
                Math.Min(self.Id, target.Id), 0);
            double est = (intel.ObservedStrength > 0 ? intel.ObservedStrength : baseEst) * bias;
            // 目标为宗主：其附庸 100% 随宗主参战（外交跟随宗主），按假设忠诚 60 计入守方。
            foreach (var vassal in VassalsOf(world, target.Id).Where(v => v.Id != self.Id))
                est += EstimateBaseStrength(world, vassal.Id);
            // v1.7 7.5.8：目标为附庸时，宗主以 p_overlord 概率参战，计入守方估计。
            if (target.OverlordPolityId.HasValue)
            {
                Polity overlord = world.Polities.FirstOrDefault(p => p.Id == target.OverlordPolityId.Value
                    && p.Status == PolityStatus.Active);
                if (overlord != null && overlord.Id != self.Id
                    && !HasTruce(world, self.Id, overlord.Id, year)
                    && overlord.WarExhaustion < _conf.OverlordAidExhaustionCap)
                {
                    double relVal = GetRelation(world, overlord.Id, target.Id).Value;
                    double pOverlord = Math.Max(0.1, Math.Min(0.9, 0.4 + relVal / 200.0));
                    est += pOverlord * EstimateBaseStrength(world, overlord.Id);
                }
            }
            foreach (var alliance in world.PolityRelations.Where(r => r.Alliance
                && (r.PolityAId == target.Id || r.PolityBId == target.Id)).OrderBy(r => r.PolityAId))
            {
                int allyId = alliance.PolityAId == target.Id ? alliance.PolityBId : alliance.PolityAId;
                if (allyId == self.Id || allyId == target.Id) continue;
                Polity ally = world.Polities.FirstOrDefault(p => p.Id == allyId && p.Status == PolityStatus.Active);
                if (ally == null) continue;
                if (HasTruce(world, self.Id, ally.Id, year) || ally.WarExhaustion >= 70) continue;
                double relVal = GetRelation(world, target.Id, ally.Id).Value;
                double pAlly = Math.Max(0.1, Math.Min(0.9, 0.4 + relVal / 200.0));
                est += pAlly * EstimateBaseStrength(world, ally.Id);
            }
            return est;
        }

        public double EstimateWarRatio(WorldState world, Polity self, Polity target, int year)
        {
            double selfStrength = MilitaryStrength(world, self.Id) * SelfConfidence(world, self, year);
            foreach (var vassal in VassalsOf(world, self.Id))
                selfStrength += MilitaryStrength(world, vassal.Id) * SelfConfidence(world, self, year);
            double enemy = EstimateEnemyStrength(world, self, target, year);
            return selfStrength / Math.Max(1.0, enemy);
        }

        public double ComputeWarEv(WorldState world, Polity self, Polity target, int year, double estRatio)
        {
            double pEst = Math.Max(0.05, Math.Min(0.95, 0.5 * estRatio));
            // v1.7 7.5.3：只对“可达目标省”求 G；没有任何可达目标省则 EV = 0（不生成宣战候选，避免空转战争）。
            List<int> selfSide = SelfSideIds(world, self);
            // v1.12：目标聚落级——只对可达目标聚落求 G；无任何可达目标聚落则 EV = 0。
            var targetsEv = world.Settlements.Where(s => s.Status == SettlementStatus.Active && s.PolityId == target.Id
                && CanReachSettlementFromSide(world, selfSide, s)).OrderBy(s => s.Id).ToList();
            if (targetsEv.Count == 0) return 0;
            double avgPop = AverageSettlementPopulation(world);
            double bestG = 0;
            foreach (var tgt in targetsEv)
            {
                bool containsCapital = tgt.Id == EffectiveCapitalId(world, target);
                bool sameCulture = tgt.CultureId == self.StateCultureId;
                double g = 0.5 * Math.Min(1, tgt.Population / Math.Max(1, 2 * avgPop))
                    + 0.3 * (sameCulture ? 1 : 0) + 0.2 * (containsCapital ? 1 : 0);
                if (g > bestG) bestG = g;
            }
            int potentialDefenders = world.PolityRelations.Count(r => r.Alliance
                && (r.PolityAId == target.Id || r.PolityBId == target.Id));
            // v1.7 7.5.8：目标为附庸时，宗主可能参战，计入守方威胁。
            if (target.OverlordPolityId.HasValue)
            {
                Polity overlord = world.Polities.FirstOrDefault(p => p.Id == target.OverlordPolityId.Value
                    && p.Status == PolityStatus.Active);
                if (overlord != null && overlord.Id != self.Id
                    && !HasTruce(world, self.Id, overlord.Id, year)
                    && overlord.WarExhaustion < _conf.OverlordAidExhaustionCap)
                    potentialDefenders++;
            }
            double cost = 0.5 * (1 - self.Legitimacy / 100.0) + 0.4 * (self.WarExhaustion / 100.0)
                + 0.3 * Math.Min(1, potentialDefenders / 3.0);
            return pEst * bestG - 0.5 * cost;
        }

        private void AddCasus(WorldState world, int claimant, int target, string type, int year,
            int? targetSettlementId)
        {
            world.CasusBellis.Add(new CasusBelli
            {
                Id = world.NextCasusBelliId++,
                ClaimantPolityId = claimant,
                TargetPolityId = target,
                Type = type,
                CreatedYear = year,
                ExpiresYear = year + _conf.CasusBelliYears,
                Active = true
            });
        }
    }
}
