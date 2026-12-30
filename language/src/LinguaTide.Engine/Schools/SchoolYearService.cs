using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Schools
{
    /// <summary>把学派年度步骤挂入 7.7.3：第 1 步计时、第 6 步启动、第 7 步语言、第 8 步支持。</summary>
    public sealed class SchoolYearService
    {
        public SchoolYearService(GameConfig config, IDecisionPolicy decisionPolicy = null)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            Schools = new SchoolService(config);
            Actions = new SchoolActionService(config, Schools);
            Reactions = new SchoolReactionService(config, Schools);
            Decisions = new DecisionEngine(config, decisionPolicy);
            Ai = new AiSchoolService(config, Schools, Actions, Reactions, Decisions);
        }

        public GameConfig Config { get; private set; }
        public SchoolService Schools { get; private set; }
        public SchoolActionService Actions { get; private set; }
        public SchoolReactionService Reactions { get; private set; }
        public DecisionEngine Decisions { get; private set; }
        public AiSchoolService Ai { get; private set; }

        public void AdvanceTimers(WorldState world, int year)
        {
            if (world.Schools.Count == 0) return;
            Actions.AdvanceDurations(world, year);
            Reactions.AdvanceCanonRevisions(world, year);
            Reactions.AdvanceOffers(world, year);
        }

        public void BeginActions(WorldState world, int year)
        {
            if (world.Schools.Count == 0) return;
            Actions.ActivateQueued(world, year);
        }

        public void AddLanguageModifiers(WorldState world, LanguageModifiers modifiers, int year)
        {
            if (world.Schools.Count == 0) return;
            Actions.AddLanguageModifiers(world, modifiers, year);
        }

        public void ApplyPostLanguage(WorldState world, int year)
        {
            if (world.Schools.Count == 0) return;
            Actions.ApplyPostLanguageEffects(world, year);
        }

        /// <summary>v1.13：专属行为持续效果每年结算——支持/名望增量、正统性流失，并清理过期效果。</summary>
        private void SettleExclusiveEffects(WorldState world, int year)
        {
            if (world.ExclusiveEffects == null || world.ExclusiveEffects.Count == 0) return;
            foreach (var eff in ExclusiveEffectService.Active(world, ExclusiveEffectService.SupportBonus, year))
            {
                if (world.Schools.All(s => s.Id != eff.PartnerId)) continue;
                Schools.AddOrSetSupport(world, eff.PartnerId, eff.TargetId,
                    Math.Min(100, Schools.Support(world, eff.PartnerId, eff.TargetId) + eff.Value));
            }
            foreach (var eff in ExclusiveEffectService.Active(world, ExclusiveEffectService.StandingBonus, year))
            {
                School school = world.Schools.FirstOrDefault(s => s.Id == eff.TargetId);
                if (school != null) Schools.ChangeStanding(world, school, eff.Value);
            }
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active))
            {
                double drain = ExclusiveEffectService.LegitimacyDrain(world, polity.Id, year);
                if (drain > 0) polity.Legitimacy = Math.Max(0, polity.Legitimacy - drain);
            }
            ExclusiveEffectService.Prune(world, year);
        }

        public void SettleAnnualSupport(WorldState world, int year)
        {
            if (world.Schools.Count == 0) return;
            // v1.13：记录“推进后告知玩家”的与本派相关变化（支持/名望），比较前后差异。
            School player = Schools.GetPlayerSchool(world);
            double beforeStanding = player != null ? player.Standing : 0;
            var beforeSupport = player == null ? new Dictionary<int, double>()
                : world.Settlements.ToDictionary(s => s.Id, s => Schools.Support(world, player.Id, s.Id));
            Actions.SettleAnnualSupport(world, year);
            SettleExclusiveEffects(world, year);
            Schools.SettleMarginalization(world, year);
            // 每年只保留本年度的通知（覆盖上一年的），避免无限累积。
            if (world.LastChangeNotices == null) world.LastChangeNotices = new List<PlayerChangeNotice>();
            world.LastChangeNotices.RemoveAll(n => n.Year != year);
            if (player != null)
            {
                double standingDelta = player.Standing - beforeStanding;
                if (Math.Abs(standingDelta) >= 0.05)
                {
                    world.LastChangeNotices.Add(new PlayerChangeNotice
                    {
                        Year = year,
                        Kind = "STANDING",
                        Title = "名望变化",
                        Detail = (standingDelta > 0 ? "+" : "") + standingDelta.ToString("0.0") + "（现 " + player.Standing.ToString("0.0") + "）"
                    });
                }
                foreach (var s in world.Settlements.Where(s => s.Status == SettlementStatus.Active))
                {
                    double beforeS;
                    beforeSupport.TryGetValue(s.Id, out beforeS);
                    double afterS = Schools.Support(world, player.Id, s.Id);
                    double d = afterS - beforeS;
                    if (Math.Abs(d) >= 0.05)
                    {
                        world.LastChangeNotices.Add(new PlayerChangeNotice
                        {
                            Year = year,
                            Kind = "SUPPORT",
                            Title = s.Name + " 本派支持变化",
                            Detail = (d > 0 ? "+" : "") + d.ToString("0.0") + "（现 " + afterS.ToString("0.0") + "）"
                        });
                    }
                }
            }
        }

        /// <summary>殉道效应中的政权正统性年扣减（10 年；计入后续 7.10.2 语言类总封顶）。</summary>
        public void SettleMartyrLegitimacy(WorldState world, int year)
        {
            if (world.Martyrs.Count == 0) return;
            foreach (var martyr in world.Martyrs.Where(m => m.StartYear <= year && year <= m.EndYear)
                .OrderBy(m => m.Id))
            {
                Polity polity = world.Polities.FirstOrDefault(p => p.Id == martyr.PolityId);
                if (polity == null) continue;
                double penalty = Config.Balance.School.MartyrLegitimacyPenalty;
                polity.Legitimacy = Math.Max(0.0, polity.Legitimacy - penalty);
            }
        }

        /// <summary>第 9 步：殉道正统性、委托履约/违约、三年连续关系达标的合宗。</summary>
        public void SettleGovernance(WorldState world, int year)
        {
            SettleMartyrLegitimacy(world, year);
            if (world.LanguageCommissions.Count > 0) Reactions.AdvanceCommissions(world, year);
            if (world.SchoolRelations.Count > 0) Reactions.AdvanceMerges(world, year);
        }

        public void ProcessAiSchools(WorldState world, int year)
        {
            if (world.AiSchoolsEnabled) Ai.Process(world, year);
        }
    }
}
