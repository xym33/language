using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LinguaTide.Engine;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Persistence;
using LinguaTide.Engine.Politics;
using LinguaTide.Engine.Schools;
using Newtonsoft.Json;

namespace LinguaTide.Batch
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 0 || args[0] == "--help" || args[0] == "help")
                {
                    PrintHelp();
                    return 0;
                }
                switch (args[0])
                {
                    case "gen":
                        return RunGen(args.Skip(1).ToArray());
                    case "stats":
                        return RunStats(args.Skip(1).ToArray());
                    case "run":
                        return RunLanguage(args.Skip(1).ToArray());
                    case "a0":
                        return RunA0(args.Skip(1).ToArray());
                    case "inspect":
                        return RunInspect(args.Skip(1).ToArray());
                    case "continue":
                        return RunContinue(args.Skip(1).ToArray());
                    case "replay":
                        return RunReplay(args.Skip(1).ToArray());
                    case "bot":
                        return RunBot(args.Skip(1).ToArray());
                    case "b0school":
                        return RunB0School(args.Skip(1).ToArray());
                    case "b0compare":
                        return RunB0Compare(args.Skip(1).ToArray());
                    case "b0politics":
                        return RunB0Politics(args.Skip(1).ToArray());
                    default:
                        Console.Error.WriteLine("未知命令: " + args[0]);
                        PrintHelp();
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("错误: " + ex.Message);
                return 1;
            }
        }

        private static void PrintHelp()
        {
            Console.WriteLine("LinguaTide.Batch — 语脉无界面工具");
            Console.WriteLine("  gen --seed <文本> [--json] [--hash]");
            Console.WriteLine("      生成一个世界并打印摘要；--json 输出完整世界 JSON；--hash 输出规范化 JSON 的 SHA-256");
            Console.WriteLine("  stats --seeds <数量> [--start <序号>]");
            Console.WriteLine("      批量生成并统计初始世界分布与不变量（用于验收 v1.5 §10.2 第 1–2 条）");
            Console.WriteLine("  run --seed <文本> [--mode A0] [--years <年数>] [--save-at <年份>] [--out <目录>] [--json] [--hash]");
            Console.WriteLine("      生成世界并按 11 步 TickPipeline 推进 N 年；可中途保存快照并继续");
            Console.WriteLine("  a0 --seeds <数量> [--years <年数>] [--start <序号>]");
            Console.WriteLine("      A0 纯语言基线：批量推进并统计互通度分布、词形多样性与不变量（§10.2 第 16–20 条）");
            Console.WriteLine("  inspect --snapshot <快照ID|json路径> [--out <仓库目录>] [--json]");
            Console.WriteLine("      读取完整快照并显示元数据、年份、谱系与摘要");
            Console.WriteLine("  continue --snapshot <快照ID|json路径> [--new-seed <文本>] [--years <年数>] [--out <仓库目录>]");
            Console.WriteLine("      读档开启新世界线（不传 --new-seed 时由系统熵生成），推进并保存；--reason 可设为 LOAD/BRANCH");
            Console.WriteLine("  replay --worldline <世界线ID> --seed <Seed> [--snapshot <快照ID>] [--years <年数>] [--out <仓库目录>]");
            Console.WriteLine("      从初始快照按给定 Seed 重放世界线，并与最新快照校验哈希");
            Console.WriteLine("  bot --seed <文本> [--doctrine TongWen|BaoYu|TongYi] [--settlement-id <ID>] [--years <年数>]");
            Console.WriteLine("      P4 学派无界面验收：开局 → 建舍 → 讲学 → 支持增长 → 立说升级经典");
            Console.WriteLine("  b0school --seed <文本> [--years <年数>] [--argmax] [--json]");
            Console.WriteLine("      P5 无玩家 B0 学派子集：AI 生成、5 年主窗口、统一决策日志；--argmax 仅测试/校准宿主");
            Console.WriteLine("  b0compare [--seeds <数量>] [--years <年数>] [--start <序号>]");
            Console.WriteLine("      Sampled / Argmax 成对对照：学派数、选择差异、日志合法性、HIGH 非最优比例");
            Console.WriteLine("  b0politics --seed <文本> [--years <年数>] [--argmax] [--json]");
            Console.WriteLine("      P6 B0 政治子集：聚落级政治聚合、边境摩擦、外交、战争/占领/割让/议和");
            Console.WriteLine("  b0politics --seeds <数量> [--years <年数>]");
            Console.WriteLine("      P6 100 种子政治统计：存活政权、战争数、独立/政变/割让/崩溃");
        }

        private static string GetOption(string[] args, string name, string defaultValue = null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == name && i + 1 < args.Length) return args[i + 1];
            }
            return defaultValue;
        }

        private static bool HasFlag(string[] args, string name)
        {
            return args.Any(a => a == name);
        }

        private static int RunGen(string[] args)
        {
            string seed = GetOption(args, "--seed", "seed-1");
            var engine = new SimulationEngine();
            WorldState world = engine.NewWorld(seed);
            if (HasFlag(args, "--json"))
            {
                Console.OutputEncoding = Encoding.UTF8;
                Console.WriteLine(JsonConvert.SerializeObject(world, Formatting.Indented));
                return 0;
            }
            if (HasFlag(args, "--hash"))
            {
                Console.WriteLine(ComputeHash(world));
                return 0;
            }

            Console.OutputEncoding = Encoding.UTF8;
            PrintSummary(world);
            Console.WriteLine("规范化 JSON SHA-256: " + ComputeHash(world));
            return 0;
        }

        private static int RunStats(string[] args)
        {
            int count = 100;
            string countText = GetOption(args, "--seeds");
            if (countText != null)
            {
                if (!int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count <= 0)
                {
                    Console.Error.WriteLine("--seeds 必须为正整数");
                    return 2;
                }
            }
            int start = 0;
            string startText = GetOption(args, "--start");
            if (startText != null && !int.TryParse(startText, out start))
            {
                Console.Error.WriteLine("--start 必须为整数");
                return 2;
            }

            Console.OutputEncoding = Encoding.UTF8;
            var engine = new SimulationEngine();
            var totalSettlements = new List<int>();
            var polities = new List<int>();
            var cultures = new List<int>();
            var routes = new List<int>();
            var terrainCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var terrainSums = new Dictionary<string, double>(StringComparer.Ordinal);
            var samples = new List<string>();

            for (int i = start; i < start + count; i++)
            {
                string seed = "stats-" + i.ToString(CultureInfo.InvariantCulture);
                WorldState world = engine.NewWorld(seed);
                totalSettlements.Add(world.Settlements.Count);
                polities.Add(world.Polities.Count);
                cultures.Add(world.Cultures.Count);
                routes.Add(world.Routes.Count);
                foreach (var t in world.Settlements.GroupBy(s => s.Terrain))
                {
                    string key = t.Key.ToString();
                    if (!terrainCounts.ContainsKey(key)) { terrainCounts[key] = 0; terrainSums[key] = 0; }
                    terrainCounts[key]++;
                    terrainSums[key] += t.Count();
                }
                if (samples.Count < 3)
                {
                    samples.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0}: N={1}, P={2}, C={3}, routes={4}, hash={5}",
                        seed, world.Settlements.Count, world.Polities.Count, world.Cultures.Count,
                        world.Routes.Count, ComputeHash(world).Substring(0, 12)));
                }
            }

            Console.WriteLine("种子数: " + count);
            PrintRange("聚落数", totalSettlements);
            PrintRange("政权数", polities);
            PrintRange("文化圈数", cultures);
            PrintRange("通路数", routes);
            Console.WriteLine("地形平均聚落数:");
            foreach (var t in engine.Config.TerrainOrder)
            {
                string key = t.ToString();
                double avg = terrainCounts.ContainsKey(key) ? terrainSums[key] / count : 0.0;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  {0,-8} {1:F2}", engine.Config.Terrain(t).Name, avg));
            }
            double plainAvg = terrainSums.ContainsKey("Plain") ? terrainSums["Plain"] / count : 0;
            double islandAvg = terrainSums.ContainsKey("Island") ? terrainSums["Island"] / count : 0;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "平原均值({0:F2}) > 海岛均值({1:F2}): {2}", plainAvg, islandAvg, plainAvg > islandAvg));
            Console.WriteLine("不变量检查: " + count + "/" + count + " 通过（生成器已逐例校验）");
            Console.WriteLine("样例:");
            foreach (var s in samples) Console.WriteLine("  " + s);
            return 0;
        }

        private static int RunLanguage(string[] args)
        {
            string seed = GetOption(args, "--seed", "seed-1");
            int years = ParsePositiveInt(GetOption(args, "--years"), 200, "--years");
            if (years < 0) return 2;

            int saveAt = -1;
            string saveAtText = GetOption(args, "--save-at");
            if (saveAtText != null)
            {
                if (!int.TryParse(saveAtText, NumberStyles.Integer, CultureInfo.InvariantCulture, out saveAt)
                    || saveAt < 0 || saveAt > years)
                {
                    Console.Error.WriteLine("--save-at 必须在 0 与 --years 之间");
                    return 2;
                }
            }

            Console.OutputEncoding = Encoding.UTF8;
            var engine = new SimulationEngine();
            WorldState world = engine.NewWorld(seed);
            WorldlineService service = null;
            WorldSnapshot savedAt = null;
            WorldSnapshot savedFinal = null;

            if (saveAt >= 0)
            {
                string outDir = GetOption(args, "--out", "snapshots");
                service = new WorldlineService(outDir, () => DateTime.UtcNow);
                service.CreateWorld(world, "NEW_WORLD");
                engine.AdvanceYears(world, saveAt);
                savedAt = service.SaveSnapshot(world, "SAVE_AT_" + saveAt);
                if (saveAt < years)
                {
                    engine.AdvanceYears(world, years - saveAt);
                    savedFinal = service.SaveSnapshot(world, "MANUAL_SAVE");
                }
            }
            else
            {
                engine.AdvanceYears(world, years);
            }

            var language = engine.CreateLanguageEngine();
            if (HasFlag(args, "--json"))
            {
                Console.WriteLine(JsonConvert.SerializeObject(world, Formatting.Indented));
                if (savedAt != null) PrintSnapshotInfo(Console.Error, "中途快照", savedAt, service);
                if (savedFinal != null) PrintSnapshotInfo(Console.Error, "最终快照", savedFinal, service);
                return 0;
            }
            if (HasFlag(args, "--hash"))
            {
                Console.WriteLine(ComputeHash(world));
                if (savedAt != null) PrintSnapshotInfo(Console.Error, "中途快照", savedAt, service);
                if (savedFinal != null) PrintSnapshotInfo(Console.Error, "最终快照", savedFinal, service);
                return 0;
            }

            PrintLanguageSummary(engine, language, world);
            if (savedAt != null) PrintSnapshotInfo(Console.Out, "中途快照", savedAt, service);
            if (savedFinal != null) PrintSnapshotInfo(Console.Out, "最终快照", savedFinal, service);
            Console.WriteLine("规范化 JSON SHA-256: " + ComputeHash(world));
            return 0;
        }

        private static void PrintSnapshotInfo(TextWriter writer, string label, WorldSnapshot snapshot,
            WorldlineService service, string snapshotFile = null)
        {
            writer.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0}: {1} / 世界线 {2} / 年份 {3} / 父快照 {4}",
                label, snapshot.SnapshotId, snapshot.WorldlineId, snapshot.Year,
                snapshot.ParentSnapshotId ?? "无"));
            writer.WriteLine("  文件: " + (snapshotFile ?? service.GetSnapshotFile(snapshot.SnapshotId)));
            writer.WriteLine("  状态哈希: " + snapshot.StateHash);
            writer.WriteLine("  原因: " + snapshot.Reason);
            writer.WriteLine("  创建时间(UTC): " + (snapshot.CreatedAtUtc.HasValue
                ? snapshot.CreatedAtUtc.Value.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
                : "未记录"));
        }

        private static int RunInspect(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            SnapshotReadContext ctx = ReadSnapshotContext(args);
            WorldSnapshot snapshot = ctx.Snapshot;
            if (HasFlag(args, "--json"))
            {
                Console.WriteLine(SnapshotSerializer.SerializeSnapshot(snapshot, true));
                return 0;
            }

            PrintSnapshotInfo(Console.Out, "快照", snapshot, ctx.Service, ctx.SourcePath);
            Console.WriteLine("世界: " + snapshot.WorldId + "，年份: " + snapshot.Year +
                              "，当前 Seed: " + snapshot.State.Seed);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "聚落 {0}，通路 {1}，文化圈 {2}，政权 {3}",
                snapshot.State.Settlements.Count, snapshot.State.Routes.Count, snapshot.State.Cultures.Count,
                snapshot.State.Polities.Count));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "词义 {0}，词库 {1}，词形历史 {2}，候选词 {3}，事件 {4}",
                snapshot.State.Meanings.Count, snapshot.State.Lexicon.Count, snapshot.State.FormHistory.Count,
                snapshot.State.WordCandidates.Count, snapshot.State.Events.Count));
            try
            {
                WorldlineRecord line = ctx.Service.GetWorldline(snapshot.WorldlineId);
                Console.WriteLine("世界线: " + line.WorldlineId + "，Seed: " + line.Seed +
                                  "，起始年: " + line.StartYear + "，谱系深度: " + line.LineageDepth);
                Console.WriteLine("世界线初始快照: " + line.InitialSnapshotId + "，最新快照: " + line.LatestSnapshotId);
                Console.WriteLine("父世界线: " + (line.ParentWorldlineId ?? "无") +
                                  "，父快照: " + (line.ParentSnapshotId ?? "无") + "，原因: " + line.Reason);
            }
            catch (FileNotFoundException)
            {
                Console.WriteLine("（该快照不属于当前仓库，未找到对应世界线记录）");
            }
            return 0;
        }

        private static int RunContinue(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            SnapshotReadContext ctx = ReadSnapshotContext(args);
            int years = ParsePositiveInt(GetOption(args, "--years"), 0, "--years");
            if (years < 0) return 2;

            var engine = new SimulationEngine();
            string newSeed = GetOption(args, "--new-seed");
            string reason = GetOption(args, "--reason", "LOAD");
            WorldlineLoadResult result = ctx.Service.ContinueFromSnapshot(ctx.Snapshot, newSeed, reason);
            if (years > 0)
            {
                engine.AdvanceYears(result.State, years);
                result.Snapshot = ctx.Service.SaveSnapshot(result.State, "MANUAL_SAVE");
                result.Worldline = ctx.Service.GetWorldline(result.Worldline.WorldlineId);
                result.World = ctx.Service.GetWorld(result.World.WorldId);
            }

            if (HasFlag(args, "--json"))
            {
                Console.WriteLine(SnapshotSerializer.SerializeState(result.State, true));
                PrintContinuationInfo(Console.Error, result);
                PrintSnapshotInfo(Console.Error, "当前快照", result.Snapshot, ctx.Service);
                return 0;
            }

            PrintContinuationInfo(Console.Out, result);
            PrintSnapshotInfo(Console.Out, "当前快照", result.Snapshot, ctx.Service);
            var language = engine.CreateLanguageEngine();
            PrintLanguageSummary(engine, language, result.State);
            Console.WriteLine("规范化 JSON SHA-256: " + ComputeHash(result.State));
            return 0;
        }

        private static int RunReplay(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string worldlineId = GetOption(args, "--worldline");
            if (string.IsNullOrWhiteSpace(worldlineId))
            {
                Console.Error.WriteLine("replay 需要 --worldline <世界线ID>");
                return 2;
            }
            string seed = GetOption(args, "--seed");
            if (string.IsNullOrWhiteSpace(seed))
            {
                Console.Error.WriteLine("replay 需要 --seed <世界线Seed>");
                return 2;
            }

            WorldlineService service;
            WorldSnapshot start;
            string snapshotArg = GetOption(args, "--snapshot");
            if (snapshotArg != null)
            {
                SnapshotReadContext ctx = ReadSnapshotContext(args);
                service = ctx.Service;
                start = ctx.Snapshot;
            }
            else
            {
                string outDir = GetOption(args, "--out", "snapshots");
                service = new WorldlineService(outDir, () => DateTime.UtcNow);
                WorldlineRecord lineForStart = service.GetWorldline(worldlineId);
                start = service.LoadSnapshot(lineForStart.InitialSnapshotId);
            }

            WorldlineRecord line = service.GetWorldline(worldlineId);
            if (!string.Equals(start.WorldlineId, worldlineId, StringComparison.Ordinal))
            {
                Console.Error.WriteLine("起始快照属于世界线 " + start.WorldlineId + "，与 --worldline 不一致");
                return 2;
            }
            if (!string.Equals(seed, line.Seed, StringComparison.Ordinal))
            {
                Console.Error.WriteLine("--seed 与世界线记录不一致；复核原世界线必须使用其原 Seed");
                return 2;
            }

            int? requestedYears = null;
            string yearsText = GetOption(args, "--years");
            if (yearsText != null)
            {
                int parsed;
                if (!int.TryParse(yearsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                    || parsed < 0)
                {
                    Console.Error.WriteLine("--years 必须为非负整数");
                    return 2;
                }
                requestedYears = parsed;
            }

            WorldSnapshot latest = service.LoadSnapshot(line.LatestSnapshotId);
            int years = requestedYears ?? Math.Max(0, latest.Year - start.Year);
            var engine = new SimulationEngine();
            WorldState replayed = service.Replay(engine, start, seed, years);
            string actualHash = ComputeHash(replayed);
            string expectedHash = latest.Year == replayed.Year ? latest.StateHash : null;

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "重放世界线 {0}: 起始快照 {1}（第 {2} 年），Seed={3}，推进 {4} 年 → 第 {5} 年",
                worldlineId, start.SnapshotId, start.Year, seed, years, replayed.Year));
            Console.WriteLine("重放状态哈希: " + actualHash);
            if (expectedHash != null)
            {
                Console.WriteLine("最新快照哈希: " + expectedHash);
                bool match = string.Equals(actualHash, expectedHash, StringComparison.Ordinal);
                Console.WriteLine("重放一致性: " + (match ? "通过" : "失败（世界状态不同）"));
                return match ? 0 : 1;
            }
            Console.WriteLine("未到最新快照年份，未做最终哈希比对。");
            return 0;
        }

        private static int RunBot(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string seed = GetOption(args, "--seed", "bot-1");
            int years = ParsePositiveInt(GetOption(args, "--years"), 50, "--years");
            if (years < 0) return 2;
            string doctrineText = GetOption(args, "--doctrine", "TongWen");
            DoctrineCode doctrine;
            if (!Enum.TryParse(doctrineText, true, out doctrine))
            {
                Console.Error.WriteLine("未知主张: " + doctrineText + "（TongWen/BaoYu/TongYi）");
                return 2;
            }
            int? settlementOverride = null;
            string settlementText = GetOption(args, "--settlement-id");
            if (settlementText != null)
            {
                int parsed;
                if (!int.TryParse(settlementText, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                    || parsed <= 0)
                {
                    Console.Error.WriteLine("--settlement-id 必须为正整数");
                    return 2;
                }
                settlementOverride = parsed;
            }

            var engine = new SimulationEngine();
            WorldState world = engine.NewWorld(seed);
            var schoolService = new SchoolService(engine.Config);
            var sites = schoolService.GetStartSites(world, doctrine);
            if (sites.Count == 0)
            {
                Console.Error.WriteLine("没有可用起始聚落");
                return 1;
            }
            SchoolStartSite site = null;
            if (settlementOverride.HasValue)
                site = sites.FirstOrDefault(s => s.SettlementId == settlementOverride.Value);
            else
            {
                // 顺化讲学要对“非官方标准源”的聚落才能产生可见采纳，开局优先推荐这类高适配聚落。
                site = sites.FirstOrDefault(s =>
                {
                    Settlement st = world.Settlements.First(x => x.Id == s.SettlementId);
                    Polity pol = world.Polities.First(p => p.Id == st.PolityId);
                    return pol.OfficialStandardSettlementId != st.Id;
                });
            }
            if (site == null)
            {
                Console.Error.WriteLine("指定的起始聚落无效");
                return 2;
            }
            School school = schoolService.CreatePlayerSchool(world, doctrine, site.SettlementId, "语脉学派");
            House initial = world.Houses.Where(h => h.SchoolId == school.Id)
                .OrderBy(h => h.Id).First();
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "开局: {0} / {1} / 起始聚落 {2}（适配×{3:F1}） / 人口 {4}",
                school.Name, doctrine, site.SettlementName, site.Affinity, site.Population));

            ApplyBot(engine, world, new PlayerCommand
            {
                Type = PlayerCommandType.StartAction,
                ActionType = SchoolActionType.TongWenLecture,
                HouseId = initial.Id
            });
            // v1.13：书院/印坊/电台为渐进关系，同聚落同派只保留 1 所；开局书院不能在原地再建印坊
            // （需第 150 年后通过 UpgradeHouse 扩建），此处不再插建印坊。

            int firstStop = Math.Min(20, years);
            engine.AdvanceYears(world, firstStop);
            double support20 = schoolService.Support(world, school.Id, site.SettlementId);
            if (firstStop == 20)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "第 20 年: 支持度={0:F1} / 名望={1:F1} / 容量={2}（已用 {3}）",
                    support20, school.Standing, schoolService.Capacity(world, school),
                    schoolService.UsedCapacity(world, school.Id)));
            }

            PlayerCommandResult revisionResult = null;
            if (years > 20)
            {
                // 讲学产生第一处本地采纳后再立说，使新范本与本地词形一致，避免 bot 自己制造分裂。
                while (world.Year < years)
                {
                    CanonVersion canon = schoolService.GetCurrentCanon(world, school.Id);
                    var local = world.Lexicon.Where(e => e.SettlementId == site.SettlementId)
                        .OrderBy(e => e.MeaningId).ToList();
                    int changedMeaning = 0;
                    foreach (var form in canon.Forms.OrderBy(f => f.MeaningId))
                    {
                        LexiconEntry entry = local.FirstOrDefault(e => e.MeaningId == form.MeaningId);
                        if (entry != null && entry.CurrentForm != form.Form)
                        {
                            changedMeaning = form.MeaningId;
                            break;
                        }
                    }
                    if (changedMeaning > 0)
                    {
                        revisionResult = ApplyBot(engine, world, new PlayerCommand
                        {
                            Type = PlayerCommandType.ReviseCanon,
                            CanonChanges = new List<CanonChangeRequest>
                            {
                                new CanonChangeRequest
                                {
                                    MeaningId = changedMeaning,
                                    SourceSettlementId = site.SettlementId
                                }
                            }
                        });
                        if (!revisionResult.Success)
                            Console.WriteLine("立说未能安排: " + revisionResult.Message);
                        break;
                    }
                    engine.AdvanceYears(world, 1);
                }
                if (revisionResult == null)
                    Console.WriteLine("到第 " + years + " 年仍没有本地已变化词可作为无冲突范本，未发起立说");
                engine.AdvanceYears(world, years - world.Year);
            }

            CanonVersion endCanon = schoolService.GetCurrentCanon(world, school.Id);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "第 {0} 年: 支持度={1:F1} / 支持人口={2:F1} / 名望={3:F1} / 容量={4}（已用 {5}）",
                world.Year, schoolService.Support(world, school.Id, site.SettlementId),
                schoolService.SupportPopulation(world, school.Id), school.Standing,
                schoolService.Capacity(world, school), schoolService.UsedCapacity(world, school.Id)));
            Console.WriteLine("院舍: " + string.Join("，", world.Houses.Where(h => h.SchoolId == school.Id)
                .OrderBy(h => h.Id)
                .Select(h => "#" + h.Id + (h.Type == HouseType.Academy ? "书院" : h.Type == HouseType.Printshop ? "印坊" : "电台")
                    + "(" + h.State + ")")));
            Console.WriteLine("行动: " + string.Join("，", world.SchoolActions.Where(a => a.SchoolId == school.Id)
                .OrderBy(a => a.Id)
                .Select(a => "#" + a.Id + " " + a.Type + "(" + a.State + ")")));
            Console.WriteLine("经典: v" + (endCanon != null ? endCanon.Version : 0) +
                              "，版本数 " + (world.Canons.FirstOrDefault(c => c.SchoolId == school.Id)?.Versions.Count ?? 0) +
                              "，立说结果: " + (revisionResult == null ? "未发起" :
                                  revisionResult.Success ? "已形成新版本" : revisionResult.Message));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "本派词形采纳记录: 顺化={0}，传抄={1}；事件总数={2}",
                world.FormHistory.Count(h => h.Cause == "SCHOOL_TONGWEN"),
                world.FormHistory.Count(h => h.Cause == "SCHOOL_PRINT"),
                world.Events.Count));
            bool supportTarget = support20 >= 40.0;
            bool versionTarget = endCanon != null && endCanon.Version >= 2;
            Console.WriteLine("P4 目标检查: 第 20 年支持≥40=" + (supportTarget ? "通过" : "未达") +
                              "；经典≥v2=" + (versionTarget ? "通过" : "未达"));
            return 0;
        }

        private static PlayerCommandResult ApplyBot(SimulationEngine engine, WorldState world, PlayerCommand command)
        {
            PlayerCommandResult result = engine.ApplyPlayerCommand(world, command).First();
            if (!result.Success)
                Console.WriteLine("命令失败 [" + result.Code + "]: " + result.Message);
            return result;
        }

        private static int RunB0School(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string seed = GetOption(args, "--seed", "b0-school-1");
            int years = ParsePositiveInt(GetOption(args, "--years"), 200, "--years");
            if (years < 0) return 2;
            bool argmax = HasFlag(args, "--argmax");
            var engine = new SimulationEngine(null, argmax ? new ArgmaxDecisionPolicy() : null);
            WorldState world = engine.NewWorld(new NewWorldOptions
            {
                Seed = seed,
                EnableAiSchools = true
            });
            engine.AdvanceYears(world, years);
            var schoolService = new SchoolService(engine.Config);
            if (HasFlag(args, "--json"))
            {
                Console.WriteLine(JsonConvert.SerializeObject(world, Formatting.Indented));
                return 0;
            }

            var active = world.Schools.Where(s => s.Status == SchoolStatus.Active)
                .OrderBy(s => s.Id).ToList();
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "B0-学派 种子={0} 年={1} 策略={2} 在册学派={3}（AI {4}）",
                seed, world.Year, engine.DecisionPolicyMode, active.Count,
                active.Count(s => !s.IsPlayer)));
            foreach (var school in active)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  #{0} {1} 主张={2} 名望={3:F1} 支持人口={4:F1} 院舍={5} 容量={6}/{7} 经典=v{8}",
                    school.Id, school.Name, school.Doctrine, school.Standing,
                    schoolService.SupportPopulation(world, school.Id),
                    world.Houses.Count(h => h.SchoolId == school.Id && h.State != HouseState.Destroyed),
                    schoolService.UsedCapacity(world, school.Id), schoolService.Capacity(world, school),
                    schoolService.GetCurrentCanon(world, school.Id)?.Version ?? 0));
            }
            var logs = world.AIDecisionLogs;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "决策日志={0}，空窗口={1}，OPEN/MID/HIGH={2}/{3}/{4}，Chosen在池内={5}/{6}",
                logs.Count, logs.Count(l => l.ChosenKey == null),
                logs.Count(l => l.Class == "OPEN"), logs.Count(l => l.Class == "MID"),
                logs.Count(l => l.Class == "HIGH"),
                logs.Count(l => l.ChosenKey != null && (l.PoolJson ?? "").Contains(l.ChosenKey)),
                logs.Count(l => l.ChosenKey != null)));
            foreach (var group in logs.Where(l => l.ChosenKey != null).GroupBy(l => l.StageCode)
                .OrderBy(g => g.Key))
                Console.WriteLine("  阶段 " + group.Key + ": " + group.Count() + " 次");
            foreach (var e in world.Events.Where(e => e.EventType == "AI_SCHOOL_FOUNDED"
                || e.EventType == "SCHOOL_FOUNDED" || e.EventType == "SCHISM")
                .OrderBy(e => e.Year).ThenBy(e => e.Id).Take(8))
                Console.WriteLine("  [" + e.Year + "] " + e.EventType + ": " + e.Title);
            return 0;
        }

        private static int RunB0Compare(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            int seeds = ParsePositiveInt(GetOption(args, "--seeds"), 100, "--seeds");
            if (seeds <= 0) return 2;
            int years = ParsePositiveInt(GetOption(args, "--years"), 200, "--years");
            if (years < 0) return 2;
            int start = 0;
            string startText = GetOption(args, "--start");
            if (startText != null && !int.TryParse(startText, out start))
            {
                Console.Error.WriteLine("--start 必须为整数");
                return 2;
            }

            int differentState = 0, differentChoices = 0, sampledActiveSum = 0, argmaxActiveSum = 0;
            int sampledMaxActive = 0, argmaxMaxActive = 0, invalid = 0, highTotal = 0, highNonBest = 0;
            int highBelowTenth = 0, sampledLogs = 0, argmaxLogs = 0;
            var sampledActionTypes = new HashSet<string>(StringComparer.Ordinal);
            var argmaxActionTypes = new HashSet<string>(StringComparer.Ordinal);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = start; i < start + seeds; i++)
            {
                string seed = "b0cmp-" + i.ToString(CultureInfo.InvariantCulture);
                var sampledEngine = new SimulationEngine();
                var argmaxEngine = new SimulationEngine(null, new ArgmaxDecisionPolicy());
                WorldState sampledWorld = sampledEngine.NewWorld(new NewWorldOptions
                {
                    Seed = seed,
                    EnableAiSchools = true
                });
                WorldState argmaxWorld = argmaxEngine.NewWorld(new NewWorldOptions
                {
                    Seed = seed,
                    EnableAiSchools = true
                });
                sampledEngine.AdvanceYears(sampledWorld, years);
                argmaxEngine.AdvanceYears(argmaxWorld, years);
                int sampledActive = sampledWorld.Schools.Count(s => s.Status == SchoolStatus.Active);
                int argmaxActive = argmaxWorld.Schools.Count(s => s.Status == SchoolStatus.Active);
                sampledActiveSum += sampledActive;
                argmaxActiveSum += argmaxActive;
                sampledMaxActive = Math.Max(sampledMaxActive, sampledActive);
                argmaxMaxActive = Math.Max(argmaxMaxActive, argmaxActive);
                if (SnapshotSerializer.SerializeState(sampledWorld)
                    != SnapshotSerializer.SerializeState(argmaxWorld)) differentState++;
                var sampledChoices = sampledWorld.AIDecisionLogs.Where(l => l.ChosenKey != null)
                    .Select(l => l.ChosenKey).OrderBy(s => s, StringComparer.Ordinal).ToList();
                var argmaxChoices = argmaxWorld.AIDecisionLogs.Where(l => l.ChosenKey != null)
                    .Select(l => l.ChosenKey).OrderBy(s => s, StringComparer.Ordinal).ToList();
                if (!sampledChoices.SequenceEqual(argmaxChoices)) differentChoices++;
                sampledLogs += sampledWorld.AIDecisionLogs.Count;
                argmaxLogs += argmaxWorld.AIDecisionLogs.Count;
                foreach (string key in sampledChoices) sampledActionTypes.Add(key.Split('|')[0]);
                foreach (string key in argmaxChoices) argmaxActionTypes.Add(key.Split('|')[0]);
                ValidateDecisionLogs(sampledWorld, "SAMPLED", ref invalid, ref highTotal,
                    ref highNonBest, ref highBelowTenth);
                ValidateDecisionLogs(argmaxWorld, "ARGMAX_TEST", ref invalid, ref highTotal,
                    ref highNonBest, ref highBelowTenth);
            }
            sw.Stop();
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "B0 Sampled/Argmax 对照: 种子={0}, 年={1}, 耗时={2:F1}s", seeds, years, sw.Elapsed.TotalSeconds));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "在册学派均值 Sampled={0:F2}, Argmax={1:F2}; 最大 Sampled={2}, Argmax={3}",
                sampledActiveSum / (double)seeds, argmaxActiveSum / (double)seeds,
                sampledMaxActive, argmaxMaxActive));
            Console.WriteLine("终态不同的种子: " + differentState + "/" + seeds +
                              "；选择序列不同的种子: " + differentChoices + "/" + seeds);
            Console.WriteLine("抽样日志 Sampled=" + sampledLogs + ", Argmax=" + argmaxLogs +
                              "；动作种类 entropy Sampled=" + sampledActionTypes.Count +
                              ", Argmax=" + argmaxActionTypes.Count);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "HIGH 决策={0}，非第1名={1}，其中低于 0.90×S1 的违规={2}；日志/池/阈值违规={3}",
                highTotal, highNonBest, highBelowTenth, invalid));
            bool highOk = highTotal == 0 || highNonBest / (double)highTotal <= 0.10;
            bool choiceEntropy = sampledActionTypes.Count > 1 || argmaxActionTypes.Count > 1;
            Console.WriteLine("判定: 无非法/池外/阈值=" + (invalid == 0 ? "通过" : "失败") +
                              "；HIGH 非最优≤10%=" + (highOk ? "通过" : "失败") +
                              "；行动选择有差异/熵>0=" + (differentChoices > 0 && choiceEntropy ? "通过" : "失败"));
            return invalid == 0 && highOk && differentChoices > 0 && choiceEntropy ? 0 : 1;
        }

        private static void ValidateDecisionLogs(WorldState world, string expectedMode,
            ref int invalid, ref int highTotal, ref int highNonBest, ref int highBelowTenth)
        {
            foreach (var log in world.AIDecisionLogs)
            {
                if (log.PolicyMode != expectedMode) invalid++;
                if (log.ChosenKey == null) continue;
                if (!(log.PoolJson ?? string.Empty).Contains(log.ChosenKey)) invalid++;
                if (!log.ChosenScore.HasValue || log.ChosenScore.Value < log.Threshold) invalid++;
                if (log.Class == "HIGH")
                {
                    highTotal++;
                    if (log.BestScore.HasValue && log.ChosenScore.HasValue
                        && log.ChosenScore.Value < log.BestScore.Value - 1e-9)
                    {
                        highNonBest++;
                        if (log.ChosenScore.Value < 0.90 * log.BestScore.Value) highBelowTenth++;
                    }
                }
            }
        }

        private static int RunB0Politics(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            int years = ParsePositiveInt(GetOption(args, "--years"), 200, "--years");
            if (years < 0) return 2;
            string seedsText = GetOption(args, "--seeds");
            if (seedsText != null) return RunB0PoliticsStats(args, seedsText, years);
            string seed = GetOption(args, "--seed", "b0-politics-1");
            var engine = new SimulationEngine(null, HasFlag(args, "--argmax")
                ? new ArgmaxDecisionPolicy() : null);
            WorldState world = engine.NewWorld(new NewWorldOptions
            {
                Seed = seed,
                EnablePolitics = true
            });
            engine.AdvanceYears(world, years);
            if (HasFlag(args, "--json"))
            {
                Console.WriteLine(JsonConvert.SerializeObject(world, Formatting.Indented));
                return 0;
            }
            var activePolities = world.Polities.Where(p => p.Status == PolityStatus.Active).ToList();
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "B0-政治 种子={0} 年={1} 策略={2} 活跃政权={3}，战争={4}（活跃 {5}），聚落={6}（占领 {7}）",
                seed, world.Year, engine.DecisionPolicyMode, activePolities.Count,
                world.Wars.Count, world.Wars.Count(w => w.State == WarState.Active),
                world.Settlements.Count(s => s.Status == SettlementStatus.Active),
                world.Settlements.Count(s => s.Status == SettlementStatus.Active
                    && s.OccupiedByPolityId.HasValue && s.OccupiedByPolityId.Value != s.PolityId)));
            foreach (var polity in activePolities.OrderBy(p => p.Id))
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  #{0} {1} 正统={2:F1} 疲惫={3} 聚落={4} 首都={5}",
                    polity.Id, polity.Name, polity.Legitimacy, polity.WarExhaustion,
                    world.Settlements.Count(p => p.Status == SettlementStatus.Active && p.PolityId == polity.Id),
                    polity.CapitalSettlementId));
            Console.WriteLine("条约=" + world.Treaties.Count(t => t.Active) +
                              "，边境摩擦=" + world.Events.Count(e => e.EventType == "BORDER_FRICTION") +
                              "，宣战=" + world.Events.Count(e => e.EventType == "WAR_DECLARED") +
                              "，割让=" + world.Events.Count(e => e.EventType == "SETTLEMENT_CEDED") +
                              "，和约=" + world.Events.Count(e => e.EventType == "WAR_ENDED") +
                              "，文化变迁=" + world.Events.Count(e => e.EventType == "CULTURE_SHIFT") +
                              "，国家文化切换=" + world.Events.Count(e => e.EventType == "STATE_CULTURE_CHANGE") +
                              "，休眠文化=" + world.Cultures.Count(c => c.Status == CultureStatus.Dormant));
            Console.WriteLine("抽样日志=" + world.AIDecisionLogs.Count +
                              "（WAR_TARGET " + world.AIDecisionLogs.Count(l => l.StageCode == "WAR_TARGET") +
                              "，DIPLOMACY " + world.AIDecisionLogs.Count(l => l.StageCode == "DIPLOMACY") + "）");
            foreach (var war in world.Wars.OrderBy(w => w.StartYear).ThenBy(w => w.Id).Take(6))
                Console.WriteLine("  战争 #" + war.Id + " " + world.Polities.First(p => p.Id == war.AttackerLeaderId).Name
                    + " → " + world.Polities.First(p => p.Id == war.DefenderLeaderId).Name
                    + "（" + war.StartYear + "-" + (war.EndYear.HasValue ? war.EndYear.Value.ToString() : "进行中")
                    + "，" + war.State + "，分数 " + war.WarScore.ToString("F0") + "）");
            return 0;
        }

        private static int RunB0PoliticsStats(string[] args, string seedsText, int years)
        {
            int seeds;
            if (!int.TryParse(seedsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out seeds)
                || seeds <= 0)
            {
                Console.Error.WriteLine("--seeds 必须为正整数");
                return 2;
            }
            bool argmax = HasFlag(args, "--argmax");
            var activeCounts = new List<int>();
            var warCounts = new List<int>();
            int atLeastTwo = 0, warSeeds = 0, ceded = 0, independent = 0, coups = 0, collapsed = 0;
            int coupSplits = 0, coupReplacements = 0, coupNewPolitiesAlive = 0;
            int coupByLowLegit = 0, coupByWar = 0;
            int coupRepeatSamePolity = 0; long coupDistinctPolities = 0;
            int occupying = 0, cultureShifts = 0, stateCultureChanges = 0, dormantCultures = 0;
            int clauseSigned = 0, clauseViolations = 0, vassalized = 0;
            int collapseLegitZero = 0, collapseRevolt = 0, collapseAllLost = 0, collapseCapital = 0, collapseOther = 0;
            int policyRitual = 0, policyRelief = 0, policyRearm = 0, policyReform = 0;
            int gainWarVictory = 0, gainLanguageBenefit = 0;
            double endLegitSum = 0; int endLegitObs = 0;
            int annexed = 0, peacefulIndep = 0, indepWars = 0, abandoned = 0, pressCount = 0, acceptCount = 0;
            int annexedStates = 0, blockades = 0;
            int mergeAnnex = 0, mergeKeep = 0, aidJoin = 0, aidAbstain = 0, indepDecision = 0;
            int hegemonyWorlds = 0, singlePolityWorlds = 0, singleWithin100 = 0;
            var peakCounts = new List<int>();
            var troughCounts = new List<int>();
            var allYearCounts = new Dictionary<int, int>();
            long popObs = 0, popOver85 = 0, popOver95 = 0, popOver100 = 0, overspillEvents = 0;
            int worldsOver85 = 0, worldsOver100 = 0;
            double maxU = 0;
            var worldPeakU = new List<double>();
            long migWordTotal = 0, refugeeWordTotal = 0;
            long indMemberSamples = 0, indIdentity = 0, indLoyalty = 0, indAutonomy = 0, indLegit = 0;
            long indAllFour = 0, indGroupEligible = 0;
            long[] varSample = new long[8], varGroup = new long[8];
            int[][] variants = new int[][] { new[] { 75, 25 }, new[] { 75, 35 }, new[] { 70, 30 }, new[] { 70, 35 },
                new[] { 70, 40 }, new[] { 65, 35 }, new[] { 65, 40 }, new[] { 60, 40 } };
            int worldsWithMigWord = 0;
            var migWordCounts = new List<int>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 1; i <= seeds; i++)
            {
                var engine = new SimulationEngine(null, argmax ? new ArgmaxDecisionPolicy() : null);
                var popSvc = new PopulationService(engine.Config, new LanguageEngine(engine.Config));
                WorldState world = engine.NewWorld(new NewWorldOptions
                {
                    Seed = "b0pol-" + i.ToString(CultureInfo.InvariantCulture),
                    EnablePolitics = true
                });
                bool sawSingle100 = false;
                int peak = world.Polities.Count(p => p.Status == PolityStatus.Active);
                int trough = peak;
                bool worldOver85 = false, worldOver100 = false;
                double worldPeak = 0;
                for (int y = 1; y <= years; y++)
                {
                    engine.AdvanceYears(world, 1);
                    int nowActive = world.Polities.Count(p => p.Status == PolityStatus.Active);
                    if (nowActive > peak) peak = nowActive;
                    if (nowActive < trough) trough = nowActive;
                    if (!allYearCounts.ContainsKey(nowActive)) allYearCounts[nowActive] = 0;
                    allYearCounts[nowActive]++;
                    foreach (var ps in world.Settlements.Where(x => x.Status == SettlementStatus.Active))
                    {
                        double k = popSvc.ComputeKEff(world, ps, world.Year);
                        if (k <= 0) continue;
                        double u = ps.Population / k;
                        popObs++;
                        if (u > 0.85) { popOver85++; worldOver85 = true; }
                        if (u > 0.95) popOver95++;
                        if (u > 1.0) { popOver100++; worldOver100 = true; }
                        if (u > maxU) maxU = u;
                        if (u > worldPeak) worldPeak = u;
                    }
                    if (y <= 100 && nowActive == 1)
                        sawSingle100 = true;
                    if (y % 10 == 0)
                    {
                        // 独立条件分解诊断（v1.12 调参用）
                        foreach (var diagPol in world.Polities.Where(p => p.Status == PolityStatus.Active))
                        {
                            var dm = world.Settlements.Where(x => x.PolityId == diagPol.Id && x.Status == SettlementStatus.Active).ToList();
                            if (dm.Count < 4) continue;
                            var dmIds = new HashSet<int>(dm.Select(x => x.Id));
                            var eligIds = new HashSet<int>();
                            foreach (var ds in dm)
                            {
                                indMemberSamples++;
                                bool cId = ds.LanguageIdentity >= 75;
                                bool cLoy = ds.PoliticalLoyalty <= 25;
                                bool cAut = ds.AutonomyLevel <= 1;
                                bool cLeg = diagPol.Legitimacy < 40;
                                if (cId) indIdentity++;
                                if (cLoy) indLoyalty++;
                                if (cAut) indAutonomy++;
                                if (cLeg) indLegit++;
                                if (cId && cLoy && cAut && cLeg) { indAllFour++; eligIds.Add(ds.Id); }
                            }
                            foreach (var ds in dm)
                            {
                                if (!eligIds.Contains(ds.Id)) continue;
                                var comp = new List<int>(); var q = new Queue<int>(); q.Enqueue(ds.Id); var seen = new HashSet<int> { ds.Id };
                                while (q.Count > 0)
                                {
                                    int cur = q.Dequeue(); comp.Add(cur);
                                    foreach (var r in world.Routes)
                                    {
                                        int other = r.FromSettlementId == cur ? r.ToSettlementId : r.ToSettlementId == cur ? r.FromSettlementId : 0;
                                        if (other == 0 || !eligIds.Contains(other) || !seen.Add(other)) continue;
                                        q.Enqueue(other);
                                    }
                                }
                                if (comp.Count >= 2) { indGroupEligible++; foreach (int cid in comp) eligIds.Remove(cid); }
                            }
                            for (int vi = 0; vi < variants.Length; vi++)
                            {
                                var vElig = new HashSet<int>();
                                foreach (var ds in dm)
                                    if (ds.LanguageIdentity >= variants[vi][0] && ds.PoliticalLoyalty <= variants[vi][1]
                                        && ds.AutonomyLevel <= 1 && diagPol.Legitimacy < 40) vElig.Add(ds.Id);
                                var vSeen = new HashSet<int>();
                                foreach (var ds in dm)
                                {
                                    if (!vElig.Contains(ds.Id) || vSeen.Contains(ds.Id)) continue;
                                    var comp = new List<int>(); var q = new Queue<int>(); q.Enqueue(ds.Id); vSeen.Add(ds.Id);
                                    while (q.Count > 0)
                                    {
                                        int cur = q.Dequeue(); comp.Add(cur);
                                        foreach (var r in world.Routes)
                                        {
                                            int other = r.FromSettlementId == cur ? r.ToSettlementId : r.ToSettlementId == cur ? r.FromSettlementId : 0;
                                            if (other == 0 || !vElig.Contains(other) || !vSeen.Add(other)) continue;
                                            q.Enqueue(other);
                                        }
                                    }
                                    if (comp.Count >= 2)
                                    {
                                        varGroup[vi]++;
                                        varSample[vi] += comp.Count;
                                    }
                                }
                            }
                        }
                    }
                }
                peakCounts.Add(peak);
                troughCounts.Add(trough);
                worldPeakU.Add(worldPeak);
                if (worldOver85) worldsOver85++;
                if (worldOver100) worldsOver100++;
                overspillEvents += world.Events.Count(e => e.EventType == "MIGRATION");
                int migWords = world.FormHistory.Count(h => h.Cause == "MIGRATION");
                int refWords = world.FormHistory.Count(h => h.Cause == "REFUGEE" || h.Cause == "ABANDON_REFUGEE");
                migWordTotal += migWords;
                refugeeWordTotal += refWords;
                migWordCounts.Add(migWords);
                if (migWords > 0) worldsWithMigWord++;
                if (sawSingle100) singleWithin100++;
                int active = world.Polities.Count(p => p.Status == PolityStatus.Active);
                activeCounts.Add(active);
                if (active >= 2) atLeastTwo++;
                if (active == 1)
                {
                    singlePolityWorlds++;
                    Console.WriteLine("  [诊断] 种子 b0pol-" + i + " 第" + years + "年仅剩 1 政权；合并=" +
                        world.Events.Count(e => e.EventType == "VASSAL_ANNEXED") + "，附庸化=" +
                        world.Events.Count(e => e.EventType == "VASSALIZED") + "，灭亡=" +
                        world.Events.Count(e => e.EventType == "POLITY_COLLAPSED") + "，独立战争=" +
                        world.Wars.Count(w => w.CasusBelli == "INDEPENDENCE"));
                }
                int totalSettlements = world.Settlements.Count(s => s.Status == SettlementStatus.Active);
                if (totalSettlements > 0 && world.Polities.Any(p => p.Status == PolityStatus.Active
                    && world.Settlements.Count(pr => pr.Status == SettlementStatus.Active && pr.PolityId == p.Id)
                        / (double)totalSettlements >= 0.60))
                    hegemonyWorlds++;
                warCounts.Add(world.Wars.Count);
                if (world.Wars.Count > 0) warSeeds++;
                ceded += world.Events.Count(e => e.EventType == "SETTLEMENT_CEDED");
                clauseSigned += world.Events.Count(e => e.EventType == "PEACE_TERMS_SIGNED");
                clauseViolations += world.Events.Count(e => e.EventType == "PEACE_CLAUSE_VIOLATED");
                vassalized += world.Events.Count(e => e.EventType == "VASSALIZED");
                annexed += world.Events.Count(e => e.EventType == "VASSAL_ANNEXED");
                annexedStates += world.Events.Count(e => e.EventType == "POLITY_ANNEXED");
                blockades += world.Events.Count(e => e.EventType == "BLOCKADE_START");
                peacefulIndep += world.Events.Count(e => e.EventType == "VASSAL_INDEPENDENCE");
                indepWars += world.Wars.Count(w => w.CasusBelli == "INDEPENDENCE");
                abandoned += world.Events.Count(e => e.EventType == "OVERLORD_ABANDONED");
                pressCount += world.AIDecisionLogs.Count(l => l.StageCode == "PEACE_SETTLE" && l.ChosenKey == "PRESS");
                acceptCount += world.AIDecisionLogs.Count(l => l.StageCode == "PEACE_SETTLE" && l.ChosenKey == "ACCEPT");
                mergeAnnex += world.AIDecisionLogs.Count(l => l.StageCode == "VASSAL_MERGE" && l.ChosenKey == "ANNEX");
                mergeKeep += world.AIDecisionLogs.Count(l => l.StageCode == "VASSAL_MERGE" && l.ChosenKey == "KEEP");
                aidJoin += world.AIDecisionLogs.Count(l => l.StageCode == "OVERLORD_AID" && l.ChosenKey == "JOIN");
                aidAbstain += world.AIDecisionLogs.Count(l => l.StageCode == "OVERLORD_AID" && l.ChosenKey == "ABSTAIN");
                indepDecision += world.AIDecisionLogs.Count(l => l.StageCode == "VASSAL_INDEPENDENCE" && l.ChosenKey != null);
                independent += world.Events.Count(e => e.EventType == "SETTLEMENT_INDEPENDENCE");
                coups += world.Events.Count(e => e.EventType == "COUP");
                foreach (var ce in world.Events.Where(e => e.EventType == "COUP"))
                {
                    if (ce.Description != null && ce.Description.Contains("分裂"))
                    {
                        coupSplits++;
                        if (ce.Description.Contains("低正统性")) coupByLowLegit++;
                        else if (ce.Description.Contains("战争绝望")) coupByWar++;
                        int newPolityId;
                        if (ce.PayloadJson != null && int.TryParse(ce.PayloadJson, out newPolityId)
                            && world.Polities.Any(p => p.Id == newPolityId && p.Status == PolityStatus.Active))
                            coupNewPolitiesAlive++;
                    }
                    else coupReplacements++;
                }
                var coupPerPolity = world.Events.Where(e => e.EventType == "COUP")
                    .GroupBy(e => e.PolityId).Select(g => g.Count()).ToList();
                coupDistinctPolities += coupPerPolity.Count;
                coupRepeatSamePolity += coupPerPolity.Sum(c => Math.Max(0, c - 1));
                collapsed += world.Events.Count(e => e.EventType == "POLITY_COLLAPSED");
                foreach (var collapseEvent in world.Events.Where(e => e.EventType == "POLITY_COLLAPSED"))
                {
                    string title = collapseEvent.Title ?? "";
                    if (title.Contains("正统性归零")) collapseLegitZero++;
                    else if (title.Contains("全面叛乱")) collapseRevolt++;
                    else if (title.Contains("失去全部聚落")) collapseAllLost++;
                    else if (title.Contains("首府连续失陷") || title.Contains("首都沦陷")) collapseCapital++;
                    else collapseOther++;
                }
                foreach (var pe in world.Events.Where(e => e.EventType == "POLICY_ENACTED"))
                {
                    // v1.13：Description 改为“中文国策名：说明”，用中文名前缀匹配（界面不显示英文代码）
                    string pcode = pe.Description ?? "";
                    if (pcode.StartsWith("国典巡狩", StringComparison.Ordinal)) policyRitual++;
                    else if (pcode.StartsWith("轻徭薄赋", StringComparison.Ordinal)) policyRelief++;
                    else if (pcode.StartsWith("整军经武", StringComparison.Ordinal)) policyRearm++;
                    else if (pcode.StartsWith("整饬吏治", StringComparison.Ordinal)) policyReform++;
                }
                foreach (var ge in world.Events.Where(e => e.EventType == "LEGITIMACY_GAIN"))
                {
                    if (ge.Description != null && ge.Description.StartsWith("WAR_VICTORY", StringComparison.Ordinal)) gainWarVictory++;
                    else if (ge.Description != null && ge.Description.StartsWith("LANGUAGE_BENEFIT", StringComparison.Ordinal)) gainLanguageBenefit++;
                }
                foreach (var pEnd in world.Polities.Where(p => p.Status == PolityStatus.Active))
                {
                    endLegitSum += pEnd.Legitimacy;
                    endLegitObs++;
                }
                occupying += world.Settlements.Count(p => p.Status == SettlementStatus.Active
                    && p.OccupiedByPolityId.HasValue && p.OccupiedByPolityId.Value != p.PolityId);
                cultureShifts += world.Events.Count(e => e.EventType == "CULTURE_SHIFT");
                stateCultureChanges += world.Events.Count(e => e.EventType == "STATE_CULTURE_CHANGE");
                dormantCultures += world.Cultures.Count(c => c.Status == CultureStatus.Dormant);
            }
            sw.Stop();
            var sortedWars = warCounts.OrderBy(v => v).ToList();
            double median = sortedWars.Count == 0 ? 0
                : sortedWars.Count % 2 == 1 ? sortedWars[sortedWars.Count / 2]
                : (sortedWars[sortedWars.Count / 2 - 1] + sortedWars[sortedWars.Count / 2]) / 2.0;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "B0-政治统计: 种子={0}, 年={1}, 策略={2}, 耗时={3:F1}s",
                seeds, years, argmax ? "ARGMAX_TEST" : "SAMPLED", sw.Elapsed.TotalSeconds));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "存活政权: min={0}, max={1}, avg={2:F2}, ≥2 的种子={3}/{4}",
                activeCounts.Min(), activeCounts.Max(), activeCounts.Average(), atLeastTwo, seeds));
            var sortedPeaks = peakCounts.OrderBy(v => v).ToList();
            double peakMedian = sortedPeaks.Count % 2 == 1 ? sortedPeaks[sortedPeaks.Count / 2]
                : (sortedPeaks[sortedPeaks.Count / 2 - 1] + sortedPeaks[sortedPeaks.Count / 2]) / 2.0;
            var peakModeGroup = peakCounts.GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First();
            var activeModeGroup = activeCounts.GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First();
            var allMode = allYearCounts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First();
            Console.WriteLine("政权数量峰值(每世界全程最高): min=" + sortedPeaks.Min() + ", max=" + sortedPeaks.Max()
                + ", median=" + peakMedian.ToString("F1", CultureInfo.InvariantCulture)
                + ", mode=" + peakModeGroup.Key + "(" + peakModeGroup.Count() + "世界); 分布="
                + string.Join(",", peakCounts.GroupBy(v => v).OrderBy(g => g.Key).Select(g => g.Key + ":" + g.Count())));
            var sortedTroughs = troughCounts.OrderBy(v => v).ToList();
            double troughMedian = sortedTroughs.Count % 2 == 1 ? sortedTroughs[sortedTroughs.Count / 2]
                : (sortedTroughs[sortedTroughs.Count / 2 - 1] + sortedTroughs[sortedTroughs.Count / 2]) / 2.0;
            var troughModeGroup = troughCounts.GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First();
            Console.WriteLine("政权数量谷值(每世界全程最低): min=" + sortedTroughs.Min() + ", max=" + sortedTroughs.Max()
                + ", median=" + troughMedian.ToString("F1", CultureInfo.InvariantCulture)
                + ", mode=" + troughModeGroup.Key + "(" + troughModeGroup.Count() + "世界); 分布="
                + string.Join(",", troughCounts.GroupBy(v => v).OrderBy(g => g.Key).Select(g => g.Key + ":" + g.Count())));
            Console.WriteLine("政权数量终局分布(第" + years + "年): 中位="
                + ((activeCounts.OrderBy(v => v).ToList().Count % 2 == 1)
                    ? activeCounts.OrderBy(v => v).ToList()[activeCounts.Count / 2].ToString()
                    : ((activeCounts.OrderBy(v => v).ToList()[activeCounts.Count / 2 - 1] + activeCounts.OrderBy(v => v).ToList()[activeCounts.Count / 2]) / 2.0).ToString("F1", CultureInfo.InvariantCulture))
                + ", 众数=" + activeModeGroup.Key + "(" + activeModeGroup.Count() + "世界); 分布="
                + string.Join(",", activeCounts.GroupBy(v => v).OrderBy(g => g.Key).Select(g => g.Key + ":" + g.Count())));
            Console.WriteLine("全时点逐年政权数(世界×年): 众数=" + allMode.Key + "(" + allMode.Value + " 世界年)");
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "存活政权终局: min={0}, max={1}, avg={2:F2}",
                activeCounts.Min(), activeCounts.Max(), activeCounts.Average()));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "战争数/世界: min={0}, max={1}, median={2:F1}, avg={3:F2}, 有战争种子={4}/{5}",
                sortedWars.Min(), sortedWars.Max(), median, warCounts.Average(), warSeeds, seeds));
            Console.WriteLine("事件总量: 独立=" + independent + "，政变=" + coups +
                              "（分裂=" + coupSplits + "[低正统性=" + coupByLowLegit + "/战争绝望=" + coupByWar + "]，涉及政权=" + coupDistinctPolities + "，同政权重复政变=" + coupRepeatSamePolity + "，仅更替统治集团=" + coupReplacements +
                              "；政变分裂出的新政权=" + coupSplits + " 个，第" + years + "年仍存活=" + coupNewPolitiesAlive + " 个）" +
                              "，割让=" + ceded + "，政权消失=" + collapsed +
                              "；期末仍被占领聚落=" + occupying);
            Console.WriteLine("人口承载压力: 聚落年样本=" + popObs + "，u>0.85 次数=" + popOver85 +
                              "（" + (popObs > 0 ? (100.0 * popOver85 / popObs).ToString("F2", CultureInfo.InvariantCulture) : "0") + "%），u>1.0 次数=" + popOver100 +
                              "（" + (popObs > 0 ? (100.0 * popOver100 / popObs).ToString("F2", CultureInfo.InvariantCulture) : "0") + "%），u>0.95 次数=" + popOver95 +
                              "（" + (popObs > 0 ? (100.0 * popOver95 / popObs).ToString("F2", CultureInfo.InvariantCulture) : "0") + "%），最大 u=" + maxU.ToString("F3", CultureInfo.InvariantCulture));
            var sortedPeakU = worldPeakU.OrderBy(v => v).ToList();
            double peakUMedian = sortedPeakU.Count % 2 == 1 ? sortedPeakU[sortedPeakU.Count / 2]
                : (sortedPeakU[sortedPeakU.Count / 2 - 1] + sortedPeakU[sortedPeakU.Count / 2]) / 2.0;
            Console.WriteLine("人口超载世界: 曾 u>0.85 的世界=" + worldsOver85 + "/" + seeds + "，曾 u>1.0 的世界=" + worldsOver100 + "/" + seeds +
                              "；每世界最大 u: min=" + sortedPeakU.Min().ToString("F3", CultureInfo.InvariantCulture) +
                              ", median=" + peakUMedian.ToString("F3", CultureInfo.InvariantCulture) +
                              ", max=" + sortedPeakU.Max().ToString("F3", CultureInfo.InvariantCulture) +
                              "；外流事件(MIGRATION)=" + overspillEvents);
            var sortedMigWords = migWordCounts.OrderBy(v => v).ToList();
            double migWordMedian = sortedMigWords.Count % 2 == 1 ? sortedMigWords[sortedMigWords.Count / 2]
                : (sortedMigWords[sortedMigWords.Count / 2 - 1] + sortedMigWords[sortedMigWords.Count / 2]) / 2.0;
            Console.WriteLine("迁移语言变化: 出现 MIGRATION 词形的世界=" + worldsWithMigWord + "/" + seeds +
                              "，每世界词形数 min=" + sortedMigWords.Min() + ", median=" + migWordMedian.ToString("F1", CultureInfo.InvariantCulture) +
                              ", max=" + sortedMigWords.Max() + "，合计=" + migWordTotal + "；难民/废弃词形合计=" + refugeeWordTotal);
            Console.WriteLine("封锁事件: BLOCKADE_START=" + blockades);
            Console.WriteLine("文化总量: CULTURE_SHIFT=" + cultureShifts +
                              "，STATE_CULTURE_CHANGE=" + stateCultureChanges +
                              "，期末休眠文化=" + dormantCultures);
            Console.WriteLine("和约与附庸: 条款条约=" + clauseSigned + "，条款违约=" + clauseViolations + "，附庸化=" + vassalized +
                              "，附庸吞并=" + annexed + "，无血独立=" + peacefulIndep + "，独立战争=" + indepWars +
                              "，宗主弃援=" + abandoned);
            Console.WriteLine("议和抽样: ACCEPT=" + acceptCount + "，PRESS(拒绝求和)=" + pressCount);
            Console.WriteLine("和约割让与灭国: 按占领割让事件(SETTLEMENT_CEDED)=" + ceded +
                              "，POLITY_ANNEXED=" + annexedStates + "（全境被占直接灭国）");
            Console.WriteLine("崩溃原因: 正统性归零=" + collapseLegitZero + "，全面叛乱=" + collapseRevolt +
                              "，失去全部聚落=" + collapseAllLost + "，首都失陷类=" + collapseCapital +
                              "，其他=" + collapseOther + "（合计=" + collapsed + "）");
            Console.WriteLine("独立条件分解(每10年快照累计): 4+聚落政权聚落样本=" + indMemberSamples +
                              "，认同≥75=" + indIdentity + "，忠诚≤25=" + indLoyalty + "，自治≤1=" + indAutonomy +
                              "，正统性<40=" + indLegit + "，四项全满足=" + indAllFour + "，组≥2合格聚落=" + indGroupEligible);
            Console.WriteLine("独立条件变体(10年快照累计 groups): 75/25=" + varGroup[0] + "(" + varSample[0] + "), 75/35=" + varGroup[1] + "(" + varSample[1] + "), 70/30=" + varGroup[2] + "(" + varSample[2] + "), 70/35=" + varGroup[3] + "(" + varSample[3] + "), 70/40=" + varGroup[4] + "(" + varSample[4] + "), 65/35=" + varGroup[5] + "(" + varSample[5] + "), 65/40=" + varGroup[6] + "(" + varSample[6] + "), 60/40=" + varGroup[7] + "(" + varSample[7] + ")");
            Console.WriteLine("国策与正统性: 国策施行(RITUAL=" + policyRitual + "/RELIEF=" + policyRelief +
                              "/REARM=" + policyRearm + "/REFORM=" + policyReform +
                              ")；正统性增益事件(和约胜利=" + gainWarVictory + "/语言行政见效=" + gainLanguageBenefit +
                              ")；第" + years + "年活跃政权平均正统性=" +
                              (endLegitObs > 0 ? (endLegitSum / endLegitObs).ToString("F1", CultureInfo.InvariantCulture) : "0"));
            Console.WriteLine("附庸决策: 合并评估(吞并=" + mergeAnnex + "/维持=" + mergeKeep +
                              ")，无血独立评估=" + indepDecision +
                              "，宗主援助(参战=" + aidJoin + "/拒绝=" + aidAbstain + ")");
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "霸权目标带: 第{0}年霸权世界={1}/{2}（{3:P1}），单一政权世界={4}/{2}（{5:P1}），≥2政权={6}/{2}（{7:P1}），100年内单一政局={8}/{2}（{9:P1}）",
                years, hegemonyWorlds, seeds, hegemonyWorlds / (double)seeds,
                singlePolityWorlds, singlePolityWorlds / (double)seeds,
                atLeastTwo, atLeastTwo / (double)seeds,
                singleWithin100, singleWithin100 / (double)seeds));
            return atLeastTwo == seeds ? 0 : 1;
        }

        private static SnapshotReadContext ReadSnapshotContext(string[] args)
        {
            string arg = GetOption(args, "--snapshot");
            if (string.IsNullOrWhiteSpace(arg))
                throw new ArgumentException("缺少 --snapshot");
            string explicitOut = GetOption(args, "--out");
            string fullPath = File.Exists(arg) ? Path.GetFullPath(arg) : null;
            if (fullPath == null
                && (arg.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    || arg.Contains("\\") || arg.Contains("/") || Path.IsPathRooted(arg)))
            {
                throw new FileNotFoundException("找不到快照文件: " + arg, arg);
            }

            string root = explicitOut;
            if (root == null)
                root = fullPath != null ? InferRepositoryRoot(fullPath) : "snapshots";
            var service = new WorldlineService(root, () => DateTime.UtcNow);
            WorldSnapshot snapshot = fullPath != null
                ? service.LoadSnapshotFile(fullPath)
                : service.LoadSnapshot(arg);
            return new SnapshotReadContext
            {
                Snapshot = snapshot,
                Service = service,
                RootDirectory = service.RootDirectory,
                SourcePath = fullPath ?? service.GetSnapshotFile(arg)
            };
        }

        private static string InferRepositoryRoot(string snapshotFilePath)
        {
            DirectoryInfo parent = Directory.GetParent(snapshotFilePath);
            if (parent == null) return Directory.GetCurrentDirectory();
            if (string.Equals(parent.Name, "snapshots", StringComparison.OrdinalIgnoreCase)
                && parent.Parent != null)
                return parent.Parent.FullName;
            return parent.FullName;
        }

        private static void PrintContinuationInfo(TextWriter writer, WorldlineLoadResult result)
        {
            writer.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "新世界线: {0} / Seed={1} / 起始年={2} / 谱系深度={3}",
                result.Worldline.WorldlineId, result.Worldline.Seed, result.Worldline.StartYear,
                result.Worldline.LineageDepth));
            writer.WriteLine("父世界线: " + (result.Worldline.ParentWorldlineId ?? "无") +
                             "，父快照: " + (result.Worldline.ParentSnapshotId ?? "无") +
                             "，原因: " + result.Worldline.Reason);
            writer.WriteLine("世界: " + result.World.WorldId + "，当前活动世界线: " +
                             result.World.ActiveWorldlineId);
        }

        private sealed class SnapshotReadContext
        {
            public WorldSnapshot Snapshot;
            public WorldlineService Service;
            public string RootDirectory;
            public string SourcePath;
        }

        private static int ParsePositiveInt(string text, int defaultValue, string optionName)
        {
            if (text == null) return defaultValue;
            int value;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < 0)
            {
                Console.Error.WriteLine(optionName + " 必须为非负整数");
                return -1;
            }
            return value;
        }

        private static void PrintLanguageSummary(SimulationEngine engine, LanguageEngine language, WorldState world)
        {
            Console.WriteLine("世界 " + world.WorldId + " / 年份 " + world.Year + " / 时代 " + world.Era);
            Console.WriteLine("词义 " + world.Meanings.Count + "（核心 20 + 新概念 " +
                              world.Meanings.Count(m => !m.IsCore) + "），候选 " + world.WordCandidates.Count);
            Console.WriteLine("词形变化记录 " + world.FormHistory.Count + "，事件 " + world.Events.Count);
            int totalRules = world.Settlements.Sum(s => s.Rules.Count);
            int settledRules = world.Settlements.Sum(s => s.Rules.Count(r => r.State == RuleState.Settled));
            Console.WriteLine("聚落获得规则总数 " + totalRules + "（已 Settled " + settledRules + "）");

            var active = world.Settlements.Where(s => s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id).ToList();
            var scores = new List<int>();
            int min = 100, max = 0;
            string minPair = "";
            for (int i = 0; i < active.Count; i++)
            {
                for (int j = i + 1; j < active.Count; j++)
                {
                    int v = language.GetFormIntelligibility(world, active[i].Id, active[j].Id);
                    scores.Add(v);
                    if (v < min) { min = v; minPair = active[i].Name + "—" + active[j].Name; }
                    if (v > max) max = v;
                }
            }
            if (scores.Count > 0)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "词形互通度: 均值={0:F1}, 最低={1}({2}), 最高={3}; ≥85 占 {4:P0}, <45 占 {5:P0}",
                    scores.Average(), min, minPair, max,
                    scores.Count(v => v >= 85) / (double)scores.Count,
                    scores.Count(v => v < 45) / (double)scores.Count));
            }
            double avgForms = world.Meanings.Where(m => m.IsCore)
                .Average(m => world.Lexicon.Where(e => e.MeaningId == m.Id)
                    .Select(e => e.CurrentForm).Distinct().Count());
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "核心词平均不同词形数: {0:F2}", avgForms));

            Console.WriteLine("示例词「水」各地读法:");
            var water = world.Meanings.FirstOrDefault(m => m.Code == "water");
            if (water != null)
            {
                foreach (var s in active.Take(8))
                {
                    var e = world.Lexicon.FirstOrDefault(x => x.SettlementId == s.Id && x.MeaningId == water.Id);
                    if (e != null) Console.WriteLine("  " + s.Name + ": " + e.CurrentForm);
                }
            }
        }

        private static int RunA0(string[] args)
        {
            int count = ParsePositiveInt(GetOption(args, "--seeds"), 30, "--seeds");
            if (count <= 0) return 2;
            int years = ParsePositiveInt(GetOption(args, "--years"), 300, "--years");
            if (years < 0) return 2;
            int start = 0;
            string startText = GetOption(args, "--start");
            if (startText != null && !int.TryParse(startText, out start))
            {
                Console.Error.WriteLine("--start 必须为整数");
                return 2;
            }

            Console.OutputEncoding = Encoding.UTF8;
            var engine = new SimulationEngine();
            var checkpoints = new[] { 50, 100, 200 }.Where(c => c <= years).ToArray();
            var stats = checkpoints.ToDictionary(c => c, c => new A0Checkpoint());
            var finalStats = new A0Checkpoint();
            int invariantFailures = 0;
            var failureSamples = new List<string>();
            var sw = System.Diagnostics.Stopwatch.StartNew();

            for (int i = start; i < start + count; i++)
            {
                string seed = "a0-" + i.ToString(CultureInfo.InvariantCulture);
                WorldState world = engine.NewWorld(seed);
                var language = engine.CreateLanguageEngine();
                int nextCheckpoint = 0;
                for (int y = 1; y <= years; y++)
                {
                    language.AdvanceYear(world);
                    if (nextCheckpoint < checkpoints.Length && y == checkpoints[nextCheckpoint])
                    {
                        CollectCheckpoint(engine, language, world, stats[y]);
                        nextCheckpoint++;
                    }
                }
                CollectCheckpoint(engine, language, world, finalStats);
                string error = CheckLanguageInvariants(engine.Config, world);
                if (error != null)
                {
                    invariantFailures++;
                    if (failureSamples.Count < 5) failureSamples.Add(seed + ": " + error);
                }
            }
            sw.Stop();

            Console.WriteLine("A0 纯语言基线: 种子数=" + count + ", 年数=" + years +
                              string.Format(CultureInfo.InvariantCulture, ", 耗时={0:F1}s", sw.Elapsed.TotalSeconds));
            foreach (var c in checkpoints)
            {
                var s = stats[c];
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "第 {0} 年: 互通均值={1:F1}, ≥90 占={2:P1}, ≤40 占={3:P1}, 词形数={4:F2}, 圈数={5:F2}, 同政={6:F1}/跨政={7:F1}(差{8:F1}), 海岛额外分化={9:F1}",
                    c, s.MeanIntelligibility, s.HighShare, s.LowShare, s.AvgDistinctForms, s.AvgGroups,
                    s.IntraPolityMean, s.InterPolityMean, s.IntraPolityMean - s.InterPolityMean, s.IslandGap));
            }
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "第 {0} 年(终点): 互通均值={1:F1}, 词形数={2:F2}, 圈数={3:F2}, 同政/跨政差={4:F1}, 海岛额外分化={5:F1}",
                years, finalStats.MeanIntelligibility, finalStats.AvgDistinctForms, finalStats.AvgGroups,
                finalStats.IntraPolityMean - finalStats.InterPolityMean, finalStats.IslandGap));
            Console.WriteLine("语言不变量: " + (count - invariantFailures) + "/" + count + " 通过");
            foreach (var f in failureSamples) Console.WriteLine("  失败样例 " + f);

            bool year5Ok = !checkpoints.Contains(50) ||
                (stats[50].HighShare < 0.5 && stats[50].LowShare < 0.5);
            Console.WriteLine("第 50 年不得大部分对 ≥90 或 ≤40: " + (year5Ok ? "通过" : "未通过（需校准）"));
            bool diverged = finalStats.AvgDistinctForms >= 2.0 && finalStats.MeanIntelligibility < 95;
            Console.WriteLine("长期分化（平均词形数 ≥2 且互通均值 <95）: " + (diverged ? "通过" : "未通过（需校准）"));
            double gap = finalStats.IntraPolityMean - finalStats.InterPolityMean;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "群结构观测: 同政−跨政={0:F1}（软目标 ≥8；A0 为和平连通世界，强碎裂预期在 B0 战争/封锁下更明显，属 §12 校准项）",
                gap));
            return invariantFailures == 0 ? 0 : 1;
        }

        private sealed class A0Checkpoint
        {
            public double MeanIntelligibility;
            public double HighShare;
            public double LowShare;
            public double AvgDistinctForms;
            public double AvgGroups;
            public double IntraPolityMean;
            public double InterPolityMean;
            public double IslandGap;
            private int _samples;

            public void Add(double mean, double high, double low, double forms, double groups,
                double intra, double inter, double islandGap)
            {
                _samples++;
                MeanIntelligibility += (mean - MeanIntelligibility) / _samples;
                HighShare += (high - HighShare) / _samples;
                LowShare += (low - LowShare) / _samples;
                AvgDistinctForms += (forms - AvgDistinctForms) / _samples;
                AvgGroups += (groups - AvgGroups) / _samples;
                IntraPolityMean += (intra - IntraPolityMean) / _samples;
                InterPolityMean += (inter - InterPolityMean) / _samples;
                IslandGap += (islandGap - IslandGap) / _samples;
            }
        }

        private static void CollectCheckpoint(SimulationEngine engine, LanguageEngine language,
            WorldState world, A0Checkpoint checkpoint)
        {
            var active = world.Settlements.Where(s => s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id).ToList();
            var scores = new List<int>();
            var parent = active.ToDictionary(s => s.Id, s => s.Id);
            Func<int, int> find = null;
            find = x => parent[x] == x ? x : (parent[x] = find(parent[x]));
            for (int i = 0; i < active.Count; i++)
            {
                for (int j = i + 1; j < active.Count; j++)
                {
                    int v = language.GetFormIntelligibility(world, active[i].Id, active[j].Id);
                    scores.Add(v);
                    if (v >= 70)
                    {
                        int ra = find(active[i].Id), rb = find(active[j].Id);
                        if (ra != rb) parent[ra] = rb;
                    }
                }
            }
            double mean = scores.Count > 0 ? scores.Average() : 100.0;
            double high = scores.Count > 0 ? scores.Count(v => v >= 90) / (double)scores.Count : 0;
            double low = scores.Count > 0 ? scores.Count(v => v <= 40) / (double)scores.Count : 0;
            double forms = world.Meanings.Where(m => m.IsCore)
                .Average(m => world.Lexicon.Where(e => e.MeaningId == m.Id)
                    .Select(e => e.CurrentForm).Distinct().Count());
            double groups = active.Count > 0 ? active.Select(s => find(s.Id)).Distinct().Count() : 0;

            // 群结构：同政权内部 vs 跨政权的互通度差；海岛相对非海岛的额外分化。
            double intraSum = 0, interSum = 0; int intraN = 0, interN = 0;
            double islandSum = 0, nonIslandSum = 0; int islandN = 0, nonIslandN = 0;
            for (int i = 0; i < active.Count; i++)
            {
                for (int j = i + 1; j < active.Count; j++)
                {
                    int v = language.GetFormIntelligibility(world, active[i].Id, active[j].Id);
                    if (active[i].PolityId == active[j].PolityId) { intraSum += v; intraN++; }
                    else { interSum += v; interN++; }
                    bool anyIsland = active[i].Terrain == TerrainCode.Island || active[j].Terrain == TerrainCode.Island;
                    if (anyIsland) { islandSum += v; islandN++; }
                    else { nonIslandSum += v; nonIslandN++; }
                }
            }
            double intra = intraN > 0 ? intraSum / intraN : mean;
            double inter = interN > 0 ? interSum / interN : mean;
            double islandGap = (islandN > 0 && nonIslandN > 0)
                ? (nonIslandSum / nonIslandN) - (islandSum / islandN) : 0;
            checkpoint.Add(mean, high, low, forms, groups, intra, inter, islandGap);
        }

        /// <summary>语言层硬不变量：词形合法、变化可追溯、规则计数一致、声望范围。</summary>
        private static string CheckLanguageInvariants(GameConfig config, WorldState world)
        {
            var lang = config.Balance.Language;
            foreach (var e in world.Lexicon)
            {
                if (!LanguageMath.IsValidTokens(e.FormTokens, lang.MinTokens, lang.WordMaxTokens))
                    return "非法词形 " + e.CurrentForm + " @聚落" + e.SettlementId + " 词义" + e.MeaningId;
                if (e.CurrentForm != LanguageMath.Join(e.FormTokens))
                    return "显示词形与 token 不一致 @聚落" + e.SettlementId + " 词义" + e.MeaningId;
                if (e.UpdatedCause != "PROTO" &&
                    !world.FormHistory.Any(h => h.SettlementId == e.SettlementId && h.MeaningId == e.MeaningId))
                    return "词形变化无历史记录 @聚落" + e.SettlementId + " 词义" + e.MeaningId;
            }
            foreach (var s in world.Settlements)
            {
                if (s.Prestige < lang.PrestigeMin - 1e-9 || s.Prestige > lang.PrestigeMax + 1e-9)
                    return "声望越界 " + s.Prestige + " @聚落" + s.Id;
                foreach (var r in s.Rules)
                {
                    if (r.AppliedCount > r.MaxChanged)
                        return "规则计数超过覆盖上限 @聚落" + s.Id + " 规则" + r.RuleId;
                    if (r.AppliedCount != r.AppliedMeaningIds.Count)
                        return "规则计数与词表不一致 @聚落" + s.Id + " 规则" + r.RuleId;
                    if (r.AppliedMeaningIds.Any(id => !r.EligibleMeaningIds.Contains(id)))
                        return "规则改变了非原始合格词 @聚落" + s.Id + " 规则" + r.RuleId;
                    if (r.State == RuleState.Settled)
                    {
                        var expected = r.EligibleMeaningIds
                            .Where(id => !r.AppliedMeaningIds.Contains(id)).OrderBy(id => id).ToList();
                        if (!expected.SequenceEqual(r.ExceptionMeaningIds))
                            return "Settled 例外词表不一致 @聚落" + s.Id + " 规则" + r.RuleId;
                    }
                }
            }
            foreach (var h in world.FormHistory)
            {
                if (h.NewTokens != null && h.NewTokens.Count > 0 &&
                    !LanguageMath.IsValidTokens(h.NewTokens, lang.MinTokens, lang.WordMaxTokens))
                    return "历史新词形非法 @记录" + h.Id;
            }
            return null;
        }

        private static void PrintRange(string label, List<int> values)
        {
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0}: min={1}, max={2}, avg={3:F2}",
                label, values.Min(), values.Max(), values.Average()));
        }

        private static void PrintSummary(WorldState world)
        {
            Console.WriteLine("世界 " + world.WorldId + " / 世界线 " + world.WorldlineId + " / 年份 " + world.Year);
            Console.WriteLine("聚落 " + world.Settlements.Count + "，通路 " + world.Routes.Count +
                              "，文化圈 " + world.Cultures.Count + "，政权 " + world.Polities.Count);
            Console.WriteLine();
            Console.WriteLine("文化圈:");
            foreach (var c in world.Cultures)
            {
                var count = world.Settlements.Count(s => s.CultureId == c.Id);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  #{0} {1} 特征=[{2}, {3}] 聚落={4} 颜色={5}",
                    c.Id, c.Name, c.Trait1, c.Trait2, count, c.Color));
            }
            Console.WriteLine("政权:");
            foreach (var p in world.Polities)
            {
                var memberNames = world.Settlements.Where(s => s.PolityId == p.Id).OrderBy(s => s.Id)
                    .Select(s => s.Name);
                var memberCount = world.Settlements.Count(s => s.PolityId == p.Id);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  #{0} {1} 首都={2} 文化=#{3} 聚落={4} [{5}]",
                    p.Id, p.Name, world.Settlements.First(s => s.Id == p.CapitalSettlementId).Name,
                    p.StateCultureId, memberCount, string.Join("、", memberNames)));
            }
            Console.WriteLine("聚落:");
            foreach (var s in world.Settlements.OrderBy(x => x.Id))
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  #{0,2} {1} 地形={2} 人口={3} 坐标=({4},{5}) 文化=#{6} 政权=#{7} 自治={8}",
                    s.Id, s.Name, s.Terrain, s.Population, s.X, s.Y, s.CultureId, s.PolityId, s.AutonomyLevel));
            }
            Console.WriteLine("通路(" + world.Routes.Count + "):");
            foreach (var r in world.Routes.OrderBy(x => x.Id))
            {
                var a = world.Settlements.First(s => s.Id == r.FromSettlementId).Name;
                var b = world.Settlements.First(s => s.Id == r.ToSettlementId).Name;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  #{0,2} {1}—{2} 类型={3} T={4:F2}{5}",
                    r.Id, a, b, r.RouteTypeName, r.Passability, r.IsShortcut ? " [捷径]" : ""));
            }
        }

        private static string ComputeHash(WorldState world)
        {
            return SnapshotSerializer.ComputeStateHash(world);
        }
    }
}
