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
            var events = MajorEventList(world).Where(e => e.Year > world.Year - 50 && e.Year <= world.Year)
                .Select(e => e.Year + " " + e.Title).ToList();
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

        /// <summary>
        /// v1.12：档案「重大事件」汇总。规则：
        /// 1) 战争只在 WAR_ENDED 那一条写出结果（结局、领土变化、附加条款），宣战与逐场战役不再单列；
        /// 2) 所有政权/领土变化（灭国、附庸化、割地、迁都、政变、独立、并入附庸、宗主灭亡释放附庸）按时间顺序全部列出，且不重复；
        /// 3) 战争导致的领土变化只写在对应战争那一条，不再另列 SETTLEMENT_CEDED / VASSALIZED / POLITY_ANNEXED / PEACE_TERMS_SIGNED / VASSAL_INDEPENDENCE（按事件自带的"战争#ID"归属）。
        /// </summary>
        private List<WorldEvent> MajorEventList(WorldState world)
        {
            var result = new List<WorldEvent>();
            var seen = new HashSet<string>();
            foreach (var e in world.Events)
            {
                if (e.EventType == "WAR_ENDED")
                {
                    result.Add(new WorldEvent
                    {
                        Id = e.Id, Year = e.Year, EventType = e.EventType,
                        Title = WarOutcomeLine(world, e, DeclarationTextOf(world, e)),
                        Description = e.Description, PolityId = e.PolityId, SettlementId = e.SettlementId
                    });
                    continue;
                }
                if (!IsMajorNonWar(e)) continue;
                if (IsWarOwned(world, e)) continue;
                // 和约灭国已在 WAR_ENDED（结局：灭国）里写明，不再单列 POLITY_ANNEXED；非战争的合并/受降仍保留
                if (e.EventType == "POLITY_ANNEXED" && (e.Description ?? "").IndexOf("和约灭国", StringComparison.Ordinal) >= 0) continue;
                string key = e.EventType + "|" + e.Year + "|" + e.Id;
                if (!seen.Add(key)) continue;
                result.Add(e);
            }
            return result.OrderBy(e => e.Year).ThenBy(e => e.Id).ToList();
        }

        /// <summary>判断事件是否由和约/战争结算产生（自带"战争#ID"标记且该战争存在）：是则其领土/条款变化只在 WAR_ENDED 那条写。</summary>
        private static bool IsWarOwned(WorldState world, WorldEvent e)
        {
            string tag = WarTagOf(e);
            if (tag == null) return false;
            int warId;
            if (!int.TryParse(tag.Substring(4), out warId)) return false;
            return world.Wars.Any(w => w.Id == warId);
        }

        /// <summary>提取事件的"战争#ID"标记（PayloadJson 或 Description 前缀）；无标记返回 null。</summary>
        private static string WarTagOf(WorldEvent e)
        {
            string p = e.PayloadJson ?? "";
            if (p.StartsWith("战争#")) return p;
            string d = e.Description ?? "";
            int bar = d.IndexOf('|');
            if (bar > 0 && d.Substring(0, bar).StartsWith("战争#")) return d.Substring(0, bar);
            return null;
        }

        private static int WarIdOfEvent(WorldEvent endedEvent)
        {
            // WAR_ENDED.Title = "战争 #ID 结束: 状态"
            string t = endedEvent.Title ?? "";
            int at = t.IndexOf('#');
            if (at < 0) return 0;
            int start = at + 1, end = start;
            while (end < t.Length && char.IsDigit(t[end])) end++;
            int id;
            return int.TryParse(t.Substring(start, end - start), out id) ? id : 0;
        }

        /// <summary>是否属于「重大事件」：政权/领土变化事件 + 少量高权重非战争事件；战争、战斗、和约条款/割让等交由战争那条汇总。</summary>
        private static bool IsMajorNonWar(WorldEvent e)
        {
            switch (e.EventType)
            {
                // 政权/领土变化（全部列出，按年排序）。POLITY_ANNEXED 已由 WAR_ENDED 的"灭国"结果涵盖，不再单列；POLITY_COLLAPSED 保留以记录原因（全境被占/首都沦陷/宗主吞并等）。
                case "SETTLEMENT_CEDED":
                case "POLITY_COLLAPSED":
                case "VASSALIZED":
                case "VASSAL_ANNEXED":
                case "VASSAL_INDEPENDENCE":
                case "VASSAL_RELEASED":
                case "SETTLEMENT_INDEPENDENCE":
                case "COUP":
                case "CAPITAL_RELOCATED":
                case "STATE_CULTURE_CHANGE":
                    return true;
                // 非战争但保留的高权重事件
                case "SCHISM":
                case "MARTYR":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>取某场战争对应的宣战事件文本（"甲 向 乙 宣战（理由）"）。</summary>
        private static string DeclarationTextOf(WorldState world, WorldEvent ended)
        {
            int warId = WarIdOfEvent(ended);
            WorldEvent decl = world.Events.FirstOrDefault(x => x.EventType == "WAR_DECLARED"
                && (x.PayloadJson ?? "") == "战争#" + warId);
            return decl != null ? decl.Title : "战争 #" + warId;
        }

        /// <summary>把 WAR_ENDED 汇总成一行带结果的说明：战争谁对谁 + 结局（白和/胜方/附庸化/灭国/独立/割地）+ 附加条款。</summary>
        private static string WarOutcomeLine(WorldState world, WorldEvent e, string declaration)
        {
            string[] parts = (e.PayloadJson ?? "").Split('|');
            string kind = parts.Length > 0 ? parts[0] : "";
            string winner = parts.Length > 1 ? parts[1] : "";
            string loser = parts.Length > 2 ? parts[2] : "";
            string flags = parts.Length > 3 ? parts[3] : "";
            string changes = parts.Length > 4 ? parts[4] : "";
            int warId = WarIdOfEvent(e);
            // 本场战争的和约条款（PEACE_TERMS_SIGNED 已按战争归属；Description = "战争#ID|条款码；持续至第 N 年"）
            var clauseEvent = world.Events.FirstOrDefault(x => x.EventType == "PEACE_TERMS_SIGNED"
                && WarTagOf(x) == "战争#" + warId);
            string clauses = clauseEvent != null ? ClauseTextOf(clauseEvent) : "";
            // 割地摘要：把"聚落 #4（西原）割让给 北原国"压缩为聚落名（西原）
            var cededClauses = world.Events.Where(x => x.EventType == "SETTLEMENT_CEDED" && WarTagOf(x) == "战争#" + warId)
                .OrderBy(x => x.SettlementId ?? 0).Select(x => ShortCedeText(x.Title)).ToList();
            string sb = declaration + " 结局：" + kind;
            if (kind == "附庸化" && !string.IsNullOrEmpty(loser)) sb += "，" + loser + " 成为 " + winner + " 的附庸";
            else if (kind == "灭国" && !string.IsNullOrEmpty(loser)) sb += "，" + winner + " 灭 " + loser;
            else if (kind == "独立战争" && !string.IsNullOrEmpty(winner)) sb += "，" + winner + " 独立";
            else if (!string.IsNullOrEmpty(winner)) sb += "，" + winner + " 胜";
            if (kind == "白和" || kind == "停战") sb += "，占领归还";
            if (flags.IndexOf("CEDE", StringComparison.Ordinal) >= 0 && kind != "灭国" && cededClauses.Count > 0)
                sb += "；割地：" + string.Join("、", cededClauses);
            if (!string.IsNullOrEmpty(clauses)) sb += "；附加条款：" + clauses;
            return sb;
        }

        /// <summary>"聚落 #4（西原）割让给 北原国" → "西原"。</summary>
        private static string ShortCedeText(string title)
        {
            if (string.IsNullOrEmpty(title)) return "";
            int l = title.IndexOf('（'), r = title.IndexOf('）');
            if (l >= 0 && r > l) return title.Substring(l + 1, r - l - 1);
            return title;
        }

        /// <summary>把 PEACE_TERMS_SIGNED.Description 的"战争#ID|条款码；持续至第 N 年"转成中文"条款码（持续至第 N 年）"。</summary>
        private static string ClauseTextOf(WorldEvent clauseEvent)
        {
            string d = clauseEvent.Description ?? "";
            int bar = d.IndexOf('|');
            if (bar >= 0) d = d.Substring(bar + 1);
            return d;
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
                        // v1.13 重写（8.2 保育判据）：从“档案词形留存 + 政权引用”改为
                        //   “降低他国语言对本国的影响” —— 结业时本派守住的聚落数 ≥ N（本派仍在其生效：ConserveGuard 有效
                        //    或该聚落本派支持 ≥ 30 且未被外来词形同化），且档案词形留存 ≥ 8。
                        int archiveForms = PlayerArchiveFormsCurrent(world, player);
                        int guarded = World_GuardedSettlements(world, player);
                        bool cited = world.Polities.Any(p => p.AdoptedSchoolId == player.Id)
                            || world.Events.Any(e => e.EventType == "CANON_ADOPTED" && e.Title != null
                                && e.Title.Contains(player.Name))
                            || world.SchoolAchievements.Any(a => a.SchoolId == player.Id
                                && a.Code.Contains("ARCHIVE"));
                        // 结业时仍被本派守住的聚落（外来采纳被压低 或 本派支持成势）
                        claim = guarded >= 4 || (guarded >= 2 && archiveForms >= 8);
                        rule = "保育：结业时守住 ≥4 个聚落（降低他国语言影响：外来采纳被本派压低或本派支持成势），或守住 ≥2 个且档案词形留存 ≥8";
                        evidence = "守住聚落 " + guarded + "，档案词形仍在原聚落 " + archiveForms
                            + "，政权引用=" + (cited ? "是" : "否");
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
            string outcome, comment;
            if (claim && survived)
            {
                outcome = "成说";
                comment = "你的话成了这个世界的规矩";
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
                MajorEvents = MajorEventList(world).Select(e => e.Year + " " + e.Title).ToList(),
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

        /// <summary>v1.13 保育判据：结业时被本派“守住”（外来影响被压低）的聚落数。
        /// 口径：该聚落有本派未毁院舍（含地下），且（本派外来守御效果有效 或 该聚落本派支持 ≥ 30）。</summary>
        private int World_GuardedSettlements(WorldState world, School player)
        {
            var hasHouse = new HashSet<int>(world.Houses
                .Where(h => h.SchoolId == player.Id && h.State != HouseState.Destroyed)
                .Select(h => h.SettlementId));
            int count = 0;
            foreach (var st in world.Settlements.Where(s => s.Status == SettlementStatus.Active))
            {
                if (!hasHouse.Contains(st.Id)) continue;
                bool guardActive = ExclusiveEffectService.Active(world, ExclusiveEffectService.ConserveGuard, world.Year)
                    .Any(e => e.TargetId == st.Id && e.SchoolId == player.Id);
                double support = _schools.Support(world, player.Id, st.Id);
                if (guardActive || support >= 30) count++;
            }
            return count;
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
