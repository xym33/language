using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Schools;

namespace LinguaTide.Engine.Archives
{
    /// <summary>P10：50 年章节摘要、结业三问/世界挑战与只读语言史档案。</summary>
    public sealed class ArchiveService
    {
        private readonly GameConfig _config;
        private readonly LanguageEngine _language;
        private readonly SchoolService _schools;
        private readonly SchoolActionService _actions;

        public ArchiveService(GameConfig config, LanguageEngine language = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _language = language ?? new LanguageEngine(config);
            _schools = new SchoolService(config);
            _actions = new SchoolActionService(config, _schools);
        }

        public void CaptureIfDue(WorldState world)
        {
            if (world == null || world.Year < 50 || world.Year % 50 != 0) return;
            if (world.Summaries == null) world.Summaries = new List<WorldSummary>();
            if (!world.Summaries.Any(s => s.Year == world.Year))
                world.Summaries.Add(BuildSummary(world));
            // v1.11：结业第 300 年（与 8.3、10.2 第 33 条一致）；200 年为中期检查点，不再生成结局。
            if (world.Year >= Timeline.PrimaryValidationYear && world.Ending == null)
                world.Ending = BuildEnding(world);
        }

        public WorldSummary BuildSummary(WorldState world)
        {
            var activeSchools = world.Schools.Where(s => s.Status == SchoolStatus.Active)
                .OrderByDescending(s => s.Standing).ThenBy(s => s.Id).ToList();
            string schoolPattern = activeSchools.Count == 0 ? "无在册学派"
                : activeSchools.Count + " 所：" + string.Join("；", activeSchools.Take(4).Select(s =>
                    s.Name + "(" + s.Doctrine + "," + s.Standing.ToString("0.#") + "名望," +
                    world.Houses.Count(h => h.SchoolId == s.Id && h.State != HouseState.Destroyed) + "院舍)"));
            string language = BuildLanguageIndex(world);
            var events = MajorEvents(world, world.Year - 50, world.Year).Take(3).ToList();
            if (events.Count == 0) events.Add("本 50 年无重大事件");
            return new WorldSummary
            {
                Year = world.Year,
                SchoolPattern = schoolPattern,
                LanguageIndex = language,
                MajorEvents = events,
                NextWatch = BuildNextWatch(world)
            };
        }

        private string BuildLanguageIndex(WorldState world)
        {
            var active = world.Settlements.Where(s => s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id).ToList();
            double average = 100;
            if (active.Count > 1)
            {
                double sum = 0; int pairs = 0;
                for (int i = 0; i < active.Count; i++)
                    for (int j = i + 1; j < active.Count; j++)
                    {
                        sum += Effective(world, active[i].Id, active[j].Id);
                        pairs++;
                    }
                average = pairs > 0 ? sum / pairs : 100;
            }
            var core = new HashSet<int>(world.Meanings.Where(m => m.IsCore).Select(m => m.Id));
            double diversity = 0;
            if (core.Count > 0)
            {
                diversity = core.Average(id => world.Lexicon.Where(e => e.MeaningId == id
                    && active.Any(s => s.Id == e.SettlementId)).Select(e => e.CurrentForm)
                    .Distinct().Count());
            }
            return "平均有效互通度 " + average.ToString("0.0") + "；最大语支数 " +
                   CountLanguageGroups(world, active) + "；核心词平均词形数 " + diversity.ToString("0.00");
        }

        private int CountLanguageGroups(WorldState world, List<Settlement> active)
        {
            var parent = active.ToDictionary(s => s.Id, s => s.Id);
            Func<int, int> find = null;
            find = id => parent[id] == id ? id : (parent[id] = find(parent[id]));
            for (int i = 0; i < active.Count; i++)
                for (int j = i + 1; j < active.Count; j++)
                {
                    if (Effective(world, active[i].Id, active[j].Id) < 70) continue;
                    int a = find(active[i].Id), b = find(active[j].Id);
                    if (a != b) parent[a] = b;
                }
            return active.Select(s => find(s.Id)).Distinct().Count();
        }

        private IEnumerable<string> MajorEvents(WorldState world, int fromYear, int toYear)
        {
            return world.Events.Where(e => e.Year > fromYear && e.Year <= toYear)
                .OrderByDescending(EventWeight).ThenBy(e => e.Year).ThenBy(e => e.Id)
                .Select(e => e.Year + " " + e.Title);
        }

        private static int EventWeight(WorldEvent e)
        {
            switch (e.EventType)
            {
                case "WAR_DECLARED": return 90;
                case "SETTLEMENT_CEDED": return 88;
                case "POLITY_COLLAPSED": return 87;
                case "COUP": return 86;
                case "STATE_CULTURE_CHANGE": return 85;
                case "CULTURE_SHIFT": return 82;
                case "CANON_ADOPTED": return 80;
                case "CANON_ABOLISHED": return 79;
                case "WAR_ENDED": return 78;
                case "SCHOOL_FOUNDED": return 74;
                case "SCHISM": return 72;
                case "MARTYR": return 70;
                case "LANGUAGE_CASUS_BELLI": return 68;
                case "CITY_FOUNDED": return 55;
                default: return 10;
            }
        }

        private static string BuildNextWatch(WorldState world)
        {
            var warning = world.Settlements.Where(p => p.Status == SettlementStatus.Active
                && p.LowLinguisticYears > 0 && p.LowLinguisticYears < 3)
                .OrderByDescending(p => p.LowLinguisticYears).ThenBy(p => p.Id).FirstOrDefault();
            if (warning != null)
                return warning.Name + " 语言整合度低于 0.50，已连续 " + warning.LowLinguisticYears +
                    " 年；再积累 " + (3 - warning.LowLinguisticYears) + " 年触发治理惩罚";
            int wars = world.Wars.Count(w => w.State == WarState.Active);
            if (wars > 0) return wars + " 场战争仍在进行，关注议和阈值与割让";
            var culture = world.Polities.Where(p => p.Status == PolityStatus.Active
                && p.StateCultureCandidateId.HasValue).OrderByDescending(p => p.StateCultureShareYears)
                .FirstOrDefault();
            if (culture != null)
                return culture.Name + " 的国家文化候选已连续 " + culture.StateCultureShareYears +
                    " 年；满 5 年后将在下一次 10 年复盘切换";
            var marginal = world.Schools.Where(s => s.Status == SchoolStatus.Active && s.NoHouseYears > 0)
                .OrderByDescending(s => s.NoHouseYears).FirstOrDefault();
            if (marginal != null)
                return marginal.Name + " 已 " + marginal.NoHouseYears + " 年无院舍，20 年后将边缘化";
            return "暂无迫近阈值；继续观察学派竞争、交通线与战争的长期积累";
        }

        public WorldEnding BuildEnding(WorldState world)
        {
            School player = world.Schools.FirstOrDefault(s => s.IsPlayer);
            bool claim = false;
            string rule = "无玩家学派", evidence = "本局没有玩家学派，按世界状态照常结算";
            if (player != null)
            {
                switch (player.Doctrine)
                {
                    case DoctrineCode.TongWen:
                    {
                        int adopted = world.Polities.Count(p => p.Status == PolityStatus.Active
                            && p.AdoptedSchoolId == player.Id);
                        int historical = world.Events.Where(e => e.EventType == "CANON_ADOPTED"
                                && e.Title != null && e.Title.Contains(player.Name) && e.PolityId.HasValue)
                            .Select(e => e.PolityId.Value).Distinct().Count();
                        int spread = CurrentCanonFormSpread(world, player);
                        claim = adopted >= 2 || historical >= 2 || (adopted >= 1 && spread >= 6);
                        rule = "同文：≥2 个存续政权采经典，或 1 个政权采经典且范本进入 ≥6 聚落";
                        evidence = "当前采经典政权 " + adopted + "，历史采经典政权 " + historical +
                            "，当前范本覆盖聚落 " + spread;
                        break;
                    }
                    case DoctrineCode.BaoYu:
                    {
                        int archiveForms = PlayerArchiveFormsCurrent(world, player);
                        bool cited = world.Polities.Any(p => p.AdoptedSchoolId == player.Id)
                            || world.Events.Any(e => e.EventType == "CANON_ADOPTED" && e.Title != null
                                && e.Title.Contains(player.Name))
                            || world.SchoolAchievements.Any(a => a.SchoolId == player.Id
                                && a.Code.Contains("ARCHIVE"));
                        claim = archiveForms >= 8 && cited;
                        rule = "保育：档案中 ≥8 个记录词形仍在原聚落，且政权引用过档案";
                        evidence = "仍在原聚落的档案词形 " + archiveForms + "，政权引用=" + (cited ? "是" : "否");
                        break;
                    }
                    case DoctrineCode.TongYi:
                    {
                        int pairs = 0;
                        foreach (var action in world.SchoolActions.Where(a => a.SchoolId == player.Id
                            && a.Type == SchoolActionType.Translate))
                        {
                            House a = world.Houses.FirstOrDefault(h => h.Id == action.HouseId);
                            House b = world.Houses.FirstOrDefault(h => h.Id == action.PartnerHouseId);
                            if (a != null && b != null && Effective(world, a.SettlementId, b.SettlementId) >= 65)
                                pairs++;
                        }
                        claim = pairs >= 3;
                        rule = "通译：≥3 对通译聚落结业有效互通度 ≥65%（当前实现按现行有效互通度核验）";
                        evidence = "现存通译行动中达到 ≥65 的对数 " + pairs;
                        break;
                    }
                }
            }
            bool survived = player != null && player.Status == SchoolStatus.Active
                && world.Houses.Any(h => h.SchoolId == player.Id && h.State != HouseState.Destroyed)
                && _schools.SupportPopulation(world, player.Id) >= 100;
            double heritage = 0;
            int maxSpread = 0;
            if (player != null)
            {
                var pairs = new HashSet<string>();
                foreach (var version in world.Canons.Where(c => c.SchoolId == player.Id)
                    .SelectMany(c => c.Versions))
                    foreach (var form in version.Forms)
                    {
                        string key = form.MeaningId + "|" + form.Form;
                        if (!pairs.Add(key)) continue;
                        if (world.Settlements.Any(s => s.Status == SettlementStatus.Active
                            && world.Lexicon.Any(e => e.SettlementId == s.Id && e.MeaningId == form.MeaningId
                                && e.CurrentForm == form.Form)))
                        {
                            heritage++;
                            maxSpread = Math.Max(maxSpread, FormSettlementCount(world, form.MeaningId, form.Form));
                        }
                    }
                heritage = pairs.Count == 0 ? 0 : heritage / pairs.Count;
            }
            var challenge = EvaluateChallenge(world);
            string outcome, comment;
            if (claim && survived)
            {
                outcome = "成说";
                comment = "你的话成了这个世界的规矩";
            }
            else if (!claim && challenge.Met && world.Challenge != WorldChallengeCode.Free)
            {
                outcome = "世界自己长成了";
                comment = "你输了，可你要的世界以另一种方式到了";
            }
            else if (survived)
            {
                outcome = "地方相";
                comment = "守住了几座城，没能说动世界";
            }
            else if (!survived && heritage >= 0.5)
            {
                outcome = "被吸纳";
                comment = "你的学派没了，词进了别人的书";
            }
            else
            {
                outcome = "边缘化";
                comment = "300 年后只剩一页档案";
            }
            return new WorldEnding
            {
                Year = world.Year,
                ClaimEstablished = claim,
                ClaimRule = rule,
                ClaimEvidence = evidence,
                SchoolSurvived = survived,
                SurvivalText = player == null ? "无玩家学派"
                    : (player.Status == SchoolStatus.Active ? "存续（院舍与支持人口达标）" : "未存续（" + player.Status + "）"),
                HeritageRatio = heritage,
                MaxFormSettlements = maxSpread,
                Outcome = outcome,
                Comment = comment,
                Challenge = world.Challenge,
                ChallengeMet = challenge.Met,
                ChallengeDetail = challenge.Detail
            };
        }

        private sealed class ChallengeResult
        {
            public bool Met { get; set; }
            public string Detail { get; set; }
        }

        private ChallengeResult EvaluateChallenge(WorldState world)
        {
            var active = world.Settlements.Where(s => s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id).ToList();
            if (world.Challenge == WorldChallengeCode.Free)
                return new ChallengeResult { Met = true, Detail = "自由模式：不设世界挑战" };
            if (world.Challenge == WorldChallengeCode.ShuTongWen)
            {
                int min = 100;
                for (int i = 0; i < active.Count; i++)
                    for (int j = i + 1; j < active.Count; j++)
                        min = Math.Min(min, Effective(world, active[i].Id, active[j].Id));
                return new ChallengeResult
                {
                    Met = min >= 80,
                    Detail = "所有仍存在聚落两两有效互通度最低 " + min + "（目标 ≥80）"
                };
            }
            if (world.Challenge == WorldChallengeCode.BabelTower)
            {
                for (int i = 0; i < active.Count; i++)
                    for (int j = i + 1; j < active.Count; j++)
                        for (int k = j + 1; k < active.Count; k++)
                            if (Effective(world, active[i].Id, active[j].Id) <= 50
                                && Effective(world, active[i].Id, active[k].Id) <= 50
                                && Effective(world, active[j].Id, active[k].Id) <= 50)
                                return new ChallengeResult
                                {
                                    Met = true,
                                    Detail = "存在 3 个两两有效互通度 ≤50 的聚落：" +
                                        active[i].Name + "、" + active[j].Name + "、" + active[k].Name
                                };
                return new ChallengeResult
                {
                    Met = false,
                    Detail = "尚无 3 个两两有效互通度 ≤50 的聚落"
                };
            }
            var core = world.Meanings.Where(m => m.IsCore).ToList();
            int divergent = 0;
            foreach (var meaning in core)
            {
                int forms = active.SelectMany(s => world.Lexicon.Where(e => e.SettlementId == s.Id
                    && e.MeaningId == meaning.Id).Select(e => e.CurrentForm)).Distinct().Count();
                if (forms >= 3) divergent++;
            }
            return new ChallengeResult
            {
                Met = divergent >= 10,
                Detail = "20 个核心词中有 3 种以上当前词形的词数 " + divergent + "（目标 ≥10）"
            };
        }

        public WorldArchive BuildArchive(WorldState world)
        {
            var player = world.Schools.FirstOrDefault(s => s.IsPlayer);
            var archive = new WorldArchive
            {
                WorldlineId = world.WorldlineId,
                Seed = world.Seed,
                Year = world.Year,
                Challenge = world.Challenge,
                Ending = world.Ending,
                Summaries = world.Summaries ?? new List<WorldSummary>(),
                LanguageIndex = BuildLanguageIndex(world),
                ActiveSchools = world.Schools.Count(s => s.Status == SchoolStatus.Active),
                ActivePolities = world.Polities.Count(p => p.Status == PolityStatus.Active),
                ActiveWars = world.Wars.Count(w => w.State == WarState.Active),
                MajorEvents = world.Events.OrderByDescending(EventWeight).ThenBy(e => e.Year)
                    .Take(30).Select(e => e.Year + " " + e.Title).ToList(),
                DecisionLogCount = world.AIDecisionLogs.Count,
                DecisionLogSamples = world.AIDecisionLogs.OrderByDescending(l => l.Year)
                    .Take(20).Select(l => l.Year + " " + l.StageCode + "/" + l.DecisionCode +
                        " → " + (l.ChosenKey ?? "无") ).ToList(),
                Achievements = world.SchoolAchievements.Where(a => player != null && a.SchoolId == player.Id)
                    .OrderBy(a => a.Year).Select(a => a.Year + " " + a.Description).ToList(),
                WordMuseum = BuildMuseum(world)
            };
            if (player != null)
            {
                var canon = _schools.GetCurrentCanon(world, player.Id);
                archive.CanonForms = canon == null ? new List<CanonUsage>() : canon.Forms.Select(f => new CanonUsage
                {
                    MeaningId = f.MeaningId,
                    Form = f.Form,
                    Settlements = FormSettlementCount(world, f.MeaningId, f.Form),
                    AdoptedByPolities = world.Polities.Count(p => p.Status == PolityStatus.Active
                        && p.AdoptedSchoolId == player.Id)
                }).ToList();
            }
            archive.CanonForms = archive.CanonForms ?? new List<CanonUsage>();
            archive.WordMuseum = archive.WordMuseum ?? new List<WordMuseumEntry>();
            archive.Summaries = archive.Summaries ?? new List<WorldSummary>();
            archive.Achievements = archive.Achievements ?? new List<string>();
            archive.DecisionLogSamples = archive.DecisionLogSamples ?? new List<string>();
            archive.MajorEvents = archive.MajorEvents ?? new List<string>();
            return archive;
        }

        private List<WordMuseumEntry> BuildMuseum(WorldState world)
        {
            var current = new HashSet<string>(world.Lexicon.Select(e => e.SettlementId + "|" +
                e.MeaningId + "|" + e.CurrentForm));
            var result = new List<WordMuseumEntry>();
            foreach (var item in world.FormHistory.GroupBy(h => h.SettlementId + "|" + h.MeaningId + "|" + h.NewForm)
                .OrderByDescending(g => g.Max(x => x.Year)).Take(30))
            {
                var first = item.First();
                var meaning = world.Meanings.FirstOrDefault(m => m.Id == first.MeaningId);
                var settlement = world.Settlements.FirstOrDefault(s => s.Id == first.SettlementId);
                string category = first.Cause == "REVIVAL" ? "复兴"
                    : first.Cause == "REFUGEE" ? "难民注入"
                    : current.Contains(first.SettlementId + "|" + first.MeaningId + "|" + first.NewForm)
                        ? "经典推广" : "消失/濒危";
                result.Add(new WordMuseumEntry
                {
                    Meaning = meaning != null ? meaning.Name : first.MeaningId.ToString(),
                    Form = first.NewForm,
                    Settlement = settlement != null ? settlement.Name : first.SettlementId.ToString(),
                    Category = category
                });
            }
            return result;
        }

        private int FormSettlementCount(WorldState world, int meaningId, string form)
        {
            return world.Settlements.Count(s => s.Status == SettlementStatus.Active
                && world.Lexicon.Any(e => e.SettlementId == s.Id && e.MeaningId == meaningId
                    && e.CurrentForm == form));
        }

        private int CurrentCanonFormSpread(WorldState world, School player)
        {
            var canon = _schools.GetCurrentCanon(world, player.Id);
            if (canon == null) return 0;
            return canon.Forms.Max(f => FormSettlementCount(world, f.MeaningId, f.Form));
        }

        private int PlayerArchiveFormsCurrent(WorldState world, School player)
        {
            var archives = world.LanguageArchives.Where(a => a.SchoolId == player.Id).ToList();
            if (archives.Count == 0)
            {
                var canon = _schools.GetCurrentCanon(world, player.Id);
                return canon == null ? 0 : canon.Forms.Count(f => world.Lexicon.Any(e =>
                    e.SettlementId == player.StartSettlementId && e.MeaningId == f.MeaningId
                    && e.CurrentForm == f.Form));
            }
            return archives.SelectMany(a => a.Forms.Select(f => a.SettlementId + "|" + f.MeaningId + "|" + f.Form))
                .Distinct().Count(key =>
                {
                    var parts = key.Split('|');
                    return world.Lexicon.Any(e => e.SettlementId == int.Parse(parts[0])
                        && e.MeaningId == int.Parse(parts[1]) && e.CurrentForm == parts[2]);
                });
        }

        private int Effective(WorldState world, int a, int b)
        {
            if (a == b) return 100;
            int form = _language.GetFormIntelligibility(world, a, b);
            return Math.Min(100, form + (int)Math.Round(
                _actions.EffectiveIntelligibilityBonus(world, a, b)));
        }
    }

    public sealed class WorldArchive
    {
        public string WorldlineId { get; set; }
        public string Seed { get; set; }
        public int Year { get; set; }
        public WorldChallengeCode Challenge { get; set; }
        public WorldEnding Ending { get; set; }
        public List<WorldSummary> Summaries { get; set; }
        public string LanguageIndex { get; set; }
        public int ActiveSchools { get; set; }
        public int ActivePolities { get; set; }
        public int ActiveWars { get; set; }
        public List<string> MajorEvents { get; set; }
        public List<CanonUsage> CanonForms { get; set; }
        public List<WordMuseumEntry> WordMuseum { get; set; }
        public List<string> DecisionLogSamples { get; set; }
        public int DecisionLogCount { get; set; }
        public List<string> Achievements { get; set; }
    }

    public sealed class CanonUsage
    {
        public int MeaningId { get; set; }
        public string Form { get; set; }
        public int Settlements { get; set; }
        public int AdoptedByPolities { get; set; }
    }

    public sealed class WordMuseumEntry
    {
        public string Meaning { get; set; }
        public string Form { get; set; }
        public string Settlement { get; set; }
        public string Category { get; set; }
    }
}
