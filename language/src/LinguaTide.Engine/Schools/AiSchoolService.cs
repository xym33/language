using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Schools
{
    public sealed class AiPressure
    {
        public double TongWen { get; set; }
        public double BaoYu { get; set; }
        public double TongYi { get; set; }
    }

    /// <summary>
    /// AI 学派年度行为：学派关系/受任/抗压响应、灭亡重生、每年主窗口（候选=建舍/扩张/讲坛/六行动/论辩/游说）。
    /// v1.13：周期自发涌现与被动改宗已去除（开局即 4 个在册；灭亡 40 年后重生）。
    /// </summary>
    public sealed class AiSchoolService
    {
        private readonly GameConfig _config;
        private readonly SchoolService _schools;
        private readonly SchoolActionService _actions;
        private readonly SchoolReactionService _reactions;
        private readonly DecisionEngine _decisions;
        private readonly AiSchoolConf _conf;
        private readonly SchoolPendingDecisionService _pending;
        private readonly SchoolActService _acts;

        public AiSchoolService(GameConfig config, SchoolService schools, SchoolActionService actions,
            SchoolReactionService reactions, DecisionEngine decisions)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _schools = schools ?? throw new ArgumentNullException(nameof(schools));
            _actions = actions ?? throw new ArgumentNullException(nameof(actions));
            _reactions = reactions ?? throw new ArgumentNullException(nameof(reactions));
            _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
            _conf = config.Balance.AiSchool;
            _pending = new SchoolPendingDecisionService(config, schools, reactions);
            _acts = new SchoolActService(config, schools, actions);
        }

        public void Process(WorldState world, int year)
        {
            if (world == null || !world.AiSchoolsEnabled) return;
            if (year % 10 == 0)
            {
                UpdateRelations(world, year);
            }
            ProcessAppointments(world, year);
            ProcessPressure(world, year);
            // v1.13：周期生成已移除（开局已给满 4 个），改为“灭亡 40 年后自动重生一个”。
            _schools.TryRebirthHistoricalSchool(world, year);
            if (year % Math.Max(1, _conf.MainWindowInterval) == 0)
                RunMainWindows(world, year);
        }

        // ---------- 关系与被动响应 ----------

        /// <summary>每 10 年按 6.8 更新学派关系；异派共享敌对政权且关系达标时进入 TACIT。</summary>
        public void UpdateRelations(WorldState world, int year)
        {
            var schools = world.Schools.Where(s => s.Status == SchoolStatus.Active)
                .OrderBy(s => s.Id).ToList();
            for (int i = 0; i < schools.Count; i++)
                for (int j = i + 1; j < schools.Count; j++)
                {
                    School a = schools[i], b = schools[j];
                    SchoolRelation relation = _schools.GetOrCreateRelation(world, a.Id, b.Id);
                    bool commonCompetition = world.Settlements.Any(s =>
                        _schools.Support(world, a.Id, s.Id) > 0 && _schools.Support(world, b.Id, s.Id) > 0
                        && _schools.Support(world, a.Id, s.Id) + _schools.Support(world, b.Id, s.Id) > 20);
                    bool sharedSuppression = world.Polities.Any(p =>
                        p.SuppressedSchoolIds.Contains(a.Id) && p.SuppressedSchoolIds.Contains(b.Id));
                    double overlap = world.Settlements.Sum(s =>
                        Math.Min(_schools.Support(world, a.Id, s.Id), _schools.Support(world, b.Id, s.Id)));
                    bool recentConflict = world.Events.Any(e => e.Year > year - 10
                        && e.EventType == "SCHISM"
                        && ((e.Title ?? "").Contains(a.Name) || (e.Title ?? "").Contains(b.Name)));
                    double delta = 0;
                    if (!commonCompetition) delta += 6;
                    if (sharedSuppression) delta += 4;
                    if ((a.Standing >= 60 && b.Standing < 25)
                        || (b.Standing >= 60 && a.Standing < 25)) delta += 4;
                    if (relation.State == "TACIT") delta += 3;
                    if (overlap >= 30) delta -= 6;
                    if (recentConflict) delta -= 10;
                    relation.RelationValue = Math.Max(-100, Math.Min(100, relation.RelationValue + delta));
                    bool tacit = a.Doctrine != b.Doctrine && relation.RelationValue >= 20 && sharedSuppression;
                    relation.State = tacit ? "TACIT" : "NONE";
                    relation.LastUpdatedYear = year;
                }
        }

        private void ProcessAppointments(WorldState world, int year)
        {
            foreach (var offer in world.AppointmentOffers.Where(o => o.State == "Pending"
                && o.ExpiresYear >= year).OrderBy(o => o.Id).ToList())
            {
                School school = world.Schools.FirstOrDefault(s => s.Id == offer.SchoolId);
                if (school == null || school.IsPlayer || school.Status != SchoolStatus.Active) continue;
                bool canAccept = HasHouseInPolity(world, school, offer.PolityId)
                    || CanBuildInPolity(world, school, offer.PolityId);
                bool recentSuppression = world.Events.Any(e => e.EventType == "SUPPRESSION_WARNING"
                    && e.Year > year - 20 && (e.Title ?? "").Contains(school.Name));
                if (recentSuppression && school.Standing >= 40) canAccept = false;
                PlayerCommandResult result = _reactions.RespondAppointment(world, school, offer.Id, canAccept);
                if (!result.Success && canAccept)
                    _reactions.RespondAppointment(world, school, offer.Id, false);
            }
        }

        private bool HasHouseInPolity(WorldState world, School school, int polityId)
        {
            return world.Houses.Any(h => h.SchoolId == school.Id && h.State != HouseState.Destroyed
                && world.Settlements.Any(s => s.Id == h.SettlementId && s.PolityId == polityId));
        }

        private bool CanBuildInPolity(WorldState world, School school, int polityId)
        {
            foreach (var settlement in world.Settlements.Where(s => s.PolityId == polityId
                && s.Status == SettlementStatus.Active))
            {
                if (settlement.Population < _schools.Conf.HousePopulationMin) continue;
                if (_schools.LectureSlotCount(world, settlement.Id) < _schools.Conf.LectureSlots) return true;
            }
            return false;
        }

        private void ProcessPressure(WorldState world, int year)
        {
            foreach (var school in world.Schools.Where(s => s.Status == SchoolStatus.Active
                && !s.IsPlayer).OrderBy(s => s.Id).ToList())
            {
                var pendingHouses = world.Houses.Where(h => h.SchoolId == school.Id
                    && h.PendingSeizureYear.HasValue && h.PendingSeizureYear.Value <= year).ToList();
                foreach (int polityId in pendingHouses
                    .Select(h => world.Settlements.FirstOrDefault(s => s.Id == h.SettlementId)?.PolityId ?? 0)
                    .Where(id => id > 0).Distinct().OrderBy(id => id).ToList())
                {
                    Polity polity = world.Polities.FirstOrDefault(p => p.Id == polityId);
                    if (polity == null) continue;
                    double supportPop = _reactions.SupportPopulationInPolity(world, school.Id, polityId);
                    bool hasExile = world.Settlements.Any(s => s.Status == SettlementStatus.Active
                        && s.PolityId != polityId);
                    var candidates = new List<DecisionCandidate>
                    {
                        Candidate("COMPLY", Math.Min(1, supportPop / 200.0
                            + 0.5 * (1 - school.Standing / 100.0))),
                        Candidate("UNDERGROUND", 0.5),
                        Candidate("MARTYR", Math.Min(1, (school.Standing / 100.0)
                            * (1 - polity.Legitimacy / 100.0))),
                        Candidate("EXILE", 0.4 + 0.3 * (hasExile ? 1 : 0))
                    };
                    foreach (var c in candidates) { c.Class = DecisionClass.High; c.ActionCode = c.CandidateKey; }
                    DecisionOutcome outcome = _decisions.Decide(world, new DecisionRequest
                    {
                        StageCode = "SCHOOL_REACT",
                        DecisionCode = "REACT",
                        Year = year,
                        ActorId = school.Id,
                        Threshold = 0.05,
                        Candidates = candidates
                    });
                    if (outcome.Chosen == null) continue;
                    SuppressionResponse response;
                    switch (outcome.Chosen.CandidateKey)
                    {
                        case "COMPLY": response = SuppressionResponse.Comply; break;
                        case "UNDERGROUND": response = SuppressionResponse.GoUnderground; break;
                        case "MARTYR": response = SuppressionResponse.Martyr; break;
                        default: response = SuppressionResponse.Exile; break;
                    }
                    _reactions.RespondPressure(world, school, polityId, response);
                }
            }
        }

        private static DecisionCandidate Candidate(string key, double score)
        {
            return new DecisionCandidate
            {
                CandidateKey = key,
                ActionCode = key,
                TargetId = 0,
                Score = Math.Max(0, Math.Min(1, score)),
                Class = DecisionClass.High,
                Legal = true
            };
        }

        // ---------- 压力场 ----------

        public AiPressure ComputePressure(WorldState world)
        {
            // v1.12：压力场按聚落（第一项按聚落：活跃政权数 / 活跃聚落数；整合度取聚落均值）。
            var activeSettlements = world.Settlements.Where(s => s.Status == SettlementStatus.Active).ToList();
            var activePolities = world.Polities.Where(p => p.Status == PolityStatus.Active).ToList();
            double polityRatio = activeSettlements.Count > 0
                ? Math.Min(1.0, activePolities.Count / (double)activeSettlements.Count) : 0;
            double integration = activeSettlements.Count > 0
                ? activeSettlements.Average(p => p.LinguisticIntegration) : 1;
            double conflicts = Normalize(world.Events.Count(e => e.EventType == "OFFICIAL_STANDARD_CONFLICT"),
                _conf.OfficialConflictNormalization);
            double pTongWen = Clamp(0.40 * polityRatio + 0.30 * conflicts
                + 0.30 * (1.0 - integration), 0, 1);

            double identity = activeSettlements.Count > 0
                ? activeSettlements.Average(s => s.LanguageIdentity) / 100.0 : 0;
            double revivals = Normalize(world.Events.Count(e => e.EventType == "REVIVAL"),
                _conf.RevivalNormalization);
            double standardization = activeSettlements.Count > 0
                ? activeSettlements.Count(s => IsStandardized(world, s)) / (double)activeSettlements.Count : 0;
            double pBaoYu = Clamp(0.40 * identity + 0.30 * revivals + 0.30 * standardization, 0, 1);

            double treatyShare = 0.0; // P6 条约层接入
            double warShare = 0.0;
            if (world.Routes.Count > 0)
            {
                int warRoutes = world.Routes.Count(r => IsWarAdjacentRoute(world, r));
                warShare = warRoutes / (double)world.Routes.Count;
            }
            double crossIntelligibility = CrossPolityIntelligibility(world);
            double pTongYi = Clamp(0.40 * treatyShare + 0.30 * warShare
                + 0.30 * (1.0 - crossIntelligibility), 0, 1);
            return new AiPressure { TongWen = pTongWen, BaoYu = pBaoYu, TongYi = pTongYi };
        }

        private bool IsStandardized(WorldState world, Settlement settlement)
        {
            return world.SchoolActions.Any(a => (a.State == SchoolActionState.Active
                    || a.State == SchoolActionState.Withdrawing)
                && (a.Type == SchoolActionType.TongWenLecture
                    || a.Type == SchoolActionType.Print || a.Type == SchoolActionType.Broadcast)
                && world.Houses.Any(h => h.Id == a.HouseId && h.SettlementId == settlement.Id));
        }

        private double CrossPolityIntelligibility(WorldState world)
        {
            var active = world.Settlements.Where(s => s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id).ToList();
            var language = new LanguageEngine(_config);
            double sum = 0;
            int count = 0;
            for (int i = 0; i < active.Count; i++)
                for (int j = i + 1; j < active.Count; j++)
                {
                    if (active[i].PolityId == active[j].PolityId) continue;
                    int form = language.GetFormIntelligibility(world, active[i].Id, active[j].Id);
                    double bonus = _actions.EffectiveIntelligibilityBonus(world, active[i].Id, active[j].Id);
                    sum += Math.Min(100, form + (int)Math.Round(bonus)) / 100.0;
                    count++;
                }
            return count > 0 ? sum / count : 1.0;
        }

        private bool IsWarAdjacentRoute(WorldState world, Route route)
        {
            Settlement a = world.Settlements.FirstOrDefault(s => s.Id == route.FromSettlementId);
            Settlement b = world.Settlements.FirstOrDefault(s => s.Id == route.ToSettlementId);
            if (a == null || b == null) return false;
            Polity pa = world.Polities.FirstOrDefault(p => p.Id == a.PolityId);
            Polity pb = world.Polities.FirstOrDefault(p => p.Id == b.PolityId);
            return (pa != null && pa.IsAtWar) || (pb != null && pb.IsAtWar)
                || a.OccupiedByPolityId.HasValue || b.OccupiedByPolityId.HasValue;
        }

        private static double Normalize(int count, double divisor)
        {
            return divisor <= 0 ? 0 : Math.Min(1.0, count / divisor);
        }

        // ---------- 主窗口（mainWindowInterval 年一次，默认每年） ----------

        private void RunMainWindows(WorldState world, int year)
        {
            foreach (var school in world.Schools.Where(s => s.Status == SchoolStatus.Active && !s.IsPlayer)
                .OrderBy(s => s.Id).ToList())
            {
                var request = new DecisionRequest
                {
                    StageCode = "SCHOOL_MAIN",
                    DecisionCode = "MAIN",
                    Year = year,
                    ActorId = school.Id,
                    Threshold = 0.05,
                    Candidates = BuildCandidates(world, school, year)
                };
                DecisionOutcome outcome = _decisions.Decide(world, request);
                if (outcome.Chosen != null)
                    ExecuteCandidate(world, school, outcome.Chosen);
            }
        }

        private List<DecisionCandidate> BuildCandidates(WorldState world, School school, int year)
        {
            var result = new List<DecisionCandidate>();
            int capacity = _schools.Capacity(world, school);
            int used = _schools.UsedCapacity(world, school.Id);

            // v1.13 渐进院舍：不再直接建印坊/电台，改为扩建已有院舍（书院→印坊→电台）。
            // 时代门槛：印坊 ≥150（印刷时代）、电台 ≥240（广播时代）；条件同玩家：已建成、无行动在跑、未镇压、目标槽位空闲；
            // 有在建/扩建工程时不连年开工。
            bool building = world.Houses.Any(h => h.SchoolId == school.Id && h.State == HouseState.Building);
            if (!building)
            {
                foreach (var house in world.Houses.Where(h => h.SchoolId == school.Id
                    && h.State == HouseState.Active && !h.IsPulpit).OrderBy(h => h.Id))
                {
                    HouseType? next = SchoolService.NextHouseType(house.Type);
                    if (!next.HasValue) continue;
                    if (next.Value == HouseType.Printshop && year < Timeline.PrintYear) continue;
                    if (next.Value == HouseType.Radio && year < Timeline.BroadcastYear) continue;
                    bool busy = world.SchoolActions.Any(a => (a.HouseId == house.Id
                        || (a.PartnerHouseId.HasValue && a.PartnerHouseId.Value == house.Id))
                        && (a.State == SchoolActionState.Queued || a.State == SchoolActionState.Active
                            || a.State == SchoolActionState.Withdrawing));
                    if (busy) continue;
                    Settlement hs = world.Settlements.FirstOrDefault(x => x.Id == house.SettlementId);
                    Polity polity = hs != null ? world.Polities.FirstOrDefault(p => p.Id == hs.PolityId) : null;
                    if (polity != null && _schools.IsSchoolSuppressed(world, school.Id, polity.Id)) continue;
                    if (_schools.MediaSlotCount(world, house.SettlementId, house.Id) >= _schools.Conf.MediaSlots) continue;
                    double affinityUp = _schools.DoctrineAffinity(world, school.Doctrine, house.SettlementId);
                    double adaptUp = Clamp((affinityUp - 0.7) / 0.6, 0, 1);
                    double upScore = Clamp(0.35 + 0.35 * adaptUp, 0.06, 0.90);
                    result.Add(new DecisionCandidate
                    {
                        CandidateKey = "UPGRADE|" + house.Id,
                        ActionCode = "UPGRADE",
                        TargetId = house.Id,
                        Score = upScore,
                        Class = DecisionClass.Open
                    });
                }
            }

            // v1.13 修复（AI 扩张）：学派不能永远困在起始聚落。
            // ① 在别的聚落建正式书院（条件与玩家 BuildHouse 一致：人口、讲舍位、未镇压、支持≥20 或许可/受任/自治/封锁）；
            // ② 在“与已有院舍相邻、尚无本派院舍”的聚落设讲坛（2 年、名望 −4，不占讲舍位）——
            //    讲坛建成后即可讲学（HasLecturePermission 对讲坛放行），把该聚落支持从 0 养到 20，再建正式书院。
            // 每次只考虑“没有在建工程”时扩张，避免连年到处开工。
            if (!building && capacity > 0
                && _schools.HouseCount(world, school.Id) < capacity * _schools.Conf.HouseSoftLimitFactor)
            {
                foreach (var site in world.Settlements.Where(x => x.Status == SettlementStatus.Active
                    && x.Id != school.StartSettlementId
                    && x.Population >= _schools.Conf.HousePopulationMin).OrderBy(x => x.Id))
                {
                    Polity polity = world.Polities.FirstOrDefault(p => p.Id == site.PolityId);
                    if (polity != null && _schools.IsSchoolSuppressed(world, school.Id, polity.Id)) continue;
                    // 讲坛不算“已有院舍”：有讲坛的聚落仍可升格为正式书院（BuildHouse 会拆掉讲坛）。
                    bool hasOwnHouseHere = world.Houses.Any(h => h.SchoolId == school.Id && h.SettlementId == site.Id
                        && h.State != HouseState.Destroyed && !h.IsPulpit);
                    if (hasOwnHouseHere) continue;
                    // v1.13：讲坛按学派独立，判定本派在该聚落是否已有讲坛（而非按聚落全局冷却）。
                    bool hasOwnPulpitHere = world.Houses.Any(h => h.SchoolId == school.Id
                        && h.SettlementId == site.Id && h.IsPulpit && h.State != HouseState.Destroyed);
                    // ---- 正式书院 ----
                    int lecture = _schools.LectureSlotCount(world, site.Id);
                    bool allowed = _schools.Support(world, school.Id, site.Id) >= _schools.Conf.BuildMinSupport
                        || (polity != null && (_schools.HasActivePermit(world, school.Id, polity.Id)
                            || _schools.HasActiveDelegation(world, school.Id, polity.Id)))
                        || site.AutonomyLevel >= 2 || site.IsBlockaded;
                    if (lecture < _schools.Conf.LectureSlots && allowed)
                    {
                        // 已设讲坛的聚落：把讲坛升格为正式书院（建书院时会拆掉讲坛），给一点加分优先处理。
                        double academyScore = Clamp(ExpansionScore(world, school, site.Id)
                            + (hasOwnPulpitHere ? 0.20 : 0.0), 0.0, 0.95);
                        if (academyScore >= 0.06)
                            result.Add(new DecisionCandidate
                            {
                                CandidateKey = "BUILD|Academy|" + site.Id,
                                ActionCode = "BUILD_Academy",
                                TargetId = site.Id,
                                Score = academyScore,
                                Class = DecisionClass.Open
                            });
                    }
                    // ---- 讲坛（无本派院舍与讲坛、与现有院舍相邻）----
                    if (!hasOwnPulpitHere && school.Standing >= 4.0
                        && AdjacentToOwnHouse(world, school.Id, site.Id))
                    {
                        double pulpitScore = Clamp(0.75 * ExpansionScore(world, school, site.Id) + 0.05, 0.06, 0.90);
                        result.Add(new DecisionCandidate
                        {
                            CandidateKey = "DEVELOP|pulpit|" + site.Id,
                            ActionCode = "DEVELOP_pulpit",
                            TargetId = site.Id,
                            Score = pulpitScore,
                            Class = DecisionClass.Open
                        });
                    }
                }
            }

            var freeAcademies = new List<House>();
            foreach (var house in world.Houses.Where(h => h.SchoolId == school.Id
                && h.State == HouseState.Active).OrderBy(h => h.Id))
            {
                bool busy = world.SchoolActions.Any(a => (a.HouseId == house.Id
                    || (a.PartnerHouseId.HasValue && a.PartnerHouseId.Value == house.Id))
                    && (a.State == SchoolActionState.Queued || a.State == SchoolActionState.Active
                        || a.State == SchoolActionState.Withdrawing));
                if (busy) continue;
                bool suppressedHere = _actions.IsSuppressedAt(world, school, house.SettlementId);
                // v1.13 渐进院舍：AI 让每所院舍干它的“本职”——书院讲学/保育/通译，印坊传抄，电台播送。
                // （引擎允许高级院舍保留低级功能供玩家使用；AI 升级后即转向新媒介，否则升级白做。）
                if (house.Type == HouseType.Academy)
                {
                    int cost = _schools.ActionCapacityCost(world, school.Id, SchoolActionType.TongWenLecture);
                    if (used + cost > capacity || suppressedHere) continue;
                    if (!house.IsPulpit) freeAcademies.Add(house);
                    if (_actions.HasLecturePermission(world, school, house.SettlementId))
                    {
                        AddActionCandidate(result, world, school, house, SchoolActionType.TongWenLecture, cost);
                        AddActionCandidate(result, world, school, house, SchoolActionType.ReverseLecture, cost);
                    }
                    if (!house.IsPulpit)
                        AddActionCandidate(result, world, school, house, SchoolActionType.Conserve, cost);
                }
                else if (house.Type == HouseType.Printshop)
                {
                    int cost = _schools.ActionCapacityCost(world, school.Id, SchoolActionType.Print);
                    if (used + cost <= capacity && !suppressedHere)
                        AddMediaCandidate(result, world, school, house, SchoolActionType.Print, cost);
                }
                else if (house.Type == HouseType.Radio)
                {
                    int cost = _schools.ActionCapacityCost(world, school.Id, SchoolActionType.Broadcast);
                    if (used + cost <= capacity && !suppressedHere)
                        AddMediaCandidate(result, world, school, house, SchoolActionType.Broadcast, cost);
                }
            }

            // 通译：两座空闲书院、通路可达，占 2 格（通译派 1 格）。
            for (int i = 0; i < freeAcademies.Count; i++)
                for (int j = i + 1; j < freeAcademies.Count; j++)
                {
                    House h1 = freeAcademies[i], h2 = freeAcademies[j];
                    if (h1.SettlementId == h2.SettlementId) continue;
                    int cost = _schools.ActionCapacityCost(world, school.Id, SchoolActionType.Translate);
                    if (used + cost > capacity) continue;
                    if (_actions.IsSuppressedAt(world, school, h1.SettlementId)
                        || _actions.IsSuppressedAt(world, school, h2.SettlementId)
                        || !_actions.RouteReachable(world, h1.SettlementId, h2.SettlementId)) continue;
                    double score = 0.5 * (CandidateScore(world, school, h1.SettlementId, cost,
                        ActionPreference(school, SchoolActionType.Translate))
                        + CandidateScore(world, school, h2.SettlementId, 0,
                            ActionPreference(school, SchoolActionType.Translate)));
                    if (score < 0.05) continue;
                    result.Add(new DecisionCandidate
                    {
                        CandidateKey = "START|Translate|" + h1.Id + "|" + h2.Id,
                        ActionCode = "START_Translate",
                        TargetId = h1.Id,
                        SecondaryId = h2.Id,
                        Score = score,
                        Class = DecisionClass.Open
                    });
                }

            // 立说：最高 1 个本地已有词形，只需 1 格容量与名望阈值。
            // v1.13 修复：立说要扣 10 名望且之后 3 年不能再次升高；AI 只在名望扣完后仍高于门槛（门槛 + 10）时才立说，
            // 否则会陷入“30 名望立说 → 20 名望 → 无法接受委托/立国家学派 → 被镇压”的死亡螺旋。
            CanonVersion canon = _schools.GetCurrentCanon(world, school.Id);
            if (canon != null && school.Standing >= _schools.Conf.CanonMinStanding + _schools.Conf.CanonRevisionStandingCost
                && used + 1 <= capacity
                && !world.CanonRevisions.Any(r => r.SchoolId == school.Id
                    && r.State == CanonRevisionState.Pending))
            {
                int settlementId = school.StartSettlementId;
                int meaningId = 0;
                foreach (var meaning in world.Meanings.OrderBy(m => m.Id))
                {
                    LexiconEntry local = world.Lexicon.FirstOrDefault(e =>
                        e.SettlementId == settlementId && e.MeaningId == meaning.Id);
                    CanonForm canonical = canon.Forms.FirstOrDefault(f => f.MeaningId == meaning.Id);
                    if (local != null && (canonical == null || canonical.Form != local.CurrentForm))
                    {
                        meaningId = meaning.Id;
                        break;
                    }
                }
                if (meaningId > 0)
                {
                    double score = 0.20 + 0.15 * Clamp(school.Standing / 100.0, 0, 1);
                    result.Add(new DecisionCandidate
                    {
                        CandidateKey = "REVISE|" + meaningId + "|" + settlementId,
                        ActionCode = "REVISE",
                        TargetId = meaningId,
                        SecondaryId = settlementId,
                        Score = score,
                        Class = DecisionClass.Mid
                    });
                }
            }

            // 游说：有接触且冷却已满的政权。
            // v1.13 修复：游说升级为“立国”动作（接纳度 +5、立国倾向 +0.08），因此只在“有可能被立为国家学派”时才游说：
            // ① 不游说已镇压本派的政权（游说反而给镇压背书）；② 不游说接纳度已高（≥60）的政权；
            // ③ 游说得先看“这次游说后能否过名望门槛（名望 ≥ 40，正字整理可减 5）”，名望不足时游说是白给，不进入候选。
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active)
                .OrderBy(p => p.Id))
            {
                bool contact = world.Houses.Any(h => h.SchoolId == school.Id
                    && h.State != HouseState.Destroyed
                    && world.Settlements.Any(s => s.Id == h.SettlementId && s.PolityId == polity.Id))
                    || _reactions.SupportPopulationInPolity(world, school.Id, polity.Id) >= 50;
                if (!contact) continue;
                if (polity.SuppressedSchoolIds != null && polity.SuppressedSchoolIds.Contains(school.Id)) continue;
                // v1.13：本派已是该政权的国家学派 → 不能再对该政权游说（与玩家侧规则一致）。
                if (polity.AdoptedSchoolId.HasValue && polity.AdoptedSchoolId.Value == school.Id) continue;
                double acceptance = _schools.PolityRelationValue(world, school.Id, polity.Id);
                if (acceptance >= 60.0) continue;
                double standingNeed = 40.0;
                var rel = world.SchoolPolityRelations.FirstOrDefault(r => r.SchoolId == school.Id && r.PolityId == polity.Id);
                if (rel != null && rel.StandingThresholdUntilYear >= year)
                    standingNeed = Math.Max(0.0, standingNeed - rel.StandingThresholdBonus);
                if (school.Standing < standingNeed) continue;
                SchoolLobby lobby = world.SchoolLobbies.FirstOrDefault(l => l.SchoolId == school.Id
                    && l.PolityId == polity.Id);
                if (lobby != null && lobby.LastAttemptYear.HasValue
                    && year - lobby.LastAttemptYear.Value < _schools.Conf.LobbyCooldownYears) continue;
                result.Add(new DecisionCandidate
                {
                    CandidateKey = "LOBBY|" + polity.Id,
                    ActionCode = "LOBBY",
                    TargetId = polity.Id,
                    Score = 0.20,
                    Class = DecisionClass.Mid
                });
            }

            // v1.13 学派竞争（有逻辑的对抗）：对可挑战的对手发起挑战（同政权/相邻/有重叠）。
            // 触发逻辑：对手名望高或重叠多 + 自身名望/支持足以一战；5 年一对一冷却。
            // v1.13 修复：待办检查只约束“对玩家”的挑战；AI 对 AI 的挑战不需要玩家应对，当年直接结算。
            bool playerChallengePending = world.PendingDecisions != null && world.PendingDecisions.Any(d =>
                (d.Type == "RIVAL_CHALLENGE" || d.Type == "RIVAL_CHALLENGE_OUT") && d.RequiresYield);
            foreach (var rival in world.Schools.Where(o => o.Id != school.Id && o.Status == SchoolStatus.Active)
                .OrderBy(o => o.Id))
            {
                if (rival.IsPlayer && playerChallengePending) continue;
                bool overlapOk;
                int sId = _pending.FindChallengeSettlement(world, rival, school, out overlapOk);
                if (sId == 0) continue;
                long pair = (long)SchoolPendingDecisionService.PairKey(school.Id, rival.Id);
                if (world.Cooldowns != null && world.Cooldowns.TryGetValue("DUEL_PAIR:" + pair, out int lastDuel)
                    && year - lastDuel < 5) continue;
                bool stronger = school.Standing >= rival.Standing - 5
                    || _schools.Support(world, school.Id, sId) >= _schools.Support(world, rival.Id, sId) + 10;
                if (!stronger) continue;
                double score = 0.18 + 0.12 * Clamp((school.Standing - rival.Standing) / 100.0, -1, 1);
                result.Add(new DecisionCandidate
                {
                    CandidateKey = "CHALLENGE|" + rival.Id,
                    ActionCode = "CHALLENGE",
                    TargetId = rival.Id,
                    Score = score,
                    Class = DecisionClass.Mid
                });
            }
            return result;
        }

        private void AddActionCandidate(List<DecisionCandidate> result, WorldState world, School school,
            House house, SchoolActionType type, int cost)
        {
            double score = CandidateScore(world, school, house.SettlementId, cost, ActionPreference(school, type));
            if (score < 0.05) return;
            result.Add(new DecisionCandidate
            {
                CandidateKey = "START|" + type + "|" + house.Id,
                ActionCode = "START_" + type,
                TargetId = house.Id,
                Score = score,
                Class = DecisionClass.Open
            });
        }

        /// <summary>v1.13：传抄/播送的候选分不乘“所在聚落支持缺口”——它们的产出是跨聚落传播经典范本，
        /// 所在聚落支持已满 100 时仍然有价值（旧算法 gap=0 会让印坊/电台建好后永不启动）。</summary>
        private void AddMediaCandidate(List<DecisionCandidate> result, WorldState world, School school,
            House house, SchoolActionType type, int cost)
        {
            double affinity = _schools.DoctrineAffinity(world, school.Doctrine, house.SettlementId);
            double adapt = Clamp((affinity - 0.7) / 0.6, 0, 1);
            // v1.13：传抄/播送是跨聚落输出，且院舍已升级投入；给较高底分，避免新腾出的容量总被普通讲学占掉、
            // 导致 AI 有印坊/电台却不传抄/不播送。
            double score = Clamp(0.45 + 0.40 * adapt * ActionPreference(school, type), 0.10, 0.95);
            result.Add(new DecisionCandidate
            {
                CandidateKey = "START|" + type + "|" + house.Id,
                ActionCode = "START_" + type,
                TargetId = house.Id,
                Score = score,
                Class = DecisionClass.Open
            });
        }

        private double CandidateScore(WorldState world, School school, int settlementId, int capacityCost,
            double preference = 1.0)
        {
            double affinity = _schools.DoctrineAffinity(world, school.Doctrine, settlementId);
            double adapt = Clamp((affinity - 0.7) / 0.6, 0, 1);
            double support = _schools.Support(world, school.Id, settlementId);
            double gap = Clamp((_config.Balance.School.SupportMax - support)
                / _config.Balance.School.SupportMax, 0, 1);
            double cost = 0.08 * capacityCost;
            double risk = 0.05;
            return Clamp(adapt * gap * preference - cost - risk, 0, 1);
        }

        private static double ActionPreference(School school, SchoolActionType type)
        {
            if (school.Doctrine == DoctrineCode.TongWen && type == SchoolActionType.TongWenLecture) return 1.0;
            if (school.Doctrine == DoctrineCode.BaoYu && type == SchoolActionType.Conserve) return 1.0;
            if (school.Doctrine == DoctrineCode.TongYi && type == SchoolActionType.Translate) return 1.0;
            return 0.75;
        }

        private void ExecuteCandidate(WorldState world, School school, DecisionCandidate chosen)
        {
            if (chosen.ActionCode == "UPGRADE")
            {
                _actions.UpgradeHouse(world, school, chosen.TargetId);
                return;
            }
            if (chosen.ActionCode == "BUILD_Academy")
            {
                _actions.BuildHouse(world, school, HouseType.Academy, chosen.TargetId);
                return;
            }
            if (chosen.ActionCode == "DEVELOP_pulpit")
            {
                _acts.Develop(school, world, "pulpit", chosen.TargetId);
                return;
            }
            if (chosen.ActionCode == "LOBBY")
            {
                _reactions.Lobby(world, school, chosen.TargetId);
                return;
            }
            if (chosen.ActionCode == "CHALLENGE")
            {
                // v1.13 修复：chosen.TargetId 才是挑战对象。
                // 原实现硬编码“总是挑战玩家”——所以 AI 对 AI 的挑战候选一旦被选中，实际是去挑战玩家（或者玩家不在时直接无效果），
                // 与候选语义不一致。现在：对玩家 → 写 BLOCKER 待办（玩家次年应对）；对 AI → 当年直接结算（石头剪刀布）。
                int year = world.Year;
                int rivalId = chosen.TargetId;
                School rival = world.Schools.FirstOrDefault(s => s.Id == rivalId && s.Status == SchoolStatus.Active);
                if (rival == null || rival.Id == school.Id) return;
                bool overlapOk;
                int sId = _pending.FindChallengeSettlement(world, rival, school, out overlapOk);
                if (sId == 0) return;
                long pairKey = SchoolPendingDecisionService.PairKey(school.Id, rival.Id);
                if (world.Cooldowns == null) world.Cooldowns = new Dictionary<string, int>();
                if (world.Cooldowns.TryGetValue("DUEL_PAIR:" + pairKey, out int lastDuel) && year - lastDuel < 5) return;
                world.Cooldowns["DUEL_PAIR:" + pairKey] = year;
                Settlement st = world.Settlements.FirstOrDefault(x => x.Id == sId);
                if (rival.IsPlayer)
                {
                    world.Cooldowns["RIVAL_CHALLENGE:" + rival.Id] = year;
                    world.PendingDecisions.Add(new PendingDecision
                    {
                        Id = world.NextDecisionId++,
                        Kind = "BLOCKER",
                        RequiresYield = true,
                        Type = "RIVAL_CHALLENGE",
                        TargetSchoolId = school.Id,
                        SettlementId = sId,
                        Year = year,
                        Challenger = "RIVAL",
                        Azimuth = PickFieldForAi(world, school, year, "out:" + school.Id),
                        EffectiveYear = year + 1,
                        Title = school.Name + " 在 " + (st != null ? st.Name : "本派聚落") + " 挑战 " + rival.Name,
                        Description = "对手发起对经典正统的挑战。本年选择应对方式，次年对决定胜负（词形胜经典，经典胜仪式，仪式胜词形）。",
                        Options = new List<PendingOption>
                        {
                            new PendingOption { Code = "Field:Lexicon", Label = "比词形", Hint = "以本派用词与对方争字面（词形胜经典）" },
                            new PendingOption { Code = "Field:Canon", Label = "比经典", Hint = "以本派范本经典争正统（经典胜仪式）" },
                            new PendingOption { Code = "Field:Rite", Label = "比仪式", Hint = "以本派讲学传帮制度争人心（仪式胜词形）" }
                        }
                    });
                    _schools.AddEvent(world, year, "RIVAL_CHALLENGE",
                        school.Name + " 在 " + (st != null ? st.Name : "聚落") + " 挑战 " + rival.Name,
                        school.Id, sId);
                    return;
                }
                ResolveAiVsAiDuel(world, school, rival, sId, year);
                return;
            }
            if (chosen.ActionCode == "REVISE" && chosen.SecondaryId.HasValue)
            {
                _reactions.ReviseCanon(world, school, new List<CanonChangeRequest>
                {
                    new CanonChangeRequest
                    {
                        MeaningId = chosen.TargetId,
                        SourceSettlementId = chosen.SecondaryId.Value
                    }
                });
                return;
            }
            if (chosen.ActionCode != null && chosen.ActionCode.StartsWith("START_", StringComparison.Ordinal))
            {
                SchoolActionType type;
                string code = chosen.ActionCode.Substring("START_".Length);
                if (Enum.TryParse(code, out type))
                    _actions.StartAction(world, school, type, chosen.TargetId, chosen.SecondaryId ?? 0);
            }
        }

        // ---------- v1.13 修复：AI 扩张与 AI 互斗 ----------

        /// <summary>扩张选址分：适配越高、本派支持缺口越大、与已有支持聚落同国/相邻、人口越多 → 越值得去。</summary>
        private double ExpansionScore(WorldState world, School school, int settlementId)
        {
            Settlement site = world.Settlements.FirstOrDefault(x => x.Id == settlementId);
            if (site == null) return 0.0;
            double affinity = _schools.DoctrineAffinity(world, school.Doctrine, settlementId);
            double adapt = Clamp((affinity - 0.7) / 0.6, 0, 1);
            double supportGap = Clamp((_schools.Conf.SupportMax - _schools.Support(world, school.Id, settlementId))
                / _schools.Conf.SupportMax, 0, 1);
            bool linked = world.SchoolSupports.Any(sup => sup.SchoolId == school.Id && sup.Value > 0
                && world.Settlements.Any(x => x.Id == sup.SettlementId
                    && (x.PolityId == site.PolityId || HasDirectRoute(world, x.Id, settlementId))));
            double popFactor = Clamp(site.Population / 100.0, 0, 1);
            return Clamp(0.40 * adapt + 0.25 * supportGap + 0.20 * (linked ? 1.0 : 0.0) + 0.15 * popFactor, 0.0, 0.95);
        }

        private static bool HasDirectRoute(WorldState world, int a, int b)
        {
            return world.Routes.Any(r => (r.FromSettlementId == a && r.ToSettlementId == b)
                || (r.FromSettlementId == b && r.ToSettlementId == a));
        }

        /// <summary>该聚落是否与本派已有院舍的聚落有直接通路（讲坛/联络处只能设在相邻聚落）。</summary>
        private static bool AdjacentToOwnHouse(WorldState world, int schoolId, int settlementId)
        {
            var own = new HashSet<int>(world.Houses
                .Where(h => h.SchoolId == schoolId && h.State != HouseState.Destroyed)
                .Select(h => h.SettlementId));
            if (own.Count == 0 || own.Contains(settlementId)) return false;
            foreach (var r in world.Routes)
            {
                if ((r.FromSettlementId == settlementId && own.Contains(r.ToSettlementId))
                    || (r.ToSettlementId == settlementId && own.Contains(r.FromSettlementId))) return true;
            }
            return false;
        }

        /// <summary>
        /// v1.13：AI 对 AI 的论辩当年结算（与玩家侧 SettleDueDuels 的效果一致：胜 +4/−5 支持、名望 +1.5/−1.0；
        /// 败 −4/+3、名望 −1.5/+1.0；平无变化）。三域相克：词形 ⊃ 经典 ⊃ 仪式 ⊃ 词形。
        /// </summary>
        private void ResolveAiVsAiDuel(WorldState world, School challenger, School rival, int settlementId, int year)
        {
            string myField = PickFieldForAi(world, challenger, year, "duel:" + challenger.Id + ":" + rival.Id);
            string theirField = SchoolPendingDecisionService.PickRivalField(world, rival, year,
                "duel:" + rival.Id + ":" + challenger.Id);
            string result = SchoolPendingDecisionService.FieldBeats(myField, theirField);
            Settlement st = world.Settlements.FirstOrDefault(x => x.Id == settlementId);
            string stName = st != null ? st.Name : "该聚落";
            string myFieldName = SchoolPendingDecisionService.FieldName(myField);
            string theirFieldName = SchoolPendingDecisionService.FieldName(theirField);
            double mine = _schools.Support(world, challenger.Id, settlementId);
            double theirs = _schools.Support(world, rival.Id, settlementId);
            if (result == "win")
            {
                _schools.AddOrSetSupport(world, rival.Id, settlementId, Math.Max(0.0, theirs - 5.0));
                _schools.AddOrSetSupport(world, challenger.Id, settlementId, Math.Min(100.0, mine + 4.0));
                _schools.ChangeStanding(world, challenger, +1.5);
                _schools.ChangeStanding(world, rival, -1.0);
                _schools.AddEvent(world, year, "DUEL_RESULT",
                    challenger.Name + " 在" + myFieldName + "之争胜 " + rival.Name + "（" + theirFieldName + "，" + stName + "）",
                    challenger.Id, settlementId);
            }
            else if (result == "lose")
            {
                _schools.AddOrSetSupport(world, challenger.Id, settlementId, Math.Max(0.0, mine - 4.0));
                _schools.AddOrSetSupport(world, rival.Id, settlementId, Math.Min(100.0, theirs + 3.0));
                _schools.ChangeStanding(world, challenger, -1.5);
                _schools.ChangeStanding(world, rival, +1.0);
                _schools.AddEvent(world, year, "DUEL_RESULT",
                    challenger.Name + " 在" + myFieldName + "之争负于 " + rival.Name + "（" + theirFieldName + "，" + stName + "）",
                    challenger.Id, settlementId);
            }
            else
            {
                _schools.AddEvent(world, year, "DUEL_RESULT",
                    challenger.Name + " 与 " + rival.Name + " 在" + myFieldName + "之争不分胜负（" + stName + "）",
                    challenger.Id, settlementId);
            }
        }

        private static string PickFieldForAi(WorldState world, School school, int year, string tag)
        {
            double roll = HashRng.Uniform01(world.Seed, year, "SCHOOL_CHALLENGE_FIELD", tag, school.Id, 0);
            if (roll < 0.34) return "Lexicon";
            if (roll < 0.67) return "Canon";
            return "Rite";
        }

        private static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}
