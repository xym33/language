using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Language
{
    /// <summary>
    /// 年度语言结算（v1.5 第 5 节；7.7.3 第 7 步的 A0 子集）。
    /// 固定顺序：时代与新概念 → 创新 → 词汇扩散 → 规则传播 → 借词 → 认同与复兴 → 声望衰减 → 互通度刷新。
    /// 全部随机按 (世界线种子, 年, 阶段, 决策码, 行动者, 序号) 派生；所有词形变化必须经过 RecordChange 写入 FormHistory。
    /// </summary>
    public sealed class LanguageEngine
    {
        private readonly GameConfig _config;
        private readonly Dictionary<long, int> _intelligibilityCache = new Dictionary<long, int>();
        private readonly HashSet<int> _dirty = new HashSet<int>();

        private sealed class OutputCounter
        {
            public int Count;
            public double Sum;
        }

        public LanguageEngine(GameConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>
        /// 直接推进一年（A0 与既有测试入口）。保持 P2 的完整结果与顺序：
        /// 时代/新概念 → 创新 → 词汇扩散 → 规则传播 → 借词 → 认同与复兴 → 声望衰减 → 互通度刷新。
        /// TickPipeline 会把同一过程拆成第 1、7、8 步调用，以保证 7.7.3 的年度顺序。
        /// </summary>
        public void AdvanceYear(WorldState world, LanguageModifiers modifiers = null)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            modifiers = modifiers ?? new LanguageModifiers();
            BeginYear(world);
            SettleYear(world, modifiers);
            CompleteYear(world);
        }

        /// <summary>7.7.3 第 1 步：推进年份并结算时代与新概念。每年只能推进一次。</summary>
        public void BeginYear(WorldState world)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            world.Year++;
            _dirty.Clear();
            UnlockConcepts(world, world.Year);
        }

        /// <summary>
        /// 7.7.3 第 7 步：所有语言概率掷骰、词形变化与语言认同变化。
        /// 只读取 BeginYear 已推进的年份；不再自增年份。
        /// </summary>
        public void SettleYear(WorldState world, LanguageModifiers modifiers = null)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            modifiers = modifiers ?? new LanguageModifiers();
            int year = world.Year;

            var lex = BuildLexiconMap(world);
            var settlements = world.Settlements
                .Where(s => s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id)
                .ToList();
            var ruleDefs = _config.SoundRules.ToDictionary(r => r.Id, r => r);
            var output = new Dictionary<int, OutputCounter>();

            Innovate(world, settlements, lex, ruleDefs, modifiers, year);
            Diffuse(world, settlements, lex, ruleDefs, modifiers, year);
            SpreadRules(world, lex, ruleDefs, modifiers, year, output);
            Borrow(world, lex, modifiers, year, output);
            UpdateIdentityAndRevival(world, settlements, lex, modifiers, year);
        }

        /// <summary>7.7.3 第 8 步：声望年衰减与受影响的互通度/聚落语言整合刷新。</summary>
        public void CompleteYear(WorldState world)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            var settlements = world.Settlements
                .Where(s => s.Status == SettlementStatus.Active)
                .OrderBy(s => s.Id)
                .ToList();
            var lex = BuildLexiconMap(world);
            DecayPrestige(world, settlements);
            RefreshIntelligibility(world, lex);
        }

        // ---------- 时代与新概念（5.8） ----------

        private void UnlockConcepts(WorldState world, int year)
        {
            // v1.9 时间轴：时代阈值 60/150/240（Timeline 统一维护），概念解锁年份随 concepts.json 同步。
            Era era = Timeline.EraAt(year);
            if (era != world.Era)
            {
                world.Era = era;
                AddEvent(world, year, "ERA", "进入" + EraName(world.Era), null, null);
            }
            // v1.13：概念分两类。
            //   ① 时代概念：所属时代到来后，所有活跃聚落各自造词（不再要求院舍条件）；
            //      `requiresHouse` 字段仍保留、若配置了就按院舍条件过滤（默认不配置）。
            //   ② 地形概念：与时代无关，只在该地形的聚落出现，按 yearly TerrainChance 随机触发；
            //      出现的聚落直接造出该词（首年即生成，不强求院舍）。
            var eraConcepts = _config.Concepts
                .Where(c => !c.Terrain.HasValue && c.UnlockYear <= year && (int)c.Era <= (int)world.Era)
                .OrderBy(c => c.UnlockYear).ThenBy(c => c.Id).ToList();

            foreach (var concept in eraConcepts)
            {
                var eligible = world.Settlements
                    .Where(s => s.Status == SettlementStatus.Active)
                    .Where(s => CanFormConcept(world, s, concept))
                    .OrderBy(s => s.Id).ToList();
                if (eligible.Count == 0) continue;

                // 概念定义全局只登记一次，时代取配置里的所属时代（不随顺延年份漂移）。
                var meaning = world.Meanings.FirstOrDefault(m => m.Id == concept.Id);
                if (meaning == null)
                {
                    meaning = new WorldMeaning
                    {
                        Id = concept.Id,
                        Code = concept.Code,
                        Name = concept.Name,
                        IsCore = false,
                        EraUnlocked = (int)concept.Era,
                        ProtoTokens = new List<string>()
                    };
                    world.Meanings.Add(meaning);
                }

                bool anyNew = false;
                foreach (var settlement in eligible)
                {
                    if (world.Lexicon.Any(e => e.SettlementId == settlement.Id && e.MeaningId == concept.Id))
                        continue;
                    anyNew = true;
                    FormConceptInSettlement(world, settlement, concept, year);
                }
                if (anyNew)
                {
                    AddEvent(world, year, "NEW_CONCEPT", "新概念「" + concept.Name + "」出现", null, null);
                }
            }

            // 地形概念：与时代无关，按地形随机出现。
            foreach (var concept in _config.Concepts
                .Where(c => c.Terrain.HasValue).OrderBy(c => c.Id))
            {
                if (concept.TerrainChance <= 0) continue;
                var activeSettlements = world.Settlements
                    .Where(s => s.Status == SettlementStatus.Active
                        && s.Terrain == concept.Terrain.Value)
                    .OrderBy(s => s.Id).ToList();
                if (activeSettlements.Count == 0) continue;

                var meaning = world.Meanings.FirstOrDefault(m => m.Id == concept.Id);
                if (meaning == null)
                {
                    meaning = new WorldMeaning
                    {
                        Id = concept.Id,
                        Code = concept.Code,
                        Name = concept.Name,
                        IsCore = false,
                        EraUnlocked = 0, // 地形概念与时代无关
                        ProtoTokens = new List<string>()
                    };
                    world.Meanings.Add(meaning);
                }

                // 随机触发：每个符合条件的聚落每年一次独立判定（确定性哈希，不受遍历顺序影响）。
                var triggered = new List<Settlement>();
                foreach (var settlement in activeSettlements)
                {
                    if (world.Lexicon.Any(e => e.SettlementId == settlement.Id && e.MeaningId == concept.Id))
                        continue;
                    double roll = HashRng.Uniform01(world.Seed, year, "LANG_TERRAIN_CONCEPT",
                        "terrain:" + concept.Id, settlement.Id, 0);
                    if (roll < concept.TerrainChance)
                        triggered.Add(settlement);
                }
                foreach (var settlement in triggered)
                {
                    FormConceptInSettlement(world, settlement, concept, year);
                }
                if (triggered.Count > 0)
                {
                    AddEvent(world, year, "NEW_CONCEPT", "新概念「" + concept.Name + "」出现", null, null);
                }
            }
        }

        /// <summary>
        /// 概念在某聚落可成立：v1.13 起时代概念默认不要求院舍（所有活跃聚落都满足）；
        /// 仅当配置里显式给了 requiresHouse 时才要求该聚落自身拥有对应可用院舍（Building/Destroyed/Underground 不算）。
        /// </summary>
        private static bool CanFormConcept(WorldState world, Settlement settlement, ConceptDef concept)
        {
            if (!concept.RequiresHouse.HasValue) return true;
            HouseType need = concept.RequiresHouse.Value;
            return world.Houses.Any(h => h.SettlementId == settlement.Id
                && h.Type == need && h.State == HouseState.Active);
        }

        private void FormConceptInSettlement(WorldState world, Settlement settlement, ConceptDef concept, int year)
        {
            var candidates = WordFormationService.GenerateCandidates(
                world, _config, settlement, concept, world.Seed, year);
            var pickRng = new RandStream(world.Seed, "LANG_FORMATION",
                "default:" + concept.Id, settlement.Id, year);
            int defaultIndex = pickRng.NextInt(candidates.Count);

            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                world.WordCandidates.Add(new WordCandidate
                {
                    Id = world.NextCandidateId++,
                    MeaningId = concept.Id,
                    SettlementId = settlement.Id,
                    Form = LanguageMath.Join(c.Tokens),
                    FormTokens = new List<string>(c.Tokens),
                    FormationType = c.FormationType,
                    ComponentsJson = c.ComponentsJson,
                    Gloss = c.Gloss,
                    IsDefault = i == defaultIndex,
                    CreatedYear = year,
                    State = i == defaultIndex ? "Default" : "Candidate"
                });
            }

            var chosen = candidates[defaultIndex];
            var tokens = new List<string>(chosen.Tokens);
            string gloss = chosen.Gloss;

            // v1.13：新词即时适配——本聚落当前 Active 的音变规则做一次本地音系适配。
            var activeRules = world.Settlements.FirstOrDefault(s => s.Id == settlement.Id);
            string adaptedBy = null;
            if (activeRules != null)
            {
                foreach (var ruleState in activeRules.Rules.Where(r => r.State == RuleState.Active).OrderBy(r => r.AcquireOrder))
                {
                    var ruleDef = _config.SoundRules.FirstOrDefault(r => r.Id == ruleState.RuleId);
                    if (ruleDef == null) continue;
                    List<string> applied;
                    if (SoundRuleEvaluator.TryApply(ruleDef, tokens,
                        _config.Balance.Language.MinTokens, _config.Balance.Language.WordMaxTokens, out applied))
                    {
                        tokens = applied;
                        adaptedBy = ruleDef.Id.ToString();
                        break;
                    }
                }
            }

            var entry = new LexiconEntry
            {
                SettlementId = settlement.Id,
                MeaningId = concept.Id,
                FormTokens = tokens,
                CurrentForm = LanguageMath.Join(tokens),
                UpdatedYear = year,
                UpdatedCause = "SELECT_DEFAULT",
                FormationType = chosen.FormationType,
                ComponentsJson = chosen.ComponentsJson,
                Gloss = gloss
            };
            world.Lexicon.Add(entry);
            AddHistory(world, settlement.Id, concept.Id, year,
                "FORMATION_" + chosen.FormationType.ToUpperInvariant(), null, null,
                null, entry.FormTokens, null, entry.CurrentForm,
                gloss + (adaptedBy != null ? "（已按本地音变规则适配）" : "（系统默认候选）"));
            if (adaptedBy != null)
            {
                AddHistory(world, settlement.Id, concept.Id, year, "NEW_WORD_ADAPT",
                    null, null, chosen.Tokens, entry.FormTokens, LanguageMath.Join(chosen.Tokens), entry.CurrentForm,
                    "新词即时适配规则 #" + adaptedBy);
            }
            _dirty.Add(settlement.Id);
        }

        private static string EraName(Era era)
        {
            switch (era)
            {
                case Era.Script: return "文字时代";
                case Era.Print: return "印刷时代";
                case Era.Broadcast: return "广播时代";
                default: return "口传时代";
            }
        }

        // ---------- 创新（5.3） ----------

        private void Innovate(WorldState world, List<Settlement> settlements,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex,
            Dictionary<int, SoundRuleDef> ruleDefs, LanguageModifiers modifiers, int year)
        {
            var lang = _config.Balance.Language;
            foreach (var s in settlements)
            {
                double p = lang.NewRuleChance
                    * _config.Terrain(s.Terrain).InnovationMul
                    * modifiers.InnovationFor(s.Id);
                if (modifiers.BlockadedSettlements.Contains(s.Id)) p *= 2.5;
                if (year <= s.RevivalUntilYear) p *= 3.0; // 复兴反弹期
                p = LanguageMath.Clamp(p, 0.0, 1.0);

                var rng = new RandStream(world.Seed, "LANG_INNOVATION", "innovate", s.Id, year);
                if (rng.Next() >= p) continue;

                var owned = new HashSet<int>(s.Rules.Select(r => r.RuleId));
                var eligibleRules = ruleDefs.Values
                    .Where(r => !owned.Contains(r.Id))
                    .OrderBy(r => r.Id)
                    .Where(r => HasEligibleWord(s, r, lex, modifiers))
                    .ToList();
                if (eligibleRules.Count == 0) continue; // 空过

                var pick = eligibleRules[rng.NextInt(eligibleRules.Count)];
                AcquireRule(world, s, pick, "INNOVATION", null, year, lex, modifiers);
            }
        }

        /// <summary>获得一条规则：记录合格词、覆盖上限与获得顺序；不立即改词。测试亦可直接调用。</summary>
        public void AcquireRule(WorldState world, Settlement settlement, SoundRuleDef rule,
            string origin, int? sourceSettlementId, int year,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex, LanguageModifiers modifiers)
        {
            var lang = _config.Balance.Language;
            var eligible = EligibleMeanings(settlement, rule, lex, modifiers);
            int e = eligible.Count;
            var state = new SettlementRuleState
            {
                RuleId = rule.Id,
                AcquiredYear = year,
                AcquireOrder = settlement.Rules.Count == 0 ? 1 : settlement.Rules.Max(r => r.AcquireOrder) + 1,
                Origin = origin,
                SourceSettlementId = sourceSettlementId,
                EligibleAtAcquire = e,
                MaxChanged = Math.Max(1, (int)Math.Round(e * lang.RuleCoverage, MidpointRounding.AwayFromZero)),
                AppliedCount = 0,
                EligibleMeaningIds = eligible,
                State = RuleState.Active
            };
            settlement.Rules.Add(state);
            AddEvent(world, year, origin == "INNOVATION" ? "RULE_INNOVATION" : "RULE_SPREAD",
                settlement.Name + " 获得音变规则「" + rule.Name + "」",
                null, settlement.Id);
        }

        private List<int> EligibleMeanings(Settlement settlement, SoundRuleDef rule,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex, LanguageModifiers modifiers)
        {
            var lang = _config.Balance.Language;
            var result = new List<int>();
            Dictionary<int, LexiconEntry> entries;
            if (!lex.TryGetValue(settlement.Id, out entries)) return result;
            foreach (var kv in entries.OrderBy(k => k.Key))
            {
                if (modifiers.IsMeaningLocked(settlement.Id, kv.Key)) continue;
                List<string> output;
                if (SoundRuleEvaluator.TryApply(rule, kv.Value.FormTokens,
                    lang.MinTokens, lang.WordMaxTokens, out output))
                    result.Add(kv.Key);
            }
            return result;
        }

        private bool HasEligibleWord(Settlement settlement, SoundRuleDef rule,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex, LanguageModifiers modifiers)
        {
            var lang = _config.Balance.Language;
            Dictionary<int, LexiconEntry> entries;
            if (!lex.TryGetValue(settlement.Id, out entries)) return false;
            foreach (var kv in entries.OrderBy(k => k.Key))
            {
                if (modifiers.IsMeaningLocked(settlement.Id, kv.Key)) continue;
                List<string> output;
                if (SoundRuleEvaluator.TryApply(rule, kv.Value.FormTokens,
                    lang.MinTokens, lang.WordMaxTokens, out output))
                    return true;
            }
            return false;
        }

        // ---------- 词汇扩散（5.3） ----------

        private void Diffuse(WorldState world, List<Settlement> settlements,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex,
            Dictionary<int, SoundRuleDef> ruleDefs, LanguageModifiers modifiers, int year)
        {
            var lang = _config.Balance.Language;
            var coreIds = new HashSet<int>(world.Meanings.Where(m => m.IsCore).Select(m => m.Id));
            foreach (var s in settlements)
            {
                Dictionary<int, LexiconEntry> entries;
                if (!lex.TryGetValue(s.Id, out entries)) continue;
                var rules = s.Rules.OrderBy(r => r.AcquireOrder).ThenBy(r => r.RuleId).ToList();
                if (rules.Count == 0) continue;

                foreach (var kv in entries.OrderBy(k => k.Key))
                {
                    int meaningId = kv.Key;
                    var entry = kv.Value;
                    if (modifiers.IsMeaningLocked(s.Id, meaningId)) continue;

                    foreach (var rule in rules)
                    {
                        if (rule.State == RuleState.Settled) continue; // 例外词与新词都不再适应
                        var def = ruleDefs[rule.RuleId];
                        List<string> output;
                        if (!SoundRuleEvaluator.TryApply(def, entry.FormTokens,
                            lang.MinTokens, lang.WordMaxTokens, out output)) continue;

                        var rng = new RandStream(world.Seed, "LANG_DIFFUSION",
                            "d:" + rule.RuleId + ":" + meaningId, s.Id, year);
                        if (rng.Next() >= lang.VocabularyDiffusionRate) continue;

                        // v1.11 4.5.7：迁移带入的词形（MIGRATION/REFUGEE/ABANDON_REFUGEE）与借词同属外来词，
                        // 在本地规则下适应时记为 LOAN_ADAPT（原实现漏判，会被记为 RULE）。
                        bool borrowed = entry.UpdatedCause == "BORROW" || entry.UpdatedCause == "LOAN_ADAPT"
                            || entry.UpdatedCause == "MIGRATION" || entry.UpdatedCause == "REFUGEE"
                            || entry.UpdatedCause == "ABANDON_REFUGEE";
                        string cause = borrowed ? "LOAN_ADAPT" : "RULE";
                        string oldForm = entry.CurrentForm;
                        var oldTokens = new List<string>(entry.FormTokens);
                        entry.FormTokens = output;
                        entry.CurrentForm = LanguageMath.Join(output);
                        entry.UpdatedYear = year;
                        entry.UpdatedCause = cause;
                        AddHistory(world, s.Id, meaningId, year, cause, rule.RuleId, null,
                            oldTokens, output, oldForm, entry.CurrentForm, def.Name);

                        if (rule.EligibleMeaningIds.Contains(meaningId)
                            && !rule.AppliedMeaningIds.Contains(meaningId))
                        {
                            rule.AppliedMeaningIds.Add(meaningId);
                            rule.AppliedCount++;
                            if (rule.AppliedCount >= rule.MaxChanged)
                            {
                                rule.State = RuleState.Settled;
                                rule.ExceptionMeaningIds = rule.EligibleMeaningIds
                                    .Where(id => !rule.AppliedMeaningIds.Contains(id))
                                    .OrderBy(id => id)
                                    .ToList();
                            }
                        }
                        if (coreIds.Contains(meaningId)) _dirty.Add(s.Id);
                        break; // 同词同年最多一条规则
                    }
                }
            }
        }

        // ---------- 规则传播（5.4） ----------

        private void SpreadRules(WorldState world,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex,
            Dictionary<int, SoundRuleDef> ruleDefs, LanguageModifiers modifiers,
            int year, Dictionary<int, OutputCounter> output)
        {
            var lang = _config.Balance.Language;
            var byId = world.Settlements.ToDictionary(s => s.Id, s => s);
            foreach (var route in world.Routes.OrderBy(r => r.Id))
            {
                if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= year) continue;
                Settlement from, to;
                if (!byId.TryGetValue(route.FromSettlementId, out from)
                    || !byId.TryGetValue(route.ToSettlementId, out to)) continue;
                if (from.Status != SettlementStatus.Active || to.Status != SettlementStatus.Active) continue;

                double cEff = LanguageMath.CEff(world, route, modifiers);
                if (cEff <= 0) continue;

                for (int dir = 0; dir < 2; dir++)
                {
                    var source = dir == 0 ? from : to;
                    var target = dir == 0 ? to : from;
                    double treaty = modifiers.SpreadTreatyFor(world, source, target);
                    var targetOwned = new HashSet<int>(target.Rules.Select(r => r.RuleId));
                    foreach (var rule in source.Rules.OrderBy(r => r.AcquireOrder).ThenBy(r => r.RuleId))
                    {
                        if (targetOwned.Contains(rule.RuleId)) continue;
                        if (rule.AppliedCount < 1) continue; // 来源必须改变过至少一词
                        var def = ruleDefs[rule.RuleId];
                        if (!HasEligibleWord(target, def, lex, modifiers)) continue;

                        double p = lang.RuleSpreadChance * cEff * (0.5 + source.Prestige) * treaty
                            * modifiers.ForeignAdoptionFor(target.Id);
                        if (year <= target.RevivalUntilYear) p *= 0.3;
                        p = LanguageMath.Clamp(p, 0.0, 1.0);

                        var rng = new RandStream(world.Seed, "LANG_SPREAD",
                            "s:" + route.Id + ":" + dir + ":" + rule.RuleId, target.Id, year);
                        if (rng.Next() >= p) continue;

                        AcquireRule(world, target, def, "RULE_DIFFUSION", source.Id, year, lex, modifiers);
                        targetOwned.Add(rule.RuleId);
                        AddOutputPrestige(source, 0.005, output);
                    }
                }
            }
        }

        // ---------- 借词（5.5） ----------

        private void Borrow(WorldState world,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex,
            LanguageModifiers modifiers, int year, Dictionary<int, OutputCounter> output)
        {
            var lang = _config.Balance.Language;
            var byId = world.Settlements.ToDictionary(s => s.Id, s => s);
            var coreIds = new HashSet<int>(world.Meanings.Where(m => m.IsCore).Select(m => m.Id));
            var meanings = world.Meanings.OrderBy(m => m.Id).ToList();

            foreach (var route in world.Routes.OrderBy(r => r.Id))
            {
                if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= year) continue;
                Settlement from, to;
                if (!byId.TryGetValue(route.FromSettlementId, out from)
                    || !byId.TryGetValue(route.ToSettlementId, out to)) continue;
                if (from.Status != SettlementStatus.Active || to.Status != SettlementStatus.Active) continue;

                double cEff = LanguageMath.CEff(world, route, modifiers);
                if (cEff <= 0) continue;
                // 借词条约倍率按方向生效：以 人口×声望 加权两方向的倍率（5.5）。
                double wFrom = from.Population * from.Prestige;
                double wTo = to.Population * to.Prestige;
                double weightSum = wFrom + wTo;
                double treaty = weightSum > 0
                    ? (wFrom * modifiers.BorrowTreatyFor(world, from, to)
                        + wTo * modifiers.BorrowTreatyFor(world, to, from)) / weightSum
                    : modifiers.BorrowTreatyFor(world, from, to);
                double p = LanguageMath.Clamp(lang.BorrowChance * cEff * treaty, 0.0, 1.0);

                var eventRng = new RandStream(world.Seed, "LANG_BORROW", "b:" + route.Id, route.Id, year);
                if (eventRng.Next() >= p) continue;

                var dirRng = new RandStream(world.Seed, "LANG_BORROW", "dir:" + route.Id, route.Id, year);
                var source = dirRng.Next() * (wFrom + wTo) < wFrom ? from : to;
                var target = source == from ? to : from;

                var gateRng = new RandStream(world.Seed, "LANG_BORROW", "gate:" + route.Id, route.Id, year);
                double adoption = modifiers.ForeignAdoptionFor(target.Id);
                if (year <= target.RevivalUntilYear) adoption *= 0.3;
                if (gateRng.Next() >= adoption) continue;

                Dictionary<int, LexiconEntry> srcLex, dstLex;
                if (!lex.TryGetValue(source.Id, out srcLex) || !lex.TryGetValue(target.Id, out dstLex)) continue;

                var candidates = new List<KeyValuePair<int, double>>();
                foreach (var m in meanings)
                {
                    LexiconEntry se, de;
                    if (!srcLex.TryGetValue(m.Id, out se) || !dstLex.TryGetValue(m.Id, out de)) continue;
                    if (se.CurrentForm == de.CurrentForm) continue;
                    if (modifiers.IsMeaningLocked(target.Id, m.Id)) continue;
                    double weight = m.IsCore ? lang.BorrowWeights.Core
                        : m.EraUnlocked > 0 ? lang.BorrowWeights.NewConcept
                        : lang.BorrowWeights.Other;
                    candidates.Add(new KeyValuePair<int, double>(m.Id, weight));
                }
                if (candidates.Count == 0) continue;

                var pickRng = new RandStream(world.Seed, "LANG_BORROW", "pick:" + route.Id, route.Id, year);
                double total = candidates.Sum(c => c.Value);
                double u = pickRng.Next() * total;
                int chosenMeaning = candidates[candidates.Count - 1].Key;
                foreach (var c in candidates)
                {
                    if (u < c.Value) { chosenMeaning = c.Key; break; }
                    u -= c.Value;
                }

                var srcEntry = srcLex[chosenMeaning];
                var dstEntry = dstLex[chosenMeaning];
                string oldForm = dstEntry.CurrentForm;
                var oldTokens = new List<string>(dstEntry.FormTokens);
                dstEntry.FormTokens = new List<string>(srcEntry.FormTokens);
                dstEntry.CurrentForm = srcEntry.CurrentForm;
                dstEntry.UpdatedYear = year;
                dstEntry.UpdatedCause = "BORROW";
                // 词源随词传播：借词保留来源地的构词方式/词根/释义（历史来源信息）。
                dstEntry.FormationType = srcEntry.FormationType;
                dstEntry.ComponentsJson = srcEntry.ComponentsJson;
                dstEntry.Gloss = srcEntry.Gloss;
                AddHistory(world, target.Id, chosenMeaning, year, "BORROW", null, source.Id,
                    oldTokens, dstEntry.FormTokens, oldForm, dstEntry.CurrentForm,
                    "借自 " + source.Name);
                if (coreIds.Contains(chosenMeaning)) _dirty.Add(target.Id);

                string pairKey = source.Id + ">" + target.Id;
                int pairCount;
                world.BorrowPairCounts.TryGetValue(pairKey, out pairCount);
                pairCount++;
                world.BorrowPairCounts[pairKey] = pairCount;
                double amount = pairCount == 1 ? 0.01 : pairCount == 2 ? 0.005 : 0.002;
                AddOutputPrestige(source, amount, output);
            }
        }

        /// <summary>语言输出回哺声望：每聚落每年至多 5 条、总增量 ≤0.05（7.10.1）。</summary>
        private static void AddOutputPrestige(Settlement source, double amount,
            Dictionary<int, OutputCounter> output)
        {
            OutputCounter counter;
            if (!output.TryGetValue(source.Id, out counter))
            {
                counter = new OutputCounter();
                output[source.Id] = counter;
            }
            if (counter.Count >= 5 || counter.Sum + amount > 0.05) return;
            counter.Count++;
            counter.Sum += amount;
            source.Prestige = Math.Min(1.5, source.Prestige + amount);
        }

        // ---------- 认同与方言复兴（5.9） ----------

        private void UpdateIdentityAndRevival(WorldState world, List<Settlement> settlements,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex, LanguageModifiers modifiers, int year)
        {
            var lang = _config.Balance.Language;
            foreach (var s in settlements)
            {
                double delta = modifiers.IdentityDeltaFor(s.Id);
                // 地形自然回复（上限 80）。
                double drift = _config.Terrain(s.Terrain).IdentityDrift;
                if (drift > 0 && s.LanguageIdentity < 80)
                    delta += Math.Min(drift, 80 - s.LanguageIdentity);
                delta = LanguageMath.Clamp(delta, -2.0, 2.0);
                s.LanguageIdentity = LanguageMath.Clamp(s.LanguageIdentity + delta, 0, 100);

                if (s.LanguageIdentity >= 25) continue;
                if (!modifiers.StandardizationSettlements.Contains(s.Id)) continue;
                if (s.LastRevivalYear.HasValue && year - s.LastRevivalYear.Value < lang.RevivalCooldownYears) continue;

                var restorable = FindRestorableForm(world, s, lex, modifiers);
                if (restorable == null) continue;

                int meaningId = restorable.Item1;
                var tokens = restorable.Item2;
                Dictionary<int, LexiconEntry> entries;
                if (!lex.TryGetValue(s.Id, out entries)) continue;
                var entry = entries[meaningId];
                string oldForm = entry.CurrentForm;
                var oldTokens = new List<string>(entry.FormTokens);
                entry.FormTokens = new List<string>(tokens);
                entry.CurrentForm = LanguageMath.Join(tokens);
                entry.UpdatedYear = year;
                entry.UpdatedCause = "REVIVAL";
                AddHistory(world, s.Id, meaningId, year, "REVIVAL", null, null,
                    oldTokens, entry.FormTokens, oldForm, entry.CurrentForm, "方言复兴：恢复历史本地词形");
                s.LanguageIdentity = lang.RevivalIdentityReset;
                s.LastRevivalYear = year;
                s.RevivalUntilYear = year + lang.RevivalReboundYears;
                AddEvent(world, year, "REVIVAL", s.Name + " 发生方言复兴", null, s.Id);
            }
        }

        /// <summary>找一个可恢复的历史本地词形：该聚落过去出现过、当前未采用、未锁定。</summary>
        private Tuple<int, List<string>> FindRestorableForm(WorldState world, Settlement settlement,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex, LanguageModifiers modifiers)
        {
            Dictionary<int, LexiconEntry> entries;
            if (!lex.TryGetValue(settlement.Id, out entries)) return null;
            var candidates = new List<Tuple<int, List<string>>>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var h in world.FormHistory
                .Where(h => h.SettlementId == settlement.Id)
                .OrderBy(h => h.Id))
            {
                if (h.OldTokens == null || h.OldTokens.Count == 0) continue;
                LexiconEntry current;
                if (!entries.TryGetValue(h.MeaningId, out current)) continue;
                if (current.CurrentForm == LanguageMath.Join(h.OldTokens)) continue;
                if (modifiers.IsMeaningLocked(settlement.Id, h.MeaningId)) continue;
                string key = h.MeaningId + ":" + LanguageMath.Join(h.OldTokens);
                if (!seen.Add(key)) continue;
                candidates.Add(Tuple.Create(h.MeaningId, new List<string>(h.OldTokens)));
            }
            if (candidates.Count == 0) return null;
            var rng = new RandStream(world.Seed, "LANG_REVIVAL", "pick", settlement.Id, world.Year);
            return candidates[rng.NextInt(candidates.Count)];
        }

        // ---------- 声望衰减（7.10.1） ----------

        private void DecayPrestige(WorldState world, List<Settlement> settlements)
        {
            var lang = _config.Balance.Language;
            foreach (var s in settlements)
            {
                s.Prestige = LanguageMath.Clamp(s.Prestige - lang.PrestigeDecay,
                    lang.PrestigeMin, lang.PrestigeMax);
            }
        }

        // ---------- 互通度与聚落聚合（5.7 / 7.10.2） ----------

        /// <summary>学派行动（如顺化采纳）改动词库后，通知语言引擎丢弃旧互通度缓存。</summary>
        public void InvalidateIntelligibilityCache()
        {
            _intelligibilityCache.Clear();
            _dirty.Clear();
        }

        /// <summary>取词形互通度（带脏对缓存）。有效互通度的 +15/+10 修正在学派/行政层叠加。</summary>
        public int GetFormIntelligibility(WorldState world, int a, int b)
        {
            if (a == b) return 100;
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            long key = ((long)lo << 32) | (uint)hi;
            int cached;
            if (_intelligibilityCache.TryGetValue(key, out cached)) return cached;
            int score = IntelligibilityService.FormIntelligibility(world, lo, hi);
            _intelligibilityCache[key] = score;
            return score;
        }

        private void RefreshIntelligibility(WorldState world,
            Dictionary<int, Dictionary<int, LexiconEntry>> lex)
        {
            if (_dirty.Count > 0)
            {
                var stale = _intelligibilityCache.Keys
                    .Where(k => _dirty.Contains((int)(k >> 32)) || _dirty.Contains((int)(k & 0xFFFFFFFF)))
                    .ToList();
                foreach (var k in stale) _intelligibilityCache.Remove(k);
            }

            // v1.12：聚落级 LinguisticIntegration 由 PoliticsYearService.UpdateSettlements 更新；
            // 此处仅在无政治层（纯语言基线）时按政权官方标准源回填每个聚落的 LinguisticIntegration。
            var byId = world.Settlements.ToDictionary(s => s.Id, s => s);
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active).OrderBy(p => p.Id))
            {
                Settlement standard;
                if (!byId.TryGetValue(polity.OfficialStandardSettlementId, out standard)
                    || standard.Status != SettlementStatus.Active)
                    standard = world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active)
                        .OrderByDescending(s => s.Population).ThenBy(s => s.Id).FirstOrDefault();
                if (standard == null) continue;
                foreach (var s in world.Settlements.Where(s => s.PolityId == polity.Id && s.Status == SettlementStatus.Active).OrderBy(s => s.Id))
                    s.LinguisticIntegration = s.Id == standard.Id ? 1.0 : Math.Max(0, Math.Min(1.0, GetFormIntelligibility(world, standard.Id, s.Id) / 100.0));
            }
        }

        /// <summary>v1.6 4.5.7 迁移词形：从来源地选 1 个与目的地不同、未锁定的词形写入目的地（不记声望）。</summary>
        public bool ApplyMigrationForms(WorldState world, int year, int fromSettlementId,
            int toSettlementId, string cause)
        {
            var lang = _config.Balance.Language;
            Settlement dstSettlement = world.Settlements.FirstOrDefault(x => x.Id == toSettlementId);
            if (dstSettlement == null) return false;
            var locked = new HashSet<int>(world.OrthographyLocks
                .Where(l => l.State == "Active" && l.PolityId == dstSettlement.PolityId)
                .Select(l => l.MeaningId));
            var dstLex = world.Lexicon.Where(e => e.SettlementId == toSettlementId)
                .ToDictionary(e => e.MeaningId, e => e);
            var candidates = new List<KeyValuePair<LexiconEntry, double>>();
            foreach (var se in world.Lexicon.Where(e => e.SettlementId == fromSettlementId)
                .OrderBy(e => e.MeaningId))
            {
                LexiconEntry de;
                if (!dstLex.TryGetValue(se.MeaningId, out de)) continue;
                if (se.CurrentForm == de.CurrentForm) continue;
                if (locked.Contains(se.MeaningId)) continue;
                WorldMeaning meaning = world.Meanings.FirstOrDefault(m => m.Id == se.MeaningId);
                double weight = meaning == null ? 1.0 : meaning.IsCore ? lang.BorrowWeights.Core
                    : meaning.EraUnlocked > 0 ? lang.BorrowWeights.NewConcept : lang.BorrowWeights.Other;
                candidates.Add(new KeyValuePair<LexiconEntry, double>(se, weight));
            }
            if (candidates.Count == 0) return false;
            double total = candidates.Sum(c => c.Value);
            double u = HashRng.Uniform01(world.Seed, year, "POP_MIGFORM_PICK",
                fromSettlementId + ">" + toSettlementId + ":" + cause, toSettlementId, 0) * total;
            LexiconEntry chosen = candidates[candidates.Count - 1].Key;
            foreach (var c in candidates)
            {
                if (u < c.Value) { chosen = c.Key; break; }
                u -= c.Value;
            }
            LexiconEntry dst = dstLex[chosen.MeaningId];
            string oldForm = dst.CurrentForm;
            var oldTokens = new List<string>(dst.FormTokens);
            dst.FormTokens = new List<string>(chosen.FormTokens);
            dst.CurrentForm = chosen.CurrentForm;
            dst.UpdatedYear = year;
            dst.UpdatedCause = cause;
            dst.FormationType = chosen.FormationType;
            dst.ComponentsJson = chosen.ComponentsJson;
            dst.Gloss = chosen.Gloss;
            AddHistory(world, toSettlementId, chosen.MeaningId, year, cause, null, fromSettlementId,
                oldTokens, dst.FormTokens, oldForm, dst.CurrentForm, "迁移带入");
            WorldMeaning cm = world.Meanings.FirstOrDefault(m => m.Id == chosen.MeaningId);
            if (cm != null && cm.IsCore) _dirty.Add(toSettlementId);
            return true;
        }

        // ---------- 公共工具 ----------

        private static Dictionary<int, Dictionary<int, LexiconEntry>> BuildLexiconMap(WorldState world)
        {
            var map = new Dictionary<int, Dictionary<int, LexiconEntry>>();
            foreach (var e in world.Lexicon)
            {
                Dictionary<int, LexiconEntry> inner;
                if (!map.TryGetValue(e.SettlementId, out inner))
                {
                    inner = new Dictionary<int, LexiconEntry>();
                    map[e.SettlementId] = inner;
                }
                inner[e.MeaningId] = e;
            }
            return map;
        }

        private void AddHistory(WorldState world, int settlementId, int meaningId, int year,
            string cause, int? ruleId, int? sourceSettlementId,
            List<string> oldTokens, List<string> newTokens,
            string oldForm, string newForm, string detail)
        {
            world.FormHistory.Add(new FormHistoryEntry
            {
                Id = world.NextHistoryId++,
                SettlementId = settlementId,
                MeaningId = meaningId,
                Year = year,
                Cause = cause,
                RuleId = ruleId,
                SourceSettlementId = sourceSettlementId,
                OldTokens = oldTokens ?? new List<string>(),
                NewTokens = newTokens != null ? new List<string>(newTokens) : new List<string>(),
                OldForm = oldForm,
                NewForm = newForm,
                Detail = detail
            });
        }

        private static void AddEvent(WorldState world, int year, string type, string title,
            int? polityId, int? settlementId)
        {
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = type,
                Title = title,
                Description = title,
                PolityId = polityId,
                SettlementId = settlementId
            });
        }
    }
}