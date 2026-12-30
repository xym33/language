using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using LinguaTide.Data;
using LinguaTide.Engine;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Persistence;
using LinguaTide.Engine.Schools;

namespace language.Services
{
    /// <summary>P9 会话缓存：Controller 不写规则，只调用 SimulationEngine 与 SchoolService。</summary>
    public sealed class GameAppService
    {
        private static readonly ConcurrentDictionary<string, GameSession> Sessions =
            new ConcurrentDictionary<string, GameSession>(StringComparer.Ordinal);
        private static readonly SqlGameStore Store;
        private static readonly string PersistenceError;

        static GameAppService()
        {
            try
            {
                ConnectionStringSettings setting = ConfigurationManager.ConnectionStrings["LinguaTide"];
                if (setting != null && !string.IsNullOrWhiteSpace(setting.ConnectionString))
                {
                    SqlGameStore.InitializeDatabase(setting.ConnectionString);
                    Store = new SqlGameStore(setting.ConnectionString);
                }
            }
            catch (Exception ex)
            {
                PersistenceError = ex.Message;
            }
        }

        public bool PersistenceAvailable { get { return Store != null; } }
        public string PersistenceMessage { get { return Store != null ? "本机数据库" : (PersistenceError ?? "未配置数据库"); } }

        public IReadOnlyList<SchoolStartSite> GetStartSites(string seed, DoctrineCode doctrine)
        {
            if (string.IsNullOrWhiteSpace(seed)) seed = "demo-1";
            var engine = new SimulationEngine();
            WorldState world = engine.NewWorld(seed);
            return new SchoolService(engine.Config).GetStartSites(world, doctrine).Take(16).ToList();
        }

        public GameSession CreateSession(string seed, DoctrineCode doctrine, int? startSettlementId,
            string schoolName = null, WorldChallengeCode challenge = WorldChallengeCode.Free,
            string saveName = null, bool overwrite = false)
        {
            if (string.IsNullOrWhiteSpace(seed)) seed = "demo-1";
            string runtimeId = Guid.NewGuid().ToString("N").Substring(0, 12);
            string resolvedName = (saveName ?? string.Empty).Trim();
            if (resolvedName.Length > 80)
                throw new InvalidOperationException("存档名称不能超过 80 个字符");
            if (resolvedName.Length == 0)
                resolvedName = "未命名存档-" + runtimeId.Substring(0, 6);
            if (Store != null && Store.SaveNameExists(resolvedName) && !overwrite)
                throw new InvalidOperationException("已有同名存档，请换一个存档名称");
            var engine = new SimulationEngine();
            WorldState world = engine.NewWorld(new NewWorldOptions
            {
                Seed = seed,
                WorldlineId = "wl-ui-" + runtimeId,
                Challenge = WorldChallengeCode.Free,
                PlayerDoctrine = doctrine,
                StartSettlementId = startSettlementId,
                PlayerSchoolName = schoolName,
                EnableAiSchools = true,
                EnablePolitics = true
            });
            // 世界 ID 由 CreateWorld 统一分配唯一值（此处给临时占位）；同名覆盖时在已有存档下追加世界线。
            world.WorldId = "wl-" + runtimeId;
            if (Store != null)
            {
                if (overwrite && Store.SaveNameExists(resolvedName))
                {
                    string existingWorldId = Store.GetWorldIdByName(resolvedName);
                    if (!string.IsNullOrWhiteSpace(existingWorldId))
                    {
                        string newLine = "wl-" + runtimeId;
                        world.WorldId = existingWorldId;
                        world.WorldlineId = newLine;
                        Store.CreateWorldlineFromState(world, existingWorldId, newLine, resolvedName, "NEW_WORLD");
                    }
                    else
                    {
                        Store.CreateWorld(world, "NEW_WORLD", resolvedName);
                    }
                }
                else
                {
                    Store.CreateWorld(world, "NEW_WORLD", resolvedName);
                }
            }
            var session = new GameSession
            {
                SessionId = Guid.NewGuid().ToString("N"),
                Engine = engine,
                World = world,
                SyncRoot = new object(),
                SaveName = resolvedName
            };
            Sessions[session.SessionId] = session;
            return session;
        }

        public GameSession GetSession(string sessionId)
        {
            GameSession session;
            if (string.IsNullOrWhiteSpace(sessionId)
                || !Sessions.TryGetValue(sessionId, out session))
                throw new InvalidOperationException("游戏会话不存在，请重新开局");
            return session;
        }

        public object BuildState(GameSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            lock (session.SyncRoot)
            {
                WorldState world = session.World;
                var schoolService = new SchoolService(session.Engine.Config);
                School player = schoolService.GetPlayerSchool(world);
                List<SchoolSupport> support = player == null ? new List<SchoolSupport>()
                    : world.SchoolSupports.Where(s => s.SchoolId == player.Id)
                        .OrderBy(s => s.SettlementId).ToList();
                int? revisionMeaning = null;
                int? revisionSource = null;
                if (player != null)
                {
                    var canon = schoolService.GetCurrentCanon(world, player.Id);
                    if (canon != null)
                    {
                        foreach (var form in canon.Forms.OrderBy(f => f.MeaningId))
                        {
                            LexiconEntry local = world.Lexicon.FirstOrDefault(e =>
                                e.SettlementId == player.StartSettlementId
                                && e.MeaningId == form.MeaningId);
                            if (local != null && local.CurrentForm != form.Form)
                            {
                                revisionMeaning = form.MeaningId;
                                revisionSource = player.StartSettlementId;
                                break;
                            }
                        }
                    }
                }
                return new
                {
                    sessionId = session.SessionId,
                    worldId = world.WorldId,
                    saveName = string.IsNullOrWhiteSpace(session.SaveName) || session.SaveName == world.WorldId
                        ? "" : session.SaveName,
                    year = world.Year,
                    era = world.Era.ToString(),
                    world = world,
                    playerId = player != null ? (int?)player.Id : null,
                    capacity = player != null ? schoolService.Capacity(world, player) : 0,
                    usedCapacity = player != null ? schoolService.UsedCapacity(world, player.Id) : 0,
                    supportPopulation = player != null ? schoolService.SupportPopulation(world, player.Id) : 0,
                    startSettlementId = player != null ? (int?)player.StartSettlementId : null,
                    canonVersion = player != null && schoolService.GetCurrentCanon(world, player.Id) != null
                        ? (int?)schoolService.GetCurrentCanon(world, player.Id).Version : null,
                    support = support,
                    actionPoints = world.ActionPoints,
                    // v1.13：政权态度（接纳度）+ 采经典门槛读数，供学派面板展示“政权相关反馈”。
                    polityAttitudes = BuildPolityAttitudes(world, schoolService, player),
                    // v1.13：各政权当前国策（7.7.9a 国策实施细则），供前端展示。
                    polityPolicies = BuildPolityPolicies(world),
                    pendingCount = world.PendingDecisions != null ? world.PendingDecisions.Count : 0,
                    persistenceAvailable = Store != null,
                    persistenceMessage = Store != null ? "本机数据库" : (PersistenceError ?? "未配置数据库"),
                    revisionSuggestion = revisionMeaning.HasValue
                        ? new { meaningId = revisionMeaning.Value, sourceSettlementId = revisionSource.Value }
                        : null
                };
            }
        }

        /// <summary>v1.13：给前端一张“政权国策表”——每个在册政权当前的国策、任期截止年与一览说明。</summary>
        private static List<object> BuildPolityPolicies(WorldState world)
        {
            var list = new List<object>();
            if (world == null) return list;
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id))
            {
                list.Add(new
                {
                    polityId = polity.Id,
                    name = polity.Name,
                    code = polity.ActivePolicy ?? "",
                    name_zh = LinguaTide.Engine.Politics.PoliticsYearService.PolicyDisplayName(polity.ActivePolicy),
                    description = LinguaTide.Engine.Politics.PoliticsYearService.PolicyDescription(polity.ActivePolicy),
                    endYear = polity.PolicyEndYear,
                    lastYear = polity.LastPolicyYear
                });
            }
            return list;
        }

        /// <summary>v1.13：给前端一张“政权态度表”——每个在册政权对本派的接纳度、是否已采本派经典、是否在镇压，以及采经典还差什么。</summary>
        private static List<object> BuildPolityAttitudes(WorldState world, SchoolService schools, School player)
        {
            var list = new List<object>();
            if (player == null) return list;
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id))
            {
                double value = schools.PolityRelationValue(world, player.Id, polity.Id);
                bool adopted = polity.AdoptedSchoolId.HasValue && polity.AdoptedSchoolId.Value == player.Id;
                bool accepted = adopted;
                bool suppressed = polity.SuppressedSchoolIds != null && polity.SuppressedSchoolIds.Contains(player.Id);
                // v1.13：国家学派（原“采经典”）门槛读数——名望 40、境内支持占比 15%、接纳度 20、政权正统性 50、非战争。
                double supportPop = 0;
                foreach (var sup in world.SchoolSupports.Where(x => x.SchoolId == player.Id))
                {
                    Settlement st = world.Settlements.FirstOrDefault(x => x.Id == sup.SettlementId && x.PolityId == polity.Id);
                    if (st != null) supportPop += st.Population * sup.Value / 100.0;
                }
                double polityPop = Math.Max(1.0, world.Settlements.Where(x => x.PolityId == polity.Id
                    && x.Status == SettlementStatus.Active).Sum(x => (double)x.Population));
                double supportShare = Math.Min(1.0, supportPop / polityPop);
                bool hasHouse = world.Houses.Any(h => h.SchoolId == player.Id && h.State != HouseState.Destroyed
                    && world.Settlements.Any(x => x.Id == h.SettlementId && x.PolityId == polity.Id));
                string adoptionState;
                if (adopted) adoptionState = "本派为国家学派（" + (polity.StateSchoolSince > 0 ? "第 " + polity.StateSchoolSince + " 年立" : "") + "）";
                else if (polity.AdoptedSchoolId.HasValue)
                {
                    string other = world.Schools.FirstOrDefault(x => x.Id == polity.AdoptedSchoolId.Value)?.Name ?? "他派";
                    adoptionState = "国家学派为「" + other + "」";
                }
                else
                {
                    var missing = new List<string>();
                    if (player.Standing < 40) missing.Add("名望 " + player.Standing.ToString("0.#") + "/40");
                    if (supportShare < 0.15) missing.Add("境内支持占比 " + (supportShare * 100).ToString("0") + "%/15%");
                    if (value < 20) missing.Add("接纳度 " + value.ToString("0.#") + "/20");
                    if (polity.Legitimacy < 50) missing.Add("政权正统性 " + polity.Legitimacy.ToString("0.#") + "/50");
                    if (polity.IsAtWar) missing.Add("政权在战争");
                    if (!hasHouse && supportPop < 100) missing.Add("境内无院舍且支持人口 " + supportPop.ToString("0") + "/100");
                    adoptionState = missing.Count == 0
                        ? "满足立国家学派条件（等下个 10 年复盘评估）"
                        : "立国家学派还差：" + string.Join("、", missing);
                }
                list.Add(new
                {
                    polityId = polity.Id,
                    name = polity.Name,
                    legitimacy = Math.Round(polity.Legitimacy, 1),
                    acceptance = Math.Round(value, 1),
                    adopted,
                    accepted,
                    suppressed,
                    adoptionState,
                    stateSchoolSince = polity.StateSchoolSince,
                    reason = polity.LastGovernanceReason ?? ""
                });
            }
            return list;
        }

        public void Advance(GameSession session, int years)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (years < 1) throw new ArgumentOutOfRangeException("years", "推进年数必须为正");
            if (years > 64) throw new ArgumentOutOfRangeException("years", "单次最多推进 64 年");
            lock (session.SyncRoot)
            {
                // v1.13：有必须处理的待办事件时不推进；也未用 1 年 1 点的行动点流程。
                var pending = new SchoolPendingDecisionService(session.Engine.Config, new SchoolService(session.Engine.Config));
                if (pending.HasBlockers(session.World))
                    throw new InvalidOperationException("有必须处理的待办事件，处理后才可推进时间");
                if (years != 1)
                    throw new InvalidOperationException("现在每年只推进 1 年（每年 1 个学派行动点）；请使用“跳过本年”");
                session.Engine.AdvanceYears(session.World, 1);
                // FM 式：推进后覆盖写当前存档（不新增快照批次、不换 Seed）
                if (Store != null)
                    Store.SaveSession(session.World.WorldId, session.World, "AUTO_SAVE");
            }
        }

        public WorldSnapshot SaveSnapshot(GameSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (Store == null)
                throw new InvalidOperationException("数据库未配置：" + (PersistenceError ?? "无连接串"));
            lock (session.SyncRoot)
            {
                return Store.SaveSession(session.World.WorldId, session.World, "MANUAL_SAVE");
            }
        }

        public IReadOnlyList<SavedWorldSummary> GetSavedWorlds()
        {
            if (Store == null) return new List<SavedWorldSummary>();
            return Store.ListWorlds(100);
        }

        /// <summary>
        /// 从开局菜单直接读取世界的最新快照并开启一条新世界线。它不依赖已有内存会话，
        /// 因此关闭页面、重启 IIS Express 后仍能载入存档。
        /// </summary>
        public GameSession LoadWorldAsNewLine(string worldId)
        {
            if (Store == null)
                throw new InvalidOperationException("数据库未配置：" + (PersistenceError ?? "无连接串"));
            if (string.IsNullOrWhiteSpace(worldId))
                throw new ArgumentException("必须提供世界 ID", nameof(worldId));
            WorldSnapshot latest = Store.LoadLatestSnapshot(worldId);
            // FM 式读档：状态原样继承（不换 Seed，随机流连续），仅新增一条世界线分支记录
            WorldlineLoadResult loaded = Store.ContinueFromSnapshot(latest.SnapshotId, null, "LOAD");
            var session = new GameSession
            {
                SessionId = Guid.NewGuid().ToString("N"),
                Engine = new SimulationEngine(),
                World = loaded.State,
                SyncRoot = new object(),
                SaveName = Store.GetWorldName(worldId) ?? worldId
            };
            Sessions[session.SessionId] = session;
            return session;
        }

        /// <summary>读当前世界最新快照并按 3.2 创建新 Seed 的新世界线；旧快照不改。</summary>
        public GameSession LoadLatestAsNewLine(GameSession current)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));
            if (Store == null)
                throw new InvalidOperationException("数据库未配置：" + (PersistenceError ?? "无连接串"));
            WorldSnapshot latest;
            lock (current.SyncRoot)
            {
                latest = Store.LoadLatestSnapshot(current.World.WorldId);
            }
            WorldlineLoadResult loaded = Store.ContinueFromSnapshot(latest.SnapshotId, null, "LOAD");
            var session = new GameSession
            {
                SessionId = Guid.NewGuid().ToString("N"),
                Engine = new SimulationEngine(),
                World = loaded.State,
                SyncRoot = new object(),
                SaveName = current.SaveName
            };
            Sessions[session.SessionId] = session;
            return session;
        }

        /// <summary>另存为：把当前状态保存为新的独立存档（新 WorldId）。</summary>
        public GameSession SaveAs(GameSession session, string newName, bool overwrite = false)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (Store == null)
                throw new InvalidOperationException("数据库未配置：" + (PersistenceError ?? "无连接串"));
            string trimmed = (newName ?? string.Empty).Trim();
            if (trimmed.Length == 0) throw new InvalidOperationException("请输入存档名称");
            if (trimmed.Length > 80) throw new InvalidOperationException("存档名称不能超过 80 个字符");
            bool sameAsCurrent = string.Equals(trimmed, session.SaveName, StringComparison.Ordinal);
            if (sameAsCurrent)
                throw new InvalidOperationException("新存档名称不能与当前存档相同，请换一个名称");
            bool exists = Store.SaveNameExists(trimmed);
            if (exists && !overwrite)
                throw new InvalidOperationException("已有同名存档，请换一个存档名称");
            lock (session.SyncRoot)
            {
                if (exists && overwrite)
                {
                    // 覆盖已有同名存档：在该存档（世界）上追加一条世界线并写入当前状态，会话切换到该存档
                    string targetWorldId = Store.GetWorldIdByName(trimmed);
                    if (string.IsNullOrWhiteSpace(targetWorldId))
                        throw new InvalidOperationException("找不到同名存档");
                    string newLine = "wl-" + Guid.NewGuid().ToString("N").Substring(0, 12);
                    session.World.WorldId = targetWorldId;
                    session.World.WorldlineId = newLine;
                    Store.CreateWorldlineFromState(session.World, targetWorldId, newLine, trimmed, "SAVE_AS");
                    session.SaveName = trimmed;
                    return session;
                }
                // 新存档：复制当前快照为独立世界（同一条世界线，不追加新世界线）
                string sourceWorldId = session.World.WorldId;
                string sourceLine = session.World.WorldlineId;
                string sourceSeed = session.World.Seed;
                string newWorldId = Store.CreateCopyOfWorld(sourceWorldId, trimmed);
                string activeLine = Store.GetActiveWorldlineId(newWorldId);
                if (!string.IsNullOrWhiteSpace(activeLine))
                {
                    session.World.WorldId = newWorldId;
                    session.World.WorldlineId = activeLine;
                }
                session.SaveName = trimmed;
                return session;
            }
        }

        /// <summary>退出到主界面：把当前会话写入其存档后释放会话。</summary>
        public bool ExitToMenu(string sessionId)
        {
            GameSession session;
            if (string.IsNullOrWhiteSpace(sessionId) || !Sessions.TryGetValue(sessionId, out session)) return false;
            lock (session.SyncRoot)
            {
                if (Store != null && session.World != null)
                {
                    try { Store.SaveSession(session.World.WorldId, session.World, "EXIT_SAVE"); }
                    catch { /* 存档不存在时忽略 */ }
                }
            }
            Sessions.TryRemove(sessionId, out session);
            return true;
        }

        public bool SaveNameExists(string name)
        {
            if (Store == null) return false;
            return Store.SaveNameExists(name);
        }

        public static bool IsSessionAlive(string sessionId)
        {
            return !string.IsNullOrWhiteSpace(sessionId) && Sessions.ContainsKey(sessionId);
        }

        public LinguaTide.Engine.Archives.WorldArchive BuildArchive(GameSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            lock (session.SyncRoot)
            {
                return session.Engine.BuildArchive(session.World);
            }
        }

        public IReadOnlyList<PlayerCommandResult> ApplyCommand(GameSession session, PlayerCommand command)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (command == null) throw new ArgumentNullException(nameof(command));
            lock (session.SyncRoot)
            {
                return session.Engine.ApplyPlayerCommand(session.World, command);
            }
        }
    }

    public sealed class GameSession
    {
        public string SessionId { get; set; }
        public string SaveName { get; set; }
        public SimulationEngine Engine { get; set; }
        public WorldState World { get; set; }
        public object SyncRoot { get; set; }
    }
}
