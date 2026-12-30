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

        /// <summary>P7 5 年语言行政窗口：每政权至多一项新决策（官学/正字法/官方传播/双语）。
        /// v1.13：顶层改为“政权利益账本”——对全部候选算净收益，取最高且为正的一项；都为负则本年不行动。</summary>
        public void RunLanguageAdministration(WorldState world, int year)
        {
            if (world == null || !world.PoliticsEnabled || year % 5 != 0) return;
            var governance = new PolityGovernanceService(_config, _schools);
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active)
                .OrderBy(p => p.Id))
            {
                StopExpiredLanguageActions(world, polity, year);
                if (polity.Legitimacy < 15) continue;
                if (year - polity.LastLanguageAdminYear < 5) continue;

                // 候选账本（只算“可做”的，不可做的返回 None 被忽略）。
                PolityGovernanceService.Proposal suppress = polity.Legitimacy >= 50
                    ? ProposeSuppress(world, polity, year, governance) : null;
                PolityGovernanceService.Proposal delegatePr = ProposeDelegate(world, polity, year, governance);
                PolityGovernanceService.Proposal official = polity.Legitimacy >= 40
                    ? ProposeOfficialSchool(world, polity, year, governance) : null;
                PolityGovernanceService.Proposal ortho = polity.Legitimacy >= 50
                    ? ProposeOrthography(world, polity, year, governance) : null;
                PolityGovernanceService.Proposal media = (polity.Legitimacy >= 50 && year >= Timeline.PrintYear)
                    ? ProposeStateMedia(world, polity, year, governance) : null;
                PolityGovernanceService.Proposal bilingual = polity.Legitimacy >= 40
                    ? ProposeBilingual(world, polity, year, governance) : null;

                PolityGovernanceService.Proposal best = governance.Choose(world, polity, year,
                    _ => suppress, _ => delegatePr, _ => official, _ => ortho, _ => media, _ => bilingual);
                polity.LastGovernanceReason = best.Kind == PolityGovernanceService.GovernanceKind.None
                    ? (best.Why ?? "净收益不足，本年不行动")
                    : "净收益 " + best.Net.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                        + "（收益 " + best.Benefit.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                        + " − 代价 " + best.Cost.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "）";
                if (best.Kind == PolityGovernanceService.GovernanceKind.None) continue;

                bool done = false;
                switch (best.Kind)
                {
                    case PolityGovernanceService.GovernanceKind.Suppress:
                        done = TrySuppression(world, polity, year, best);
                        break;
                    case PolityGovernanceService.GovernanceKind.Delegate:
                        done = TryLanguageDelegation(world, polity, year);
                        break;
                    case PolityGovernanceService.GovernanceKind.OfficialSchool:
                        done = StartOfficialSchool(world, polity, year);
                        break;
                    case PolityGovernanceService.GovernanceKind.Orthography:
                        done = StartOrthography(world, polity, year);
                        break;
                    case PolityGovernanceService.GovernanceKind.StateMedia:
                        done = StartStateMedia(world, polity, year);
                        break;
                    case PolityGovernanceService.GovernanceKind.Bilingual:
                        done = StartBilingual(world, polity, year);
                        break;
                }
                if (!done)
                {
                    // 落地失败（条件在算账后不满足）：不强行改选，留给下一个 5 年窗口。
                    polity.LastGovernanceReason += "（条件未满足，未执行）";
                }
            }
        }

        // ---------- v1.13：把“可做候选”算成账本 Proposal ----------

        private PolityGovernanceService.Proposal ProposeSuppress(WorldState world, Polity polity, int year,
            PolityGovernanceService governance)
        {
            if (world.Events.Any(e => e.Year == year && e.EventType == "CANON_ADOPTED" && e.PolityId == polity.Id)) return null;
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
                        && !TreatyMath.HasOpenSchoolObligation(world, polity.Id, x.School.Id, year)
                        // v1.13：7.9.4 镇压门槛——该派在本聚落运行与官方标准冲突的行动，或当地语言认同 ≥60。
                        // 顺化讲学/保育/通译 本身不构成冲突；否则政权会无差别查封所有有院舍的学派。
                        && (PolityGovernanceService.HasConflictingAction(world, x.School.Id, settle.Id)
                            || settle.LanguageIdentity >= 60.0))
                    .OrderByDescending(x => x.Support).ThenBy(x => x.School.Id).ToList();
                if (candidates.Count == 0) continue;
                var target = candidates[0];
                double benefit, cost;
                double net = governance.SuppressNet(world, polity, target.School, settle, out benefit, out cost);
                if (net <= 0) continue;
                return new PolityGovernanceService.Proposal
                {
                    Kind = PolityGovernanceService.GovernanceKind.Suppress,
                    Net = net, Benefit = benefit, Cost = cost,
                    TargetSettlementId = settle.Id, TargetSchoolId = target.School.Id
                };
            }
            return null;
        }

        private PolityGovernanceService.Proposal ProposeDelegate(WorldState world, Polity polity, int year,
            PolityGovernanceService governance)
        {
            var schoolConf = _config.Balance.School;
            if (schoolConf == null) return null;
            foreach (var settle in world.Settlements.Where(p => p.PolityId == polity.Id
                    && p.LinguisticIntegration < 0.55 && !p.OccupiedByPolityId.HasValue)
                .OrderBy(p => p.LinguisticIntegration).ThenBy(p => p.Id))
            {
                if (world.LanguageCommissions.Any(c => c.PolityId == polity.Id && c.SettlementId == settle.Id
                        && c.Type == CommissionTypeCode.LanguageDelegation && c.Active && c.EndYear > year))
                    continue;
                if (world.AppointmentOffers.Any(o => o.PolityId == polity.Id && o.SettlementId == settle.Id
                        && o.State == "Pending"))
                    continue;
                var candidates = world.Schools.Where(s => s.Status == SchoolStatus.Active
                        && s.Standing >= schoolConf.AppointmentMinStanding)
                    .Where(s => world.Houses.Any(h => h.SchoolId == s.Id && h.State != HouseState.Destroyed
                            && world.Settlements.Any(x => x.Id == h.SettlementId && x.PolityId == polity.Id))
                        || SupportInPolity(world, s.Id, polity.Id) >= schoolConf.AppointmentMinSupport)
                    .OrderBy(s => s.Id).ToList();
                foreach (var school in candidates)
                {
                    double benefit, cost;
                    double net = governance.DelegateNet(world, polity, school, settle, out benefit, out cost);
                    if (net <= 0) continue;
                    return new PolityGovernanceService.Proposal
                    {
                        Kind = PolityGovernanceService.GovernanceKind.Delegate,
                        Net = net, Benefit = benefit, Cost = cost,
                        TargetSettlementId = settle.Id, TargetSchoolId = school.Id
                    };
                }
            }
            return null;
        }

        private PolityGovernanceService.Proposal ProposeOfficialSchool(WorldState world, Polity polity, int year,
            PolityGovernanceService governance)
        {
            if (world.PolityLanguageActions.Count(a => a.State == PolityLanguageActionState.Active
                && a.Type == PolityLanguageActionType.OfficialSchool && a.PolityId == polity.Id) >= 3) return null;
            var standard = world.Settlements.FirstOrDefault(s => s.Id == polity.OfficialStandardSettlementId);
            if (standard == null) return null;
            PolityGovernanceService.Proposal best = null;
            foreach (var candidate in world.Settlements.Where(p => p.PolityId == polity.Id
                && p.AutonomyLevel < 2
                && !world.PolityLanguageActions.Any(a => a.State == PolityLanguageActionState.Active
                    && a.Type == PolityLanguageActionType.OfficialSchool && a.TargetSettlementId == p.Id)))
            {
                double match = OfficialMatchRate(world, candidate, standard);
                double score = 0.40 * (1 - candidate.LinguisticIntegration) + 0.30 * (1 - match);
                if (score < 0.35) continue;
                double benefit, cost;
                double net = governance.OfficialSchoolNet(world, polity, candidate, out benefit, out cost);
                if (net <= 0) continue;
                if (best == null || net > best.Net)
                    best = new PolityGovernanceService.Proposal
                    {
                        Kind = PolityGovernanceService.GovernanceKind.OfficialSchool,
                        Net = net, Benefit = benefit, Cost = cost,
                        TargetSettlementId = candidate.Id
                    };
            }
            return best;
        }

        private PolityGovernanceService.Proposal ProposeOrthography(WorldState world, Polity polity, int year,
            PolityGovernanceService governance)
        {
            if (world.PolityLanguageActions.Any(a => a.State == PolityLanguageActionState.Active
                && a.Type == PolityLanguageActionType.Orthography && a.PolityId == polity.Id)) return null;
            var standard = world.Settlements.FirstOrDefault(s => s.Id == polity.OfficialStandardSettlementId);
            if (standard == null) return null;
            var settlementGroup = world.Settlements.Where(p => p.PolityId == polity.Id).OrderBy(p => p.Id).ToList();
            if (settlementGroup.Count == 0) return null;
            int differing = 0;
            foreach (var unit in settlementGroup)
            {
                bool any = world.Meanings.Where(m => m.IsCore).Any(meaning =>
                {
                    var source = world.Lexicon.FirstOrDefault(e => e.SettlementId == standard.Id && e.MeaningId == meaning.Id);
                    return source != null && world.Lexicon.Any(e => e.SettlementId == unit.Id
                        && e.MeaningId == meaning.Id && e.CurrentForm != source.CurrentForm);
                });
                if (any) differing++;
            }
            if (differing / (double)settlementGroup.Count < 0.30) return null;
            double benefit, cost;
            double net = governance.OrthographyNet(world, polity, out benefit, out cost);
            if (net <= 0) return null;
            return new PolityGovernanceService.Proposal
            {
                Kind = PolityGovernanceService.GovernanceKind.Orthography,
                Net = net, Benefit = benefit, Cost = cost, TargetSettlementId = standard.Id
            };
        }

        private PolityGovernanceService.Proposal ProposeStateMedia(WorldState world, Polity polity, int year,
            PolityGovernanceService governance)
        {
            if (world.PolityLanguageActions.Any(a => a.State == PolityLanguageActionState.Active
                && a.Type == PolityLanguageActionType.StateMedia && a.PolityId == polity.Id)) return null;
            var standard = world.Settlements.FirstOrDefault(s => s.Id == polity.OfficialStandardSettlementId);
            if (standard == null) return null;
            double benefit, cost;
            double net = governance.StateMediaNet(world, polity, out benefit, out cost);
            if (net <= 0) return null;
            return new PolityGovernanceService.Proposal
            {
                Kind = PolityGovernanceService.GovernanceKind.StateMedia,
                Net = net, Benefit = benefit, Cost = cost, TargetSettlementId = EffectiveCapitalId(world, polity)
            };
        }

        private PolityGovernanceService.Proposal ProposeBilingual(WorldState world, Polity polity, int year,
            PolityGovernanceService governance)
        {
            if (world.PolityLanguageActions.Count(a => a.State == PolityLanguageActionState.Active
                && a.Type == PolityLanguageActionType.BilingualAdmin && a.PolityId == polity.Id) >= 2) return null;
            PolityGovernanceService.Proposal best = null;
            foreach (var unit in world.Settlements.Where(p => p.PolityId == polity.Id
                && p.LinguisticIntegration < 0.55 && !p.OccupiedByPolityId.HasValue
                && !world.PolityLanguageActions.Any(a => a.State == PolityLanguageActionState.Active
                    && a.Type == PolityLanguageActionType.BilingualAdmin && a.TargetSettlementId == p.Id)))
            {
                double benefit, cost;
                double net = governance.BilingualNet(world, polity, unit, out benefit, out cost);
                if (net <= 0) continue;
                if (best == null || net > best.Net)
                    best = new PolityGovernanceService.Proposal
                    {
                        Kind = PolityGovernanceService.GovernanceKind.Bilingual,
                        Net = net, Benefit = benefit, Cost = cost, TargetSettlementId = unit.Id
                    };
            }
            return best;
        }

        private bool TrySuppression(WorldState world, Polity polity, int year, PolityGovernanceService.Proposal proposal)
        {
            // v1.13 修复：执行必须用账本选中的目标（Proposal.TargetSettlementId / TargetSchoolId）。
            // 旧实现重新扫描聚落、只按“支持≥30 且有院舍”取支持最高者，既不看冲突/认同门槛、也不看净收益，
            // 会出现“账本选甲、执行却查封乙”甚至绕开门槛的执行偏差。
            if (proposal == null || proposal.TargetSettlementId == 0 || proposal.TargetSchoolId == 0) return false;
            if (world.Events.Any(e => e.Year == year && e.EventType == "CANON_ADOPTED"
                && e.PolityId == polity.Id)) return false;
            Settlement settle = world.Settlements.FirstOrDefault(p => p.Id == proposal.TargetSettlementId
                && p.PolityId == polity.Id && p.AutonomyLevel < 2 && !p.OccupiedByPolityId.HasValue);
            if (settle == null) return false;
            if (world.PolityLanguageActions.Any(a => a.Type == PolityLanguageActionType.Suppress
                && a.TargetSettlementId == settle.Id && a.StartYear > year - 5)) return false;
            School targetSchool = world.Schools.FirstOrDefault(s => s.Id == proposal.TargetSchoolId
                && s.Status == SchoolStatus.Active && s.Id != polity.AdoptedSchoolId);
            if (targetSchool == null) return false;
            var targetHouses = world.Houses.Where(h => h.SchoolId == targetSchool.Id
                && h.SettlementId == settle.Id && h.State != HouseState.Destroyed).ToList();
            if (targetHouses.Count == 0) return false;
            double support = SupportInSettlement(world, targetSchool.Id, settle.Id);
            if (support < 30) return false;
            if (TreatyMath.HasOpenSchoolObligation(world, polity.Id, targetSchool.Id, year)) return false;

            var action = new PolityLanguageAction
            {
                Id = world.NextLanguageActionId++,
                PolityId = polity.Id,
                Type = PolityLanguageActionType.Suppress,
                TargetSettlementId = settle.Id,
                TargetSchoolId = targetSchool.Id,
                StartYear = year,
                State = PolityLanguageActionState.Active,
                AnnualLegitimacyCost = 0
            };
            world.PolityLanguageActions.Add(action);
            polity.LastLanguageAdminYear = year;
            polity.Legitimacy = Math.Max(0, polity.Legitimacy - 5);
            foreach (var house in targetHouses)
            {
                house.WarningYear = year;
                house.PendingSeizureYear = year + 1;
            }
            // v1.13：镇压有到期（8 年）；到期后自动解除并重新接纳该派，避免“一查永查”。
            if (polity.SuppressionExpiryYear == null) polity.SuppressionExpiryYear = new Dictionary<int, int>();
            polity.SuppressionExpiryYear[targetSchool.Id] = year + 8;
            if (!polity.SuppressedSchoolIds.Contains(targetSchool.Id))
                polity.SuppressedSchoolIds.Add(targetSchool.Id);
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "SUPPRESSION_WARNING",
                Title = polity.Name + " 拟查封 " + targetSchool.Name + "（" + settle.Name + "）",
                Description = "一年应对窗口；次年执行查封。政权接纳度 −15",
                PolityId = polity.Id,
                SettlementId = settle.Id
            });
            _schools.ChangePolityRelation(world, targetSchool.Id, polity.Id, -15, year, "政权拟查封该派");
            return true;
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
                    // v1.13：扩建中的院舍被查封 → 扩建中止，不保留 UpgradeToType。
                    house.UpgradeToType = null;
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
                    Description = "院舍被查封；名望 −5；支持 −3",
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
                Title = polity.Name + " 启动语言行政：" + LanguageActionName(type),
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
                // v1.13：镇压到期自动解除——不再“一查永查”，政权可重新接纳该派。
                ExpireSuppressions(world, polity, year);
                double cost = world.PolityLanguageActions.Where(a => a.PolityId == polity.Id
                    && a.State == PolityLanguageActionState.Active).Sum(a => a.AnnualLegitimacyCost);
                // v1.13：整饬吏治 → 语言行政正统性成本 × policyReformAdminRatio（吏治清明，行政开支更省）
                if (cost > 0 && polity.ActivePolicy == PolicyReform) cost *= _conf.PolicyReformAdminRatio;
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
                            GainLegitimacy(world, polity, 2.0 * OfficialSchoolPolicyMul(polity),
                                "LANGUAGE_BENEFIT_OFFICIAL_SCHOOL", "官学见效", year);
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

        /// <summary>v1.13：镇压到期自动解除。写入 SuppressionExpiryYear 的派到期后从 SuppressedSchoolIds 移除并写事件。</summary>
        private void ExpireSuppressions(WorldState world, Polity polity, int year)
        {
            if (polity.SuppressionExpiryYear == null || polity.SuppressionExpiryYear.Count == 0) return;
            foreach (var kv in polity.SuppressionExpiryYear.OrderBy(k => k.Key).ToList())
            {
                if (kv.Value > year) continue;
                int schoolId = kv.Key;
                polity.SuppressionExpiryYear.Remove(schoolId);
                if (polity.SuppressedSchoolIds.Remove(schoolId))
                {
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "SUPPRESSION_LIFTED",
                        Title = polity.Name + " 解除对 " + (world.Schools.FirstOrDefault(s => s.Id == schoolId)?.Name ?? "学派") + " 的镇压",
                        Description = "镇压到期，重新接纳该派",
                        PolityId = polity.Id,
                        PayloadJson = "{\"schoolId\":" + schoolId + "}"
                    });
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

        /// <summary>v1.13：整饬吏治下官学见效奖励倍率（policyOfficialSchoolRatio），其余为 1。</summary>
        private double OfficialSchoolPolicyMul(Polity polity)
        {
            return polity != null && polity.ActivePolicy == PolicyReform ? _conf.PolicyOfficialSchoolRatio : 1.0;
        }

        public static string PolicyDisplayName(string code)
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

        public static string PolicyDescription(string code)
        {
            switch (code)
            {
                case PolicyRitual: return "正统性 +0.5/年；施行当年忠诚 +4，此后 0.4/年；兵力 ×0.90";
                case PolicyRelief: return "忠诚 +0.4/年；紧张 −0.02/年；独立进度停滞；兵力 ×0.85";
                case PolicyRearm: return "兵力 ×1.15；战争疲惫 +5/年（少 +1）；正统性 −0.2/年；忠诚 −0.3/年；紧张 +0.04/年";
                case PolicyReform: return "正统性 +0.5/年；紧张 −0.01/年；语言行政成本 ×0.5；官学效果 ×0.7；忠诚 −0.15/年；兵力 ×0.97";
                default: return "";
            }
        }

        /// <summary>语言行政类型的中文名（事件标题用，避免把枚举英文直接显示给玩家）。</summary>
        private static string LanguageActionName(PolityLanguageActionType type)
        {
            switch (type)
            {
                case PolityLanguageActionType.OfficialSchool: return "官学";
                case PolityLanguageActionType.Orthography: return "正字法";
                case PolityLanguageActionType.StateMedia: return "官方传播";
                case PolityLanguageActionType.BilingualAdmin: return "双语行政";
                case PolityLanguageActionType.Suppress: return "镇压";
                default: return "语言行政";
            }
        }

        private static string CulturalPolicyName(CulturalPolicy policy)
        {
            switch (policy)
            {
                case CulturalPolicy.Assimilate: return "同化";
                case CulturalPolicy.Plural: return "多元";
                default: return "中立";
            }
        }

        private static string DiplomacyTypeName(string type)
        {
            switch (type)
            {
                case "ALLIANCE": return "同盟";
                case "TRADE": return "通商";
                case "CULTURE_PACT": return "文化协定";
                default: return "协定";
            }
        }

        private static string WarSideName(string side)
        {
            switch ((side ?? "").ToLowerInvariant())
            {
                case "attacker": return "进攻方";
                case "defender": return "防守方";
                default: return string.IsNullOrEmpty(side) ? "交战方" : side;
            }
        }

        /// <summary>v1.13：国策对兵力的倍率（取自 balance.politics.policyRearmMilitaryMul）。</summary>
        private double PolicyMilitaryMul(string code)
        {
            return code == PolicyRearm ? _conf.PolicyRearmMilitaryMul : code == PolicyRitual ? 0.90
                : code == PolicyRelief ? 0.85 : code == PolicyReform ? 0.97 : 1.0;
        }

        /// <summary>
        /// v1.12 补丁：每 10 年一次政权国策窗口（7.7.9）。同一时间只维持 1 项国策 10 年；
        /// 候选：不施行 / 国典巡狩 / 轻徭薄赋 / 整军经武 / 整饬吏治，按 7.7.1 HIGH 档抽样。
        /// </summary>
        public void RunPoliticalPolicies(WorldState world, int year)
        {
            if (world == null || !world.PoliticsEnabled) return;
            // v1.13：国策窗口不再是“逢 10 年才看”——任期内（PolicyEndYear 之前）维持不动，
            // 期满或从未施行时，在任意 5 年倍数的行政窗口（year % 5 == 0）可以重选；切换受 policySwitchCooldownYears 冷却限制。
            if (year % 5 != 0) return;
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id).ToList())
            {
                // 任期未满：维持现任国策；已到期：当期届满，国策清空，待本窗口重选。
                if (!string.IsNullOrEmpty(polity.ActivePolicy) && year < polity.PolicyEndYear) continue;
                if (!string.IsNullOrEmpty(polity.ActivePolicy) && year >= polity.PolicyEndYear)
                {
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "POLICY_EXPIRED",
                        Title = polity.Name + " 国策 " + PolicyDisplayName(polity.ActivePolicy) + " 任期届满",
                        Description = PolicyDisplayName(polity.ActivePolicy),
                        PolityId = polity.Id
                    });
                    polity.ActivePolicy = "";
                }
                // 切换冷却：距离上次施行/续任不足 policySwitchCooldownYears 的，本窗口不得新立或改施国策（静观）。
                bool canSwitch = string.IsNullOrEmpty(polity.LastPolicyCode)
                    || year - polity.LastPolicyYear >= _conf.PolicySwitchCooldownYears;
                bool canEnact = polity.Legitimacy >= _conf.PolicyMinLegitimacy;
                var members = world.Settlements.Where(s => s.Status == SettlementStatus.Active
                    && s.PolityId == polity.Id).OrderBy(s => s.Id).ToList();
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
                // 门槛与冷却：不满足落地条件的国策不可选（Legal=false）：
                // 正统性 < policyMinLegitimacy 时不得新立国策；距离上次换策不足冷却时不得改施他策。
                // v1.13 实施细则：正统性不足或处于切换冷却期内时，不得新立/改施国策（只能静观）；
                // 冷却期满后（year - LastPolicyYear ≥ policySwitchCooldownYears）才可在窗口重选。
                foreach (var c in candidates)
                {
                    if (c.ActionCode == "NONE") continue;
                    c.Legal = canEnact && canSwitch;
                }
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
                if (chosen == "NONE")
                {
                    continue;
                }
                bool isSwitch = !string.IsNullOrEmpty(polity.LastPolicyCode) && polity.LastPolicyCode != chosen;
                string previous = polity.LastPolicyCode ?? "";
                polity.ActivePolicy = chosen;
                polity.PolicyEndYear = year + _conf.PolicyTermYears;
                polity.LastPolicyYear = year;
                polity.LastPolicyCode = chosen;
                if (isSwitch && !string.IsNullOrEmpty(previous))
                {
                    // 换策的过渡代价：全国忠诚 −2、正统性 −2（一次性）；任期届满重选同策不算换策。
                    foreach (var st in members)
                        st.PoliticalLoyalty = Math.Max(0.0, st.PoliticalLoyalty - 2.0);
                    polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 2.0);
                }
                if (chosen == PolicyRitual)
                {
                    foreach (var st in members)
                        st.PoliticalLoyalty = Math.Min(100.0, st.PoliticalLoyalty + _conf.PolicyRitualFirstGain);
                }
                else if (chosen == PolicyRearm)
                {
                    // 整军经武：立策当年全国战争疲惫 −10（一次性），并按年 −0.2 正统性（见 ApplyPolicyLegitimacy）
                    polity.WarExhaustion = Math.Max(0, polity.WarExhaustion - 10);
                }
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "POLICY_ENACTED",
                    Title = polity.Name + " 施行国策：" + PolicyDisplayName(chosen),
                    Description = PolicyDisplayName(chosen) + "：" + PolicyDescription(chosen),
                    PolityId = polity.Id,
                    PayloadJson = "{\"policy\":\"" + chosen + "\",\"endYear\":" + polity.PolicyEndYear + "}"
                });
            }
        }

        /// <summary>v1.12 补丁：国策每年正统性流（恢复/扣减之前结算）；v1.13：数值取自配置。</summary>
        private void ApplyPolicyLegitimacy(Polity polity)
        {
            if (polity == null || string.IsNullOrEmpty(polity.ActivePolicy)) return;
            if (polity.ActivePolicy == PolicyRitual)
                polity.Legitimacy = Math.Min(100.0, polity.Legitimacy + 0.5);
            else if (polity.ActivePolicy == PolicyReform)
                polity.Legitimacy = Math.Min(100.0, polity.Legitimacy + _conf.PolicyReformLegitimacy);
            else if (polity.ActivePolicy == PolicyRearm)
                polity.Legitimacy = Math.Max(0.0, polity.Legitimacy + _conf.PolicyRearmLegitimacy);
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
            // v1.12 修订：首都自治规则（有首都=0、被占=1、非首都=1），每年兜底统一一次。
            foreach (var autPol in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id).ToList())
                ApplyCapitalAutonomy(world, autPol);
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
                // v1.12 补丁：国策对聚落 Tension 的每年修正；v1.13：数值取自配置
                if (owner.ActivePolicy == PolicyRelief)
                    st.Tension = Math.Max(0.0, st.Tension - _conf.PolicyReliefTension);
                else if (owner.ActivePolicy == PolicyRearm)
                    st.Tension = Math.Min(1.0, st.Tension + _conf.PolicyRearmTension);
                else if (owner.ActivePolicy == PolicyReform)
                    st.Tension = Math.Max(0.0, st.Tension - _conf.PolicyReformTension);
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
            // 双方首都均为自治 0 级；失去首都身份的聚落回到普通 1 级。
            ApplyCapitalAutonomy(world, polity);
            ApplyCapitalAutonomy(world, newPolity);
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

        /// <summary>
        /// v1.12 修订：首都自治规则（统一出口，所有改 AutonomyLevel 后调用）——
        /// 仍存在的首都（法理首都 CapitalSettlementId + 有效临时首都 TemporaryCapitalSettlementId）
        /// 默认为自治 0 级且不能改变；被敌方占领时降为 1 级，光复/撤销后回到 0 级；
        /// 不再担任首都者（迁都后的原首都、被撤销的临时首都）恢复普通 1 级（被占领的也保持 1 级）。
        /// 只处理“仍属于本政权且存活”的聚落；已割让/被吞并的聚落不在本政权名下，不在此处理。
        /// </summary>
        public static void ApplyCapitalAutonomy(WorldState world, Polity polity)
        {
            if (polity == null || world == null) return;
            foreach (Settlement st in world.Settlements)
                if (st.Status == SettlementStatus.Active && st.PolityId == polity.Id && st.AutonomyLevel == 0)
                    st.AutonomyLevel = 1;
            if (polity.Status != PolityStatus.Active) return;
            var seats = new HashSet<int>();
            if (polity.CapitalSettlementId > 0) seats.Add(polity.CapitalSettlementId);
            if (polity.TemporaryCapitalSettlementId.HasValue) seats.Add(polity.TemporaryCapitalSettlementId.Value);
            foreach (Settlement st in world.Settlements)
            {
                if (st.Status != SettlementStatus.Active || st.PolityId != polity.Id || !seats.Contains(st.Id)) continue;
                st.AutonomyLevel = IsSeatOccupiedByEnemy(st, polity.Id) ? 1 : 0;
            }
        }

        private static bool IsSeatOccupiedByEnemy(Settlement st, int polityId)
        {
            return st.OccupiedByPolityId.HasValue && st.OccupiedByPolityId.Value != polityId;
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
                    ApplyCapitalAutonomy(world, polity);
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
            ApplyCapitalAutonomy(world, polity);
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
            // 新政权首都（cap）应为自治 0 级；其余成员保持普通 1 级。
            ApplyCapitalAutonomy(world, successor);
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
                // v1.12 补丁：国策每年忠诚修正（计入单年 |Δ|≤1.5 封顶）；v1.13：数值取自配置
                if (polity.ActivePolicy == PolicyRelief)
                    settlement.PoliticalLoyalty = Math.Min(100.0, settlement.PoliticalLoyalty + _conf.PolicyReliefLoyalty);
                else if (polity.ActivePolicy == PolicyRearm)
                    settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty + _conf.PolicyRearmLoyalty);
                else if (polity.ActivePolicy == PolicyReform)
                    settlement.PoliticalLoyalty = Math.Max(0.0, settlement.PoliticalLoyalty + _conf.PolicyReformLoyalty);
                else if (polity.ActivePolicy == PolicyRitual)
                    settlement.PoliticalLoyalty = Math.Min(100.0, settlement.PoliticalLoyalty + _conf.PolicyRitualLoyalty);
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
                            Description = "迁徙；不附带政治忠诚 +10",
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

    public void RunCultureReview(WorldState world, int year, bool force = false)
    {
        if (world == null || !world.PoliticsEnabled || (!force && year % 10 != 0))
        {
            return;
        }
        foreach (Polity polity in from p in world.Polities
            where p.Status == PolityStatus.Active
            orderby p.Id
            select p)
        {
            // v1.13：游说成功标记在每个政权的文化复盘开始时先消费（快照），
            // 否则无国家学派可立时循环 early continue 会让标记残留。
            var lobbySnapshot = world.SchoolLobbies.Where(l => l.PolityId == polity.Id && l.PendingSuccess)
                .Select(l => l.SchoolId).ToList();
            foreach (var lobby in world.SchoolLobbies.Where(l => l.PolityId == polity.Id && l.PendingSuccess))
                lobby.PendingSuccess = false;
            // v1.13：游说成功 → 该政权在本次 10 年复盘给该派发“讲学许可”（LECTURING_PERMIT，10 年）：
            // 期限内本派在该政权境内顺化讲学与建舍无需其他许可（6.6）。已有生效许可不重复发。
            foreach (int lobbySchoolId in lobbySnapshot)
            {
                School lobbySchool = world.Schools.FirstOrDefault(s => s.Id == lobbySchoolId && s.Status == SchoolStatus.Active);
                if (lobbySchool == null) continue;
                bool hasPermit = world.LanguageCommissions.Any(c => c.SchoolId == lobbySchoolId && c.PolityId == polity.Id
                    && c.Type == CommissionTypeCode.LecturingPermit && c.Active && c.EndYear > year);
                if (hasPermit) continue;
                world.LanguageCommissions.Add(new LanguageCommission
                {
                    Id = world.NextCommissionId++,
                    SchoolId = lobbySchoolId,
                    PolityId = polity.Id,
                    SettlementId = 0,
                    Type = CommissionTypeCode.LecturingPermit,
                    StartYear = year,
                    EndYear = year + 10,
                    Active = true,
                    Fulfilled = false,
                    Source = "LOBBY"
                });
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "LECTURING_PERMIT_GRANTED",
                    Title = polity.Name + " 向 " + lobbySchool.Name + " 发出讲学许可（10 年）",
                    Description = "游说成功：期限内本派在该政权境内顺化讲学与建舍无需其他许可",
                    PolityId = polity.Id,
                    PayloadJson = "{\"schoolId\":" + lobbySchoolId + "}"
                });
            }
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
                    Title = polity.Name + " 文化政策改为 " + CulturalPolicyName(culturalPolicy),
                    PolityId = polity.Id
                });
            }
            EvaluateStateSchool(world, polity, year, list, num);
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
                    ReleaseVassal(world, vassal, overlord, year, _conf.VassalIndepTruceYears, "宗主保护失效", 0);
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

    private void ReleaseVassal(WorldState world, Polity vassal, Polity overlord, int year, int truceYears, string reason, int warId = 0)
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
            PolityId = vassal.Id,
            PayloadJson = "战争#" + warId
        });
    }

    // ====================== v1.13 国家学派（State School） ======================
    //
    // 模型取代旧的“采经典”（AdoptionScore 打分 → 候选 → 抽样）。
    //   · 政权对每个满足“立教条件”的学派候选，按“政权会得到的好处”排序，取最优一个立为国家学派；
    //   · 国家学派有任期，每 20 年续期一次，不满足条件则失效；可换派但代价大（20 年冷却、正统性 −10）。
    //   · 无抽签：要么满足条件，要么不满足。

    private const int StateSchoolRenewYears = 20;
    private const int StateSchoolSwitchCooldownYears = 20;

    private void EvaluateStateSchool(WorldState world, Polity polity, int year, List<Settlement> members, double polityPopulation)
    {
        // 1) 已有国家学派：先看它是否还站得住（失效/换派评估）。
        School incumbent = polity.AdoptedSchoolId.HasValue
            ? world.Schools.FirstOrDefault(x => x.Id == polity.AdoptedSchoolId.Value) : null;
        double incumbentShare = incumbent != null ? SupportShareInPolity(world, incumbent.Id, polity, members, polityPopulation) : 0.0;
        // 失效条件：学派不在册 / 名望跌破 30 / 境内支持占比 < 0.05 / 被镇压。
        if (incumbent != null && (incumbent.Status != SchoolStatus.Active
            || incumbent.Standing < 30.0 || incumbentShare < 0.05
            || (polity.SuppressedSchoolIds != null && polity.SuppressedSchoolIds.Contains(incumbent.Id))))
        {
            string why = incumbent.Status != SchoolStatus.Active ? "学派已不在册"
                : incumbent.Standing < 30.0 ? "名望跌破 30"
                : incumbentShare < 0.05 ? "境内支持占比跌破 5%" : "被镇压";
            LostStateSchool(world, polity, incumbent, year, why);
            incumbent = null;
            incumbentShare = 0.0;
        }

        // 2) 期满续期（v1.13 修复：先于换派评估。旧实现只有“没有任何其他够格学派”时才走续期分支，
        // 场上一旦出现别的够格学派，续期就被跳过、直接进换派比较（多数不足 1.25 倍 → return），
        // 导致 STATE_SCHOOL_RENEWED 少发、StateSchoolReviewYear 永不推进。现在只要条件仍满足就按时续期，
        // 同时把官方标准范本刷新到国家学派的当前经典版本（国家学派是官方标准来源）。）
        if (incumbent != null && polity.StateSchoolSince < year && year >= polity.StateSchoolReviewYear)
        {
            polity.StateSchoolReviewYear = year + StateSchoolRenewYears;
            CanonVersion renewedCanon = _schools.GetCurrentCanon(world, incumbent.Id);
            if (renewedCanon != null) polity.AdoptedCanonVersion = renewedCanon.Version;
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "STATE_SCHOOL_RENEWED",
                Title = polity.Name + " 续期国家学派：" + incumbent.Name,
                Description = "任期满 " + StateSchoolRenewYears + " 年，条件仍满足，续期"
                    + (renewedCanon != null ? "（范本 v" + renewedCanon.Version + "）" : ""),
                PolityId = polity.Id,
                PayloadJson = "{\"schoolId\":" + incumbent.Id + "}"
            });
        }

        // 3) 评估每个“够格立教”的学派，按好处排序（能否换派另由 4) 判定）。
        double bestScore = 0.0;
        School bestSchool = null;
        foreach (School school in world.Schools.Where(x => x.Status == SchoolStatus.Active).OrderBy(x => x.Id))
        {
            if (incumbent != null && school.Id == incumbent.Id) continue;
            if (!CanBeStateSchool(world, polity, school, year, out double score)) continue;
            if (score > bestScore)
            {
                bestScore = score;
                bestSchool = school;
            }
        }

        if (bestSchool == null) return;

        // 4) 已有国家学派但出现了更强的候选 → 评估换派（20 年冷却 + 代价）。
        if (incumbent != null)
        {
            if (polity.LastStateSchoolSwitchYear.HasValue
                && year - polity.LastStateSchoolSwitchYear.Value < StateSchoolSwitchCooldownYears) return;
            // 换派门槛：候选好处要明显高于现任（≥1.25 倍）才换，否则保持现状。
            if (bestScore < StateSchoolScore(world, polity, incumbent) * 1.25) return;
            polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 10.0);
            _schools.ChangePolityRelation(world, incumbent.Id, polity.Id, -10.0, year, "国家学派被换");
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "CANON_ABOLISHED",
                Title = polity.Name + " 废 " + incumbent.Name + " 的国家学派身份",
                Description = "换派代价：正统性 −10，旧派接纳度 −10",
                PolityId = polity.Id,
                PayloadJson = "{\"schoolId\":" + incumbent.Id + "}"
            });
        }
        else
        {
            // 首次设立：一次性正统性成本 −5。
            polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 5.0);
        }

        // 5) 立为国家学派：与镇压互斥、加名望/接纳度、写入任期。
        if (polity.SuppressedSchoolIds != null && polity.SuppressedSchoolIds.Contains(bestSchool.Id))
        {
            polity.SuppressedSchoolIds.Remove(bestSchool.Id);
            if (polity.SuppressionExpiryYear != null) polity.SuppressionExpiryYear.Remove(bestSchool.Id);
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "SUPPRESSION_LIFTED",
                Title = polity.Name + " 因立 " + bestSchool.Name + " 为国家学派而解除对其镇压",
                Description = "国家学派与镇压不可并存",
                PolityId = polity.Id,
                PayloadJson = "{\"schoolId\":" + bestSchool.Id + "}"
            });
        }
        var canon = _schools.GetCurrentCanon(world, bestSchool.Id);
        polity.AdoptedSchoolId = bestSchool.Id;
        // v1.13 修复：写入国家学派的范本版本 → GetOfficialStandardForm 才真正把该派经典当官方标准
        //（旧实现该字段从未赋值，立国后官方标准仍等于首都词库）。
        polity.AdoptedCanonVersion = canon != null ? (int?)canon.Version : null;
        polity.StateSchoolSince = year;
        polity.StateSchoolReviewYear = year + StateSchoolRenewYears;
        if (incumbent != null) polity.LastStateSchoolSwitchYear = year;
        _schools.ChangePolityRelation(world, bestSchool.Id, polity.Id, +25.0, year, "被立为国家学派");
        _schools.ChangeStanding(world, bestSchool, 15.0);
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "STATE_SCHOOL_ESTABLISHED",
            Title = polity.Name + " 立 " + bestSchool.Name + " 为国家学派"
                + (canon != null ? "（范本 v" + canon.Version + "）" : ""),
            Description = "国家学派身份 + 名望 +15；正统性 −5；境内该派每年支持 +0.5（上限 40）",
            PolityId = polity.Id,
            PayloadJson = "{\"schoolId\":" + bestSchool.Id + "}"
        });
    }

    /// <summary>国家学派突然失去：清空身份 + 正统性 −5 + 事件。</summary>
    private void LostStateSchool(WorldState world, Polity polity, School school, int year, string why)
    {
        polity.AdoptedSchoolId = null;
        polity.AdoptedCanonVersion = null;
        polity.StateSchoolSince = 0;
        polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - 5.0);
        world.Events.Add(new WorldEvent
        {
            Id = world.NextEventId++,
            Year = year,
            EventType = "STATE_SCHOOL_LOST",
            Title = polity.Name + " 失去国家学派：" + school.Name + "（" + why + "）",
            Description = "国家学派失效：正统性 −5，重新回到“无国家学派”",
            PolityId = polity.Id,
            PayloadJson = "{\"schoolId\":" + school.Id + "}"
        });
    }

    /// <summary>某学派是否够格被立为国家学派；够格时返回“政权好处分”。</summary>
    private bool CanBeStateSchool(WorldState world, Polity polity, School school, int year, out double score)
    {
        score = 0.0;
        // (a) 接触：境内有未毁院舍，或境内支持人口 ≥ 100。
        bool hasHouse = world.Houses.Any(h => h.SchoolId == school.Id && h.State != HouseState.Destroyed
            && world.Settlements.Any(x => x.Id == h.SettlementId && x.PolityId == polity.Id));
        double supportPop = SupportInPolity(world, school.Id, polity.Id);
        if (!hasHouse && supportPop < 100.0) return false;
        // (b) 名望 ≥ 40；若学派对该政权有正字整理门槛减免，则门槛降低（沿用）。
        double threshold = 40.0;
        var rel = world.SchoolPolityRelations.FirstOrDefault(r => r.SchoolId == school.Id && r.PolityId == polity.Id);
        if (rel != null && rel.StandingThresholdUntilYear >= year)
            threshold = Math.Max(0, threshold - rel.StandingThresholdBonus);
        if (school.Standing < threshold) return false;
        // (c) 接纳度 ≥ 20（合作过、非敌对）。
        if (_schools.PolityRelationValue(world, school.Id, polity.Id) < 20.0) return false;
        // (d) 未被该国镇压；未与该国处于战争。
        if (polity.SuppressedSchoolIds != null && polity.SuppressedSchoolIds.Contains(school.Id)) return false;
        if (polity.IsAtWar) return false;
        // (e) 政权自身条件：正统性 ≥ 50。
        if (polity.Legitimacy < 50.0) return false;
        // (f) 不立“境内占比过小”的学派（至少占该政权总人口 15%）。
        if (SupportShareInPolitySafe(world, school.Id, polity) < 0.15) return false;
        // 好处分：支持占比 × 0.3 + 范本一致率 × 0.2 + 名望 × 0.01 + 倾向度 × 0.5。
        int agree = _schools.CanonAgreementCount(world, school, polity, out int comparable);
        double agreement = comparable > 0 ? agree / (double)comparable : 0.0;
        double inclination = rel != null && rel.CanonAffinityUntilYear >= year ? rel.CanonAffinityBonus : 0.0;
        score = 0.3 * SupportShareInPolitySafe(world, school.Id, polity)
            + 0.2 * agreement
            + 0.01 * school.Standing
            + 0.5 * SchoolService.Clamp(inclination, 0, 0.5);
        return score > 0;
    }

    private double StateSchoolScore(WorldState world, Polity polity, School school)
    {
        int agree = _schools.CanonAgreementCount(world, school, polity, out int comparable);
        double agreement = comparable > 0 ? agree / (double)comparable : 0.0;
        var rel = world.SchoolPolityRelations.FirstOrDefault(r => r.SchoolId == school.Id && r.PolityId == polity.Id);
        double inclination = rel != null && rel.CanonAffinityUntilYear >= world.Year ? rel.CanonAffinityBonus : 0.0;
        return 0.3 * SupportShareInPolitySafe(world, school.Id, polity)
            + 0.2 * agreement
            + 0.01 * school.Standing
            + 0.5 * SchoolService.Clamp(inclination, 0, 0.5);
    }

    private double SupportShareInPolitySafe(WorldState world, int schoolId, Polity polity)
    {
        var members = world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active).ToList();
        double pop = Math.Max(1.0, members.Sum(s => (double)s.Population));
        return SupportShareInPolity(world, schoolId, polity, members, pop);
    }

    /// <summary>某学派在该政权的支持人口占比（0~1）。</summary>
    private double SupportShareInPolity(WorldState world, int schoolId, Polity polity, List<Settlement> members, double polityPopulation)
    {
        if (members == null || members.Count == 0)
        {
            members = world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active).ToList();
        }
        if (polityPopulation <= 0) polityPopulation = Math.Max(1.0, members.Sum(s => (double)s.Population));
        double supportPop = 0.0;
        foreach (var sup in world.SchoolSupports.Where(s => s.SchoolId == schoolId))
        {
            Settlement st = members.FirstOrDefault(x => x.Id == sup.SettlementId);
            if (st != null) supportPop += st.Population * sup.Value / 100.0;
        }
        return Math.Min(1.0, supportPop / polityPopulation);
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
        // v1.13：同文派专属行为（官话推广等）带来的“范本一致率”临时加成（0.2 权重项）。
        double canonBonus = 0.0;
        var spRelation = world.SchoolPolityRelations.FirstOrDefault(r => r.SchoolId == school.Id && r.PolityId == polity.Id);
        if (spRelation != null && spRelation.CanonAffinityUntilYear >= world.Year)
            canonBonus = 0.2 * SchoolService.Clamp(spRelation.CanonAffinityBonus, 0, 0.5);
        return 0.4 * (school.Standing / 100.0) + 0.3 * Math.Min(1.0, num2 / num) + 0.2 * num4 + 0.1 * (double)((flag | flag2) ? 1 : 0) + canonBonus;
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
            // v1.12 修订：复核前先落实首都自治（原都/临时首都 = 0，被占 = 1），避免把被占首都误当普通聚落。
            ApplyCapitalAutonomy(world, polity);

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
            // v1.12 修订：仍存在的首都（原都/临时首都）不能提升；只有被占领的首都（降为 1 级）才可被安抚。
            foreach (var st in members)
            {
                if (st.AutonomyLevel >= 1 && st.AutonomyLevel < 2 && st.AutonomyBufferUntilYear <= year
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
                // 若安抚误落到首都（原都/临时首都），立即收回为 0（被占则 1）。
                ApplyCapitalAutonomy(world, polity);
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
            // 首都（原都/临时首都）自治恒为 0（被占则 1），复核调整后统一收回。
            ApplyCapitalAutonomy(world, polity);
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
                // v1.12 7.10.4：关系无条约时每年向"语言亲缘基线"靠拢 1 点（不再是向 0 靠拢）。
                double baseline = RelationBaseline(world, item2.PolityAId, item2.PolityBId);
                if (item2.Value > baseline)
                    item2.Value = Math.Max(baseline, item2.Value - 1.0);
                else if (item2.Value < baseline)
                    item2.Value = Math.Min(baseline, item2.Value + 1.0);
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

    /// <summary>
    /// v1.12 7.10.4 外交语言亲缘基线：
    ///   基线 = clamp(6 × 同文化圈 + g(双方官方标准源有效互通度), -10, 14)
    ///   g：≥85 → +8；65–84 → +4；45–64 → 0；<45 → −6。
    /// </summary>
    public double RelationBaseline(WorldState world, int polityA, int polityB)
    {
        Polity a = world.Polities.FirstOrDefault(p => p.Id == polityA);
        Polity b = world.Polities.FirstOrDefault(p => p.Id == polityB);
        if (a == null || b == null) return 0.0;
        double v = a.StateCultureId == b.StateCultureId ? 6.0 : 0.0;
        int eff = StandardSourceIntelligibility(world, a, b);
        if (eff >= 85) v += 8.0;
        else if (eff >= 65) v += 4.0;
        else if (eff >= 45) v += 0.0;
        else v += -6.0;
        return Math.Max(-10.0, Math.Min(14.0, v));
    }

    /// <summary>两政权官方标准源（首都）之间的有效互通度（采经典时用经典范本词形，否则用标准源聚落词形）。</summary>
    private int StandardSourceIntelligibility(WorldState world, Polity a, Polity b)
    {
        if (a.AdoptedSchoolId.HasValue && a.AdoptedCanonVersion.HasValue
            || b.AdoptedSchoolId.HasValue && b.AdoptedCanonVersion.HasValue)
        {
            // 采经典：用双方经典范本的 20 个核心词逐词比对
            int same = 0, total = 0;
            foreach (var m in world.Meanings.Where(x => x.IsCore).OrderBy(x => x.Id))
            {
                var fa = _schools.GetOfficialStandardForm(world, a, m.Id);
                var fb = _schools.GetOfficialStandardForm(world, b, m.Id);
                if (fa == null || fb == null) continue;
                total++;
                int len = Math.Max(fa.Form.Length, fb.Form.Length);
                if (len == 0) { same++; continue; }
                int dist = LevenshteinChars(fa.Form, fb.Form);
                if (1.0 - (double)dist / len >= 0.5) same++;
            }
            if (total > 0) return (int)Math.Round(100.0 * same / total);
        }
        Settlement sa = world.Settlements.FirstOrDefault(s => s.Id == a.OfficialStandardSettlementId);
        Settlement sb = world.Settlements.FirstOrDefault(s => s.Id == b.OfficialStandardSettlementId);
        if (sa == null || sb == null) return 0;
        return Effective(world, sa.Id, sb.Id);
    }

    private static int LevenshteinChars(string a, string b)
    {
        if (string.IsNullOrEmpty(a)) return b == null ? 0 : b.Length;
        if (string.IsNullOrEmpty(b)) return a.Length;
        int n = a.Length, m = b.Length;
        var dp = new int[n + 1, m + 1];
        for (int i = 0; i <= n; i++) dp[i, 0] = i;
        for (int j = 0; j <= m; j++) dp[0, j] = j;
        for (int i = 1; i <= n; i++)
            for (int j = 1; j <= m; j++)
                dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1),
                    dp[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return dp[n, m];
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
            Title = a.Name + " 与 " + b.Name + " 缔结" + DiplomacyTypeName(type),
            Description = DiplomacyTypeName(type),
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
            PolityId = attacker.Id,
            PayloadJson = "战争#" + war.Id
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
            Description = "附庸关系 −20；宗主保护义务失效，可触发无血独立与独立战争评估",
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
                    Description = "战争 #" + war.Id + "，阵营 " + WarSideName(side),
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
            Description = "主动方 " + WarSideName(side) + "；目标聚落 #" + target.Id + "（" + target.Name + "），胜差 " + margin.ToString("P0"),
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
        // 新首府自治 0 级；原首府若仍在己方且不再是首都，恢复普通 1 级。
        best.AutonomyLevel = 0;
        if (previous != null && previous.PolityId == polity.Id && previous.AutonomyLevel == 0 && previous.Id != best.Id)
            previous.AutonomyLevel = 1;
        ApplyCapitalAutonomy(world, polity);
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
            if (s >= 40.0)
            {
                SetWinner(war, winner, loser);
                war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "INDEPENDENCE");
                EndWar(world, war, year, WarState.EndedByPeace);
                ReleaseVassal(world, winner, loser, year, 0, "独立战争胜利", war.Id);
                loser.Legitimacy = Math.Max(0.0, loser.Legitimacy - 10.0);
                loser.LastDefeatYear = year;
                GainLegitimacy(world, winner, 5.0, "WAR_VICTORY_INDEPENDENCE", "独立战争胜利", year);
            }
            else
            {
                war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "RETURN");
                EndWar(world, war, year, WarState.EndedByPeace);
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
            SetWinner(war, winner, loser);
            war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "ANNEX");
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
            bool cededTop = CedeAllOccupied(world, winner, loser, occupiedByWinner, year, war.Id);
            if (!world.Settlements.Any(x => x.Status == SettlementStatus.Active && x.PolityId == loser.Id))
            {
                SetWinner(war, winner, loser);
                war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "ANNEX");
                EndWar(world, war, year, WarState.EndedByPeace);
                AnnexPolity(world, winner, loser, year, "全境被占");
                GainLegitimacy(world, winner, 10.0, "WAR_VICTORY_ANNEX", "全境被占灭国", year);
                return true;
            }
            if (cededTop) MarkDefeat(loser, year);
            SetWinner(war, winner, loser);
            if (cededTop) war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "CEDE");
            war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "VASSAL");
            Vassalize(world, war, year, winner, loser);
            GainLegitimacy(world, winner, 10.0, "WAR_VICTORY_VASSALIZE", "附庸化", year);
            return true;
        }
        // 30–74：按实际占领割让全部被占聚落；55–74 另加 1 项语言/文化条款
        int warIdForCede = war.Id;
        bool ceded = CedeAllOccupied(world, winner, loser, occupiedByWinner, year, warIdForCede);
        if (ceded)
        {
            SetWinner(war, winner, loser);
            war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "CEDE");
        }
        bool clauseSigned = false;
        if (s >= 55.0)
        {
            clauseSigned = TrySignClause(world, winner, loser, year, warIdForCede);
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
    private bool CedeAllOccupied(WorldState world, Polity winner, Polity loser, List<Settlement> occupiedByWinner, int year, int warId = 0)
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
        // v1.12：和约割地生成的 SETTLEMENT_CEDED 记 SettlementId/PayloadJson（"战争#ID"），档案层汇总时按战争那一条处理、不再单列。
        string payload = warId > 0 ? "战争#" + warId : null;
        foreach (int id in cededIds.OrderBy(x => x))
        {
            Settlement st = world.Settlements.FirstOrDefault(x => x.Id == id
                && x.Status == SettlementStatus.Active && x.PolityId == loser.Id);
            if (st == null) continue;
            int before = world.Events.Count;
            CedeSettlement(world, st, winner, year);
            for (int k = before; k < world.Events.Count; k++)
            {
                WorldEvent ev = world.Events[k];
                if (ev.EventType == "SETTLEMENT_CEDED" && !ev.SettlementId.HasValue) ev.SettlementId = st.Id;
                if (ev.EventType == "SETTLEMENT_CEDED" && string.IsNullOrEmpty(ev.PayloadJson)) ev.PayloadJson = payload;
            }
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
        war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "RETURN");
        TrySignClause(world, winner, loser, year, war.Id);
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

    private bool TrySignClause(WorldState world, Polity winner, Polity loser, int year, int warId = 0)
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
        SignPeaceTerms(world, winner, loser, year, new List<PeaceClause> { clauseOption.Clause }, warId);
        return true;
    }

    /// <summary>和约附加条款签约事件：warId &gt; 0 时在 Description 前记"战争#ID"，供档案层归并到对应战争。</summary>
    public static string PeaceTermsDescription(int warId, List<PeaceClause> clauses, int endYear)
    {
        string list = string.Join(",", clauses.Select(c => c.Kind));
        return (warId > 0 ? "战争#" + warId + "|" : "") + list + "；持续至第 " + endYear + " 年";
    }

    public Treaty SignPeaceTerms(WorldState world, Polity winner, Polity loser, int year, List<PeaceClause> clauses, int warId = 0)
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
            Description = PeaceTermsDescription(warId, clauses, num),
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
        // v1.12 修订：条款到期/生效后统一收回首都自治（原都/临时首都 = 0，被占 = 1；其余按条款/缓冲）。
        foreach (Polity autPol in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id).ToList())
            ApplyCapitalAutonomy(world, autPol);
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
            SetWinner(war, winner, loser);
            war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "ANNEX");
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
        SetWinner(war, winner, loser);
        war.DeclaredFlag = MergeFlag(war.DeclaredFlag, "VASSAL");
        EndWar(world, war, year, WarState.EndedByPeace);
    }

    /// <summary>合并战争结算标记（VASSAL/RETURN/CEDE/ANNEX…），与执行顺序无关。</summary>
    private static string MergeFlag(string current, string flag)
    {
        if (string.IsNullOrEmpty(flag)) return current;
        if (string.IsNullOrEmpty(current)) return flag;
        return current.IndexOf(flag, StringComparison.Ordinal) >= 0 ? current : current + "," + flag;
    }

    /// <summary>和约结算前记录本场战争的胜方/败方（只写被占或灭国的档），供 WAR_ENDED 汇总结果。</summary>
    private void SetWinner(War war, Polity winner, Polity loser)
    {
        if (war == null || winner == null || loser == null) return;
        war.DeclaredWinnerId = winner.Id;
        war.DeclaredLoserId = loser.Id;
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
            ApplyCapitalAutonomy(world, loser);
        }
        ApplyCapitalAutonomy(world, winner);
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
        // 灭亡政权不再拥有首都：仅把其名下残余聚落恢复为普通 1 级（被占领方吞并的聚落由占领者按口径处理）。
        foreach (Settlement st in world.Settlements.Where(x => x.PolityId == polity.Id && x.Status == SettlementStatus.Active && x.AutonomyLevel == 0))
            st.AutonomyLevel = 1;
        // 被吞并/灭亡后，其他仍存活政权若有聚落被占领或首都变更，统一按其首都规则收回自治 0 级。
        foreach (Polity autPol in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id).ToList())
            ApplyCapitalAutonomy(world, autPol);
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
                    if (participantPolity != null)
                    {
                        UpdateTemporaryCapital(world, participantPolity, year);
                        // v1.12 修订：归还占领后，原都/临时首都恢复自治 0 级。
                        ApplyCapitalAutonomy(world, participantPolity);
                    }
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
            // v1.12：战争结束事件记录本场战争的结算方式、结果与领土变化（战后由 ArchiveService 汇总进「重大事件」）。
            // PayloadJson = 结算方式|胜方国名|败方国名|结算标记|领土变化摘要；白和/僵持无胜方时留空。
            string warFlags = war.DeclaredFlag ?? "";
            string warWinner = "", warLoser = "";
            if (war.DeclaredWinnerId.HasValue)
            {
                Polity w = world.Polities.FirstOrDefault(p => p.Id == war.DeclaredWinnerId.Value);
                Polity l = world.Polities.FirstOrDefault(p => p.Id == war.DeclaredLoserId.GetValueOrDefault());
                warWinner = w != null ? w.Name : "";
                warLoser = l != null ? l.Name : "";
            }
            string outcomeKind, warChanges = "";
            if (warFlags.IndexOf("ANNEX", StringComparison.Ordinal) >= 0)
            {
                outcomeKind = "灭国";
                warChanges = warLoser + "被灭国";
            }
            else if (warFlags.IndexOf("VASSAL", StringComparison.Ordinal) >= 0)
            {
                outcomeKind = "附庸化";
                warChanges = warLoser + "成为附庸";
            }
            else if (warFlags.IndexOf("INDEPENDENCE", StringComparison.Ordinal) >= 0)
            {
                outcomeKind = "独立战争";
                warChanges = warWinner + "独立";
            }
            else
            {
                outcomeKind = war.DeclaredWinnerId == war.AttackerLeaderId ? "进攻方胜"
                    : war.DeclaredWinnerId == war.DefenderLeaderId ? "防守方胜"
                    : warFlags.IndexOf("RETURN", StringComparison.Ordinal) >= 0 ? "白和" : "停战";
            }
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "WAR_ENDED",
                Title = "战争 #" + war.Id + " 结束: " + state,
                Description = "战争分数 " + war.WarScore.ToString("F0"),
                PolityId = war.AttackerLeaderId,
                PayloadJson = outcomeKind + "|" + warWinner + "|" + warLoser + "|" + warFlags + "|" + warChanges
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
                    if (polity.ActivePolicy == PolicyRearm) add = Math.Max(0, add - _conf.PolicyRearmExhaustionCut);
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
