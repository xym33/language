using System;
using System.Collections.Generic;
using System.Threading;
using LinguaTide.Engine.Archives;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using LinguaTide.Engine.Schools;

namespace LinguaTide.Engine.Time
{
    /// <summary>
    /// 规则 v1.5 §7.7.3 的年度 tick 管线。步骤编号是稳定契约：
    /// 后续阶段只能填充对应步骤，不得调整顺序。
    /// P3 仅接通第 1、7、8 步的语言子系统，其余步骤保留为显式空实现。
    /// </summary>
    public sealed class TickPipeline
    {
        private readonly GameConfig _config;
        private readonly LanguageEngine _language;
        private readonly SchoolYearService _schoolYear;
        private readonly PoliticsYearService _politics;
        private readonly PopulationService _population;
        private readonly ArchiveService _archive;

        public TickPipeline(GameConfig config, LanguageEngine language = null,
            IDecisionPolicy decisionPolicy = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _language = language ?? new LanguageEngine(config);
            _schoolYear = new SchoolYearService(config, decisionPolicy);
            _politics = new PoliticsYearService(config, decisionPolicy);
            _population = new PopulationService(config, _language);
            _archive = new ArchiveService(config, _language);
        }

        /// <summary>推进一步并返回可核对的步骤轨迹（轨迹不属于世界状态，不写入快照）。</summary>
        public TickTrace AdvanceYear(WorldState world, LanguageModifiers modifiers = null)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            modifiers = modifiers ?? new LanguageModifiers();
            LanguageModifiers effective = modifiers.Clone();
            var trace = new TickTrace(world.Year + 1);

            // 1. 时代推进与行动/建设计时；语言时代、新概念、院舍与立说到期都在第 1 步结算。
            RunStep(trace, world, 1, "ERA_AND_TIMERS", true, () =>
            {
                _language.BeginYear(world);
                _schoolYear.AdvanceTimers(world, world.Year);
            });

            // 2. 基础设施工程推进（P6）。
            RunStep(trace, world, 2, "INFRASTRUCTURE", false, NoOp);

            // 3. 战争、占领、难民（P6）。
            RunStep(trace, world, 3, "WAR", true,
                () => _politics.ProcessWars(world, world.Year));

            // 4. 独立计数、自治复核、新政权（P6）。
            RunStep(trace, world, 4, "SETTLEMENT_AND_POLITY", true, () =>
            {
                _politics.UpdateSettlements(world, world.Year);
            });

            // 5. 文化同化与混合文化（P7）。
            RunStep(trace, world, 5, "CULTURE", true,
                () => _politics.UpdateCulture(world, world.Year));

            // 6. 行动与行政启停/合法性结算（P4）：排队行动生效，并生成本年语言修正。
            RunStep(trace, world, 6, "ACTIONS_AND_ADMIN", true, () =>
            {
                _schoolYear.BeginActions(world, world.Year);
                _schoolYear.AddLanguageModifiers(world, effective, world.Year);
                _politics.AddLanguageModifiers(world, effective);
            });

            // 7. 语言系统结算：这里才掷语言概率骰、改词形、改语言认同；随后结算学派行动的词形输出。
            RunStep(trace, world, 7, "LANGUAGE", true, () =>
            {
                _language.SettleYear(world, effective);
                _schoolYear.ApplyPostLanguage(world, world.Year);
                _language.InvalidateIntelligibilityCache();
            });

            // 8. 互通度与聚合更新；声望衰减、学派支持度在此结算。
            RunStep(trace, world, 8, "INTELLIGIBILITY_AND_AGGREGATES", true, () =>
            {
                _language.CompleteYear(world);
                _schoolYear.SettleAnnualSupport(world, world.Year);
            });

            // 9. 治理成本、误译、关系漂移、议和阈值（P6/P7）；P4 接入学派殉道的正统性年扣减。
            RunStep(trace, world, 9, "GOVERNANCE_AND_RELATIONS", true, () =>
            {
                _politics.UpdateRelationsAndFriction(world, world.Year);
                _schoolYear.SettleGovernance(world, world.Year);
                _politics.SettleLanguageAdministrationCosts(world, world.Year);
            });

            // 10. 5 年 / 10 年复盘窗口（P6/P7）；AI 检查年生成、主窗口与 2 年外交窗口。
            RunStep(trace, world, 10, "REVIEW_WINDOWS", true, () =>
            {
                _politics.RunCultureReview(world, world.Year);
                _politics.RunAutonomyReviews(world, world.Year);
                _politics.SettleSuppressions(world, world.Year);
                _politics.RunLanguageAdministration(world, world.Year);
                _politics.RunPoliticalPolicies(world, world.Year);
                _politics.RunDiplomacy(world, world.Year);
                _schoolYear.ProcessAiSchools(world, world.Year);
            });

            // 11. 人口与聚落结算（v1.6 4.5/4.4）：增长、外流、拥挤、灾害、新建/废弃、迁移混合与迁移词形。
            // v1.11：A0（未启用政治层）为纯语言基线，不执行人口/聚落步骤；启用政治层的世界（B0/正式游戏）才运行。
            RunStep(trace, world, 11, "POPULATION_AND_SETTLEMENTS", true, () =>
            {
                if (world.PoliticsEnabled) _population.RunYear(world, world.Year);
            });
            // 12. v1.13：学派待处理事件生成（查封到期/受任邀请/竞争挑战/信众请愿）；每年刷新 1 个学派行动点。
            RunStep(trace, world, 12, "SCHOOL_PENDING", true, () =>
            {
                world.ActionPoints = 2;
                var pending = new SchoolPendingDecisionService(_config, new SchoolService(_config), null, _politics);
                pending.Generate(world, world.Year);
            });
            _archive.CaptureIfDue(world);

            return trace;
        }

        /// <summary>连续推进；每个 tick 仍完整走 11 步，不合并、不重排。</summary>
        public TickTrace[] Advance(WorldState world, int years, LanguageModifiers modifiers = null,
            CancellationToken ct = default)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            if (years < 0) throw new ArgumentOutOfRangeException(nameof(years));
            var traces = new List<TickTrace>(years);
            for (int i = 0; i < years; i++)
            {
                ct.ThrowIfCancellationRequested();
                traces.Add(AdvanceYear(world, modifiers));
            }
            return traces.ToArray();
        }

        private static void NoOp()
        {
        }

        private static void RunStep(TickTrace trace, WorldState world, int step, string code,
            bool implemented, Action action)
        {
            int eventsBefore = world.Events.Count;
            int historyBefore = world.FormHistory.Count;
            action();
            trace.Steps.Add(new TickStepTrace
            {
                Step = step,
                Code = code,
                Implemented = implemented,
                EventCountDelta = world.Events.Count - eventsBefore,
                FormHistoryDelta = world.FormHistory.Count - historyBefore
            });
        }
    }

    public sealed class TickTrace
    {
        public TickTrace(int year)
        {
            Year = year;
            Steps = new List<TickStepTrace>();
        }

        public int Year { get; private set; }
        public List<TickStepTrace> Steps { get; private set; }
    }

    public sealed class TickStepTrace
    {
        public int Step { get; set; }
        public string Code { get; set; }
        public bool Implemented { get; set; }
        public int EventCountDelta { get; set; }
        public int FormHistoryDelta { get; set; }
    }
}
