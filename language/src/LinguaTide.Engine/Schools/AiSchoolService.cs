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
    /// P5：检查年 AI 学派自发涌现、压力场主张选择、5 年主窗口与统一决策日志。
    /// 政权扶植/战争等外部来源在 P6/P7 接入；这里保持可复现的无玩家 B0 学派子集。
    /// </summary>
    public sealed class AiSchoolService
    {
        private readonly GameConfig _config;
        private readonly SchoolService _schools;
        private readonly SchoolActionService _actions;
        private readonly SchoolReactionService _reactions;
        private readonly DecisionEngine _decisions;
        private readonly AiSchoolConf _conf;

        public AiSchoolService(GameConfig config, SchoolService schools, SchoolActionService actions,
            SchoolReactionService reactions, DecisionEngine decisions)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _schools = schools ?? throw new ArgumentNullException(nameof(schools));
            _actions = actions ?? throw new ArgumentNullException(nameof(actions));
            _reactions = reactions ?? throw new ArgumentNullException(nameof(reactions));
            _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
            _conf = config.Balance.AiSchool;
        }

        public void Process(WorldState world, int year)
        {
            if (world == null || !world.AiSchoolsEnabled) return;
            if (year % 10 == 0)
            {
                UpdateRelations(world, year);
                ProcessDoctrineChanges(world, year);
            }
            ProcessAppointments(world, year);
            ProcessPressure(world, year);
            if (_conf.CheckYears.Contains(year))
                RunGenerationCheck(world, year);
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
                        && (e.EventType == "SCHISM" || e.EventType == "CHANGE_DOCTRINE")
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

        /// <summary>AI 被动改宗：名望≥40、20 年冷却、当前主张压力最低且与最高差≥0.25。</summary>
        private void ProcessDoctrineChanges(WorldState world, int year)
        {
            AiPressure pressure = ComputePressure(world);
            var values = new Dictionary<DoctrineCode, double>
            {
                { DoctrineCode.TongWen, pressure.TongWen },
                { DoctrineCode.BaoYu, pressure.BaoYu },
                { DoctrineCode.TongYi, pressure.TongYi }
            };
            foreach (var school in world.Schools.Where(s => s.Status == SchoolStatus.Active
                && !s.IsPlayer).OrderBy(s => s.Id).ToList())
            {
                if (school.Standing < 40.0) continue;
                if (school.LastDoctrineChangeYear.HasValue
                    && year - school.LastDoctrineChangeYear.Value < 20) continue;
                if (world.Schools.Count(s => s.Status == SchoolStatus.Active) >= _schools.Conf.MaxSchools) continue;
                double current = values[school.Doctrine];
                DoctrineCode highest = values.OrderByDescending(v => v.Value).ThenBy(v => v.Key).First().Key;
                double max = values[highest];
                if (highest == school.Doctrine || max - current < 0.25) continue;
                if (values.Any(v => v.Value < current - 1e-12)) continue;
                DecisionCandidate candidate = new DecisionCandidate
                {
                    CandidateKey = "CHANGE|" + highest,
                    ActionCode = "CHANGE_DOCTRINE",
                    TargetId = (int)highest,
                    Score = max - current,
                    Class = DecisionClass.High,
                    Legal = true
                };
                DecisionOutcome outcome = _decisions.Decide(world, new DecisionRequest
                {
                    StageCode = "SCHOOL_REACT",
                    DecisionCode = "CHANGE",
                    Year = year,
                    ActorId = school.Id,
                    Threshold = 0.05,
                    Candidates = new List<DecisionCandidate> { candidate }
                });
                if (outcome.Chosen != null)
                    _reactions.ChangeDoctrine(world, school, highest);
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
                int lecture = world.Houses.Count(h => h.SettlementId == settlement.Id
                    && h.Type == HouseType.Academy && h.State != HouseState.Destroyed
                    && h.State != HouseState.Underground);
                if (lecture < _schools.Conf.LectureSlots) return true;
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

        // ---------- 生成 ----------

        private void RunGenerationCheck(WorldState world, int year)
        {
            int active = world.Schools.Count(s => s.Status == SchoolStatus.Active);
            if (active >= _schools.Conf.MaxSchools) return;
            School player = _schools.GetPlayerSchool(world);
            bool mustGenerate;
            if (year == 30)
            {
                mustGenerate = player != null && _schools.HouseCount(world, player.Id) >= 2;
            }
            else
            {
                mustGenerate = active < 2;
            }
            if (year == 30 && !mustGenerate) return;

            bool forceContrarian = year == 60 && player != null
                && !world.Schools.Any(s => s.Status == SchoolStatus.Active
                    && s.Doctrine != player.Doctrine);
            if (!mustGenerate && !forceContrarian && active >= _schools.Conf.MaxSchools) return;

            AiPressure pressure = ComputePressure(world);
            DoctrineCode doctrine = ChooseDoctrine(world, pressure, forceContrarian, player);
            int settlementId = ChooseSpontaneousSettlement(world, doctrine, forceContrarian, player, year);
            if (settlementId == 0) return;
            School created = _schools.CreateAiSchool(world, doctrine, settlementId);
            if (created == null) return;
            _schools.AddEvent(world, year, "AI_SCHOOL_FOUNDED",
                created.Name + " 自发涌现（主张 " + doctrine + "，压力场）", created.Id, settlementId);
        }

        private DoctrineCode ChooseDoctrine(WorldState world, AiPressure pressure,
            bool forceContrarian, School player)
        {
            var values = new List<KeyValuePair<DoctrineCode, double>>
            {
                new KeyValuePair<DoctrineCode, double>(DoctrineCode.TongWen, pressure.TongWen),
                new KeyValuePair<DoctrineCode, double>(DoctrineCode.BaoYu, pressure.BaoYu),
                new KeyValuePair<DoctrineCode, double>(DoctrineCode.TongYi, pressure.TongYi)
            };
            if (forceContrarian && player != null)
                return values.Where(v => v.Key != player.Doctrine)
                    .OrderByDescending(v => v.Value).ThenBy(v => v.Key).First().Key;
            var missing = values.Where(v => !world.Schools.Any(s => s.Status == SchoolStatus.Active
                && s.Doctrine == v.Key)).ToList();
            var pool = missing.Count > 0 ? missing : values;
            return pool.OrderByDescending(v => v.Value).ThenBy(v => v.Key).First().Key;
        }

        private int ChooseSpontaneousSettlement(WorldState world, DoctrineCode doctrine,
            bool contrarian, School player, int year)
        {
            var candidates = new List<Settlement>();
            foreach (var settlement in world.Settlements.Where(s => s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id))
            {
                if (settlement.Population < _conf.MinSettlementPopulation) continue;
                if (!_schools.IsFavorable(world, doctrine, settlement.Id)) continue;
                int lectureCount = world.Houses.Count(h => h.SettlementId == settlement.Id
                    && h.Type == HouseType.Academy && h.State != HouseState.Destroyed
                    && h.State != HouseState.Underground);
                if (lectureCount >= _schools.Conf.LectureSlots) continue;
                double localSupport = world.Schools.Where(s => s.Status == SchoolStatus.Active)
                    .Sum(s => _schools.Support(world, s.Id, settlement.Id));
                if (localSupport > _conf.MaxLocalSchoolSupport) continue;
                candidates.Add(settlement);
            }
            if (candidates.Count == 0) return 0;
            if (contrarian && player != null)
            {
                return candidates
                    .OrderBy(s => _schools.Support(world, player.Id, s.Id))
                    .ThenBy(s => HashRng.Uniform01(world.Seed, year, "AI_SETTLE", doctrine.ToString(), s.Id, 0))
                    .First().Id;
            }
            return candidates.OrderByDescending(s => _schools.DoctrineAffinity(world, doctrine, s.Id))
                .ThenBy(s => HashRng.Uniform01(world.Seed, year, "AI_SETTLE", doctrine.ToString(), s.Id, 0))
                .First().Id;
        }

        // ---------- 5 年主窗口 ----------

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

            // 建舍：当前只在起始聚落补一座印坊，作为无政治条件下传播行动的载体。
            Settlement start = world.Settlements.FirstOrDefault(s => s.Id == school.StartSettlementId);
            if (start != null && _schools.HouseCount(world, school.Id) < capacity * _schools.Conf.HouseSoftLimitFactor
                && !world.Houses.Any(h => h.SchoolId == school.Id && h.SettlementId == start.Id
                    && (h.Type == HouseType.Printshop || h.Type == HouseType.Radio)
                    && h.State != HouseState.Destroyed)
                && start.Population >= _schools.Conf.HousePopulationMin)
            {
                int media = world.Houses.Count(h => h.SettlementId == start.Id
                    && (h.Type == HouseType.Printshop || h.Type == HouseType.Radio)
                    && h.State != HouseState.Destroyed && h.State != HouseState.Underground);
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == start.PolityId);
                bool allowed = _schools.Support(world, school.Id, start.Id) >= _schools.Conf.BuildMinSupport
                    || (polity != null && (_schools.HasActivePermit(world, school.Id, polity.Id)
                        || _schools.HasActiveDelegation(world, school.Id, polity.Id)))
                    || start.AutonomyLevel >= 2
                    || start.IsBlockaded;
                if (media < _schools.Conf.MediaSlots && allowed
                    && (polity == null || !_schools.IsSchoolSuppressed(world, school.Id, polity.Id)))
                {
                    double score = CandidateScore(world, school, start.Id, 0, 1.0) - 0.05;
                    if (score >= 0.05)
                        result.Add(new DecisionCandidate
                        {
                            CandidateKey = "BUILD|Printshop|" + start.Id,
                            ActionCode = "BUILD_Printshop",
                            TargetId = start.Id,
                            Score = score,
                            Class = DecisionClass.Open
                        });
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
                if (house.Type == HouseType.Academy)
                {
                    int cost = _schools.ActionCapacityCost(world, school.Id, SchoolActionType.TongWenLecture);
                    if (used + cost > capacity || _actions.IsSuppressedAt(world, school, house.SettlementId))
                        continue;
                    freeAcademies.Add(house);
                    if (_actions.HasLecturePermission(world, school, house.SettlementId))
                    {
                        AddActionCandidate(result, world, school, house, SchoolActionType.TongWenLecture, cost);
                        AddActionCandidate(result, world, school, house, SchoolActionType.ReverseLecture, cost);
                    }
                    AddActionCandidate(result, world, school, house, SchoolActionType.Conserve, cost);
                }
                else if (house.Type == HouseType.Printshop)
                {
                    int cost = _schools.ActionCapacityCost(world, school.Id, SchoolActionType.Print);
                    if (used + cost <= capacity && !_actions.IsSuppressedAt(world, school, house.SettlementId))
                        AddActionCandidate(result, world, school, house, SchoolActionType.Print, cost);
                }
                else if (house.Type == HouseType.Radio)
                {
                    int cost = _schools.ActionCapacityCost(world, school.Id, SchoolActionType.Broadcast);
                    if (used + cost <= capacity && !_actions.IsSuppressedAt(world, school, house.SettlementId))
                        AddActionCandidate(result, world, school, house, SchoolActionType.Broadcast, cost);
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
            CanonVersion canon = _schools.GetCurrentCanon(world, school.Id);
            if (canon != null && school.Standing >= _schools.Conf.CanonMinStanding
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
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active)
                .OrderBy(p => p.Id))
            {
                bool contact = world.Houses.Any(h => h.SchoolId == school.Id
                    && h.State != HouseState.Destroyed
                    && world.Settlements.Any(s => s.Id == h.SettlementId && s.PolityId == polity.Id))
                    || _reactions.SupportPopulationInPolity(world, school.Id, polity.Id) >= 50;
                if (!contact) continue;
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
            if (chosen.ActionCode == "BUILD_Printshop")
            {
                _actions.BuildHouse(world, school, HouseType.Printshop, chosen.TargetId);
                return;
            }
            if (chosen.ActionCode == "LOBBY")
            {
                _reactions.Lobby(world, school, chosen.TargetId);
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

        private static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}
