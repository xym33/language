using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Generation;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Persistence;
using LinguaTide.Engine.Schools;
using LinguaTide.Engine.Time;

namespace LinguaTide.Engine
{
    /// <summary>
    /// 对外唯一入口：后续的年度推进、玩家命令、快照与档案都从这里扩展。
    /// Web 层、控制台与测试共用同一实现。
    /// </summary>
    public sealed class SimulationEngine
    {
        public GameConfig Config { get; }
        private readonly IDecisionPolicy _decisionPolicy;

        public SimulationEngine(GameConfig config = null, IDecisionPolicy decisionPolicy = null)
        {
            Config = config ?? GameConfig.LoadDefault();
            _decisionPolicy = decisionPolicy;
        }

        /// <summary>仅测试/校准宿主使用的决策策略模式；正式引擎默认 SAMPLED。</summary>
        public string DecisionPolicyMode
        {
            get { return _decisionPolicy is ArgmaxDecisionPolicy ? "ARGMAX_TEST" : "SAMPLED"; }
        }

        public WorldState NewWorld(string worldlineSeed, string worldlineId = null)
        {
            return new WorldGenerator(Config).Generate(worldlineSeed, worldlineId);
        }

        /// <summary>P4 开局：生成世界并按选项创建玩家学派（选择主张与起始聚落）。</summary>
        public WorldState NewWorld(NewWorldOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrWhiteSpace(options.Seed))
                throw new ArgumentException("必须提供世界线种子", nameof(options));
            WorldState world = new WorldGenerator(Config).Generate(options.Seed, options.WorldlineId);
            world.AiSchoolsEnabled = options.EnableAiSchools;
            world.PoliticsEnabled = options.EnablePolitics;
            world.Challenge = options.Challenge;
            if (options.PlayerDoctrine.HasValue)
            {
                var schoolService = new SchoolService(Config);
                int settlementId = options.StartSettlementId.HasValue
                    ? options.StartSettlementId.Value
                    : schoolService.GetStartSites(world, options.PlayerDoctrine.Value)[0].SettlementId;
                schoolService.CreatePlayerSchool(world, options.PlayerDoctrine.Value, settlementId,
                    options.PlayerSchoolName);
            }
            // v1.13：开局在册学派共 4 个（含玩家）：玩家 + 3 个 AI 学派（2 同文、1 保育、1 通译），与玩家状态一致、落在不同聚落。
            if (world.AiSchoolsEnabled)
            {
                int playerSettlementId = 0;
                School playerSchool = new SchoolService(Config).GetPlayerSchool(world);
                if (playerSchool != null) playerSettlementId = playerSchool.StartSettlementId;
                new SchoolService(Config).CreateInitialAiSchools(world, playerSettlementId);
            }
            return world;
        }

        /// <summary>玩家操作唯一入口：在引擎内做硬条件校验，非法命令返回原因而不抛异常。</summary>
        public IReadOnlyList<PlayerCommandResult> ApplyPlayerCommand(WorldState world, PlayerCommand command)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            if (command == null) throw new ArgumentNullException(nameof(command));
            var schoolService = new SchoolService(Config);
            var actionService = new SchoolActionService(Config, schoolService);
            var reactionService = new SchoolReactionService(Config, schoolService);
            var actService = new SchoolActService(Config, schoolService, actionService);
            School player = schoolService.GetPlayerSchool(world);
            if (player == null)
                return new[] { PlayerCommandResult.Fail("NO_PLAYER_SCHOOL", "当前世界没有玩家学派") };

            // v1.13：有必须处理的待办事件时，除“处理待办/跳过/查看类”外，不允许做别的事。
            var pendingService = new SchoolPendingDecisionService(Config, schoolService, reactionService);
            if (command.Type != PlayerCommandType.ResolvePending
                && command.Type != PlayerCommandType.SkipYear
                && command.Type != PlayerCommandType.RivalChallenge)
            {
                if (pendingService.HasBlockers(world))
                {
                    var first = pendingService.CurrentBlocker(world);
                    return new[] { PlayerCommandResult.Fail("PENDING_DECISION",
                        "有必须处理的事件待处理（" + (first != null ? first.Title : "待办") + "），请先处理") };
                }
            }

            bool spendsPoint = IsProactiveCommand(command.Type);
            if (spendsPoint && world.ActionPoints <= 0)
            {
                return new[] { PlayerCommandResult.Fail("NO_ACTION_POINT", "今年的学派行动点已用完，请推进到下一年") };
            }

            PlayerCommandResult result;
            switch (command.Type)
            {
                case PlayerCommandType.SkipYear:
                    {
                        if (pendingService.HasBlockers(world))
                        {
                            var first = pendingService.CurrentBlocker(world);
                            result = PlayerCommandResult.Fail("PENDING_DECISION",
                                "有必须处理的事件待处理（" + (first != null ? first.Title : "待办") + "），处理前不能推进");
                            break;
                        }
                        // 跳过本年（1 年；行动点未用即作废）。推进后新一年行动点刷新为 1。
                        world.ActionPoints = 0;
                        Advance(world, 1);
                        result = PlayerCommandResult.Ok("SKIPPED_YEAR", "已推进到下一年（第 " + world.Year + " 年）");
                        break;
                    }
                case PlayerCommandType.ResolvePending:
                    result = pendingService.Resolve(world, player, command.DecisionId, command.OptionCode);
                    break;
                case PlayerCommandType.RivalChallenge:
                    result = pendingService.RivalChallenge(world, player, command.RivalSchoolId);
                    break;
                case PlayerCommandType.Develop:
                    result = actService.Develop(player, world, command.ActCode, command.SettlementId);
                    break;
                case PlayerCommandType.Exclusive:
                    result = actService.Exclusive(player, world, command.ActCode, command.SettlementId, command.PartnerHouseId);
                    break;
                case PlayerCommandType.Compete:
                    result = actService.Compete(player, world, command.ActCode, command.RivalSchoolId);
                    break;
                case PlayerCommandType.BuildHouse:
                    result = actionService.BuildHouse(world, player, command.HouseType, command.SettlementId);
                    break;
                case PlayerCommandType.UpgradeHouse:
                    result = actionService.UpgradeHouse(world, player, command.HouseId);
                    break;
                case PlayerCommandType.StartAction:
                    result = actionService.StartAction(world, player, command.ActionType,
                        command.HouseId, command.PartnerHouseId);
                    break;
                case PlayerCommandType.StopAction:
                    result = actionService.StopAction(world, player, command.ActionId);
                    break;
                case PlayerCommandType.ReviseCanon:
                    result = reactionService.ReviseCanon(world, player, command.CanonChanges);
                    break;
                case PlayerCommandType.Lobby:
                    result = reactionService.Lobby(world, player, command.PolityId);
                    break;
                case PlayerCommandType.RespondAppointment:
                    result = reactionService.RespondAppointment(world, player, command.OfferId, command.Accept);
                    break;
                case PlayerCommandType.RespondPressure:
                    result = reactionService.RespondPressure(world, player, command.PolityId, command.Response);
                    break;
                case PlayerCommandType.MergeSchool:
                    {
                        School target = world.Schools.FirstOrDefault(s => s.Id == command.TargetSchoolId
                            && s.Id != player.Id);
                        if (target == null)
                        {
                            result = PlayerCommandResult.Fail("NO_TARGET", "找不到合宗目标学派");
                            break;
                        }
                        School high = player.Standing >= target.Standing ? player : target;
                        School low = high == player ? target : player;
                        result = reactionService.TryMerge(world, low, high, world.Year);
                        break;
                    }
                default:
                    result = PlayerCommandResult.Fail("NOT_IMPLEMENTED",
                        "该玩家命令尚未在 P4 实现");
                    break;
            }
            if (result != null && result.Success && spendsPoint)
            {
                world.ActionPoints = Math.Max(0, world.ActionPoints - 1);
            }
            return new[] { result };
        }

        /// <summary>会消耗当年行动点的“主动”命令（建舍、扩建、启动/停止行动、立说、游说、合宗、竞争、发展、专属、争夺）。</summary>
        private static bool IsProactiveCommand(PlayerCommandType type)
        {
            switch (type)
            {
                case PlayerCommandType.BuildHouse:
                case PlayerCommandType.UpgradeHouse:
                case PlayerCommandType.StartAction:
                case PlayerCommandType.StopAction:
                case PlayerCommandType.ReviseCanon:
                case PlayerCommandType.Lobby:
                case PlayerCommandType.MergeSchool:
                case PlayerCommandType.RivalChallenge:
                case PlayerCommandType.Develop:
                case PlayerCommandType.Exclusive:
                case PlayerCommandType.Compete:
                    return true;
                default:
                    return false; // 处理待办、跳过不扣点
            }
        }

        /// <summary>有效互通度：词形互通 + 学派通译加成（取最高，上限 100）。</summary>
        public int GetEffectiveIntelligibility(WorldState world, int a, int b)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            var language = CreateLanguageEngine();
            int form = language.GetFormIntelligibility(world, a, b);
            var schoolService = new SchoolService(Config);
            var actionService = new SchoolActionService(Config, schoolService);
            int bonus = (int)Math.Round(actionService.EffectiveIntelligibilityBonus(world, a, b));
            return Math.Min(100, form + bonus);
        }

        /// <summary>
        /// 推进 N 年（手册接口名）。统一走 TickPipeline 的 11 步固定顺序；
        /// 同一世界对象连续推进与分段推进结果一致（随机按年份派生，不依赖调用次数）。
        /// </summary>
        public void Advance(WorldState world, int years, CancellationToken ct = default,
            LanguageModifiers modifiers = null)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            if (years < 0) throw new ArgumentOutOfRangeException(nameof(years));
            var pipeline = new TickPipeline(Config, null, _decisionPolicy);
            pipeline.Advance(world, years, modifiers, ct);
        }

        /// <summary>P10：生成只读语言史档案；不改变世界状态。</summary>
        public Archives.WorldArchive BuildArchive(WorldState world)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            return new Archives.ArchiveService(Config, CreateLanguageEngine()).BuildArchive(world);
        }

        /// <summary>P2 兼容入口；与 <see cref="Advance"/> 完全等价。</summary>
        public void AdvanceYears(WorldState world, int years, LanguageModifiers modifiers = null)
        {
            Advance(world, years, CancellationToken.None, modifiers);
        }

        /// <summary>创建带独立缓存的语言引擎（批量统计或需要互通度缓存时使用）。</summary>
        public LanguageEngine CreateLanguageEngine()
        {
            return new LanguageEngine(Config);
        }

        /// <summary>创建一个不被任何外部引用共享的完整世界快照对象（尚未分配持久化 SnapshotId）。</summary>
        public WorldSnapshot Snapshot(WorldState world)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            return SnapshotSerializer.CreateSnapshot(world, null, "MEMORY", null, null, null);
        }

        /// <summary>
        /// 从快照恢复一份独立世界状态，并把当前世界线种子替换为给定种子。
        /// 正式读档的新世界线、父快照与落盘由 WorldlineService 负责。
        /// </summary>
        public WorldState Restore(WorldSnapshot snapshot, string worldlineSeed,
            string worldlineId = null)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (snapshot.State == null) throw new InvalidOperationException("快照缺少 WorldState");
            SnapshotSerializer.ValidateSnapshot(snapshot);
            if (string.IsNullOrWhiteSpace(worldlineSeed))
                throw new ArgumentException("必须提供新的世界线种子", nameof(worldlineSeed));
            WorldState state = SnapshotSerializer.CloneState(snapshot.State);
            state.Seed = worldlineSeed;
            if (!string.IsNullOrWhiteSpace(worldlineId)) state.WorldlineId = worldlineId;
            return state;
        }
    }
}
