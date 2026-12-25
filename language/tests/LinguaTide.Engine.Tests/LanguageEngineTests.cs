using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using Newtonsoft.Json;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class LanguageEngineTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static string Canonical(WorldState world)
        {
            return JsonConvert.SerializeObject(world, Formatting.None);
        }

        // ---------- 音变规则求值器 ----------

        [Fact]
        public void SoundRule_Palatalization_SuiToShui()
        {
            var rule = Engine.Config.SoundRules.First(r => r.Code == "PalatalizationS");
            List<string> output;
            bool ok = SoundRuleEvaluator.TryApply(rule, new List<string> { "s", "u", "i" }, 1, 6, out output);
            Assert.True(ok);
            Assert.Equal(new[] { "sh", "u", "i" }, output);
        }

        [Fact]
        public void SoundRule_InitialVoicing_KaToGa()
        {
            var rule = Engine.Config.SoundRules.First(r => r.Code == "InitialVoicing");
            List<string> output;
            Assert.True(SoundRuleEvaluator.TryApply(rule, new List<string> { "k", "a" }, 1, 6, out output));
            Assert.Equal(new[] { "g", "a" }, output);
        }

        [Fact]
        public void SoundRule_FinalVowelDeletion_KeepsVowel()
        {
            var rule = Engine.Config.SoundRules.First(r => r.Code == "FinalVowelDeletion");
            List<string> output;
            // sui -> su（仍含元音 u）
            Assert.True(SoundRuleEvaluator.TryApply(rule, new List<string> { "s", "u", "i" }, 1, 6, out output));
            Assert.Equal(new[] { "s", "u" }, output);
            // 单词素元音词删后无元音 -> 拒绝
            Assert.False(SoundRuleEvaluator.TryApply(rule, new List<string> { "a" }, 1, 6, out output));
        }

        [Fact]
        public void SoundRule_NoMatch_ReturnsFalse()
        {
            var rule = Engine.Config.SoundRules.First(r => r.Code == "InitialVoicing");
            List<string> output;
            // 词首是 m，不在 p/t/k 内
            Assert.False(SoundRuleEvaluator.TryApply(rule, new List<string> { "m", "u" }, 1, 6, out output));
        }

        // ---------- 确定性与推进 ----------

        [Fact]
        public void SameSeed_SameAdvances_IdenticalWorld()
        {
            var a = Engine.NewWorld("lang-det-001");
            var b = Engine.NewWorld("lang-det-001");
            Engine.AdvanceYears(a, 120);
            Engine.AdvanceYears(b, 120);
            Assert.Equal(Canonical(a), Canonical(b));
        }

        [Fact]
        public void DifferentSeed_DifferentLexicon()
        {
            var a = Engine.NewWorld("lang-div-001");
            var b = Engine.NewWorld("lang-div-002");
            Engine.AdvanceYears(a, 150);
            Engine.AdvanceYears(b, 150);
            Assert.NotEqual(Canonical(a), Canonical(b));
        }

        [Fact]
        public void SplitAdvance_EqualsContinuousAdvance()
        {
            var a = Engine.NewWorld("lang-split-001");
            var b = Engine.NewWorld("lang-split-001");
            Engine.AdvanceYears(a, 200);
            Engine.AdvanceYears(b, 90);
            Engine.AdvanceYears(b, 110);
            Assert.Equal(Canonical(a), Canonical(b));
        }

        // ---------- 新概念与组词 ----------

        [Fact]
        public void Concepts_UnlockAtYear60_WithTwoCandidates()
        {
            var world = Engine.NewWorld("lang-concept-001");
            Engine.AdvanceYears(world, 60);
            Assert.Equal(Era.Script, world.Era);
            var scriptConcepts = world.Meanings.Where(m => !m.IsCore && m.EraUnlocked == (int)Era.Script).ToList();
            Assert.Equal(3, scriptConcepts.Count);
            foreach (var s in world.Settlements)
            {
                foreach (var c in scriptConcepts)
                {
                    var candidates = world.WordCandidates
                        .Where(w => w.SettlementId == s.Id && w.MeaningId == c.Id).ToList();
                    Assert.Equal(2, candidates.Count);
                    Assert.NotEqual(candidates[0].Form, candidates[1].Form);
                    Assert.Single(candidates, w => w.IsDefault);
                    var entry = world.Lexicon.First(e => e.SettlementId == s.Id && e.MeaningId == c.Id);
                    Assert.True(LanguageMath.IsValidTokens(entry.FormTokens, 1, 6));
                    Assert.False(string.IsNullOrEmpty(entry.FormationType));
                }
            }
        }

        [Fact]
        public void Formation_UsesLocalRootForms()
        {
            // 复合词 "字" 的框架之一是 stone+small；验证候选词形等于当地石+小的当前 token 拼接。
            var world = Engine.NewWorld("lang-formation-001");
            Engine.AdvanceYears(world, 60);
            var script = world.Meanings.First(m => m.Code == "script");
            var stone = world.Meanings.First(m => m.Code == "stone");
            var small = world.Meanings.First(m => m.Code == "small");
            bool anyCompoundMatch = false;
            foreach (var s in world.Settlements)
            {
                var stoneForm = world.Lexicon.First(e => e.SettlementId == s.Id && e.MeaningId == stone.Id).FormTokens;
                var smallForm = world.Lexicon.First(e => e.SettlementId == s.Id && e.MeaningId == small.Id).FormTokens;
                var expected = string.Concat(stoneForm.Concat(smallForm));
                var candidates = world.WordCandidates.Where(w => w.SettlementId == s.Id && w.MeaningId == script.Id);
                if (candidates.Any(c => c.FormationType == "Compound" && c.Form == expected))
                    anyCompoundMatch = true;
            }
            Assert.True(anyCompoundMatch, "应至少有一个聚落的复合候选使用本地词根当前词形");
        }

        // ---------- 可追溯性与不变量 ----------

        [Fact]
        public void AllFormChanges_AreTraceable_AndValid()
        {
            var world = Engine.NewWorld("lang-trace-001");
            Engine.AdvanceYears(world, 220);
            foreach (var e in world.Lexicon)
            {
                Assert.True(LanguageMath.IsValidTokens(e.FormTokens, 1, 6),
                    "非法词形 " + e.CurrentForm);
                Assert.Equal(LanguageMath.Join(e.FormTokens), e.CurrentForm);
                if (e.UpdatedCause != "PROTO")
                {
                    Assert.Contains(world.FormHistory,
                        h => h.SettlementId == e.SettlementId && h.MeaningId == e.MeaningId);
                }
            }
            foreach (var s in world.Settlements)
            {
                Assert.InRange(s.Prestige, 0.5, 1.5);
                foreach (var r in s.Rules)
                {
                    Assert.True(r.AppliedCount <= r.MaxChanged);
                    Assert.Equal(r.AppliedMeaningIds.Count, r.AppliedCount);
                    Assert.All(r.AppliedMeaningIds, id => Assert.Contains(id, r.EligibleMeaningIds));
                }
            }
        }

        [Fact]
        public void Rules_SettleWithPermanentExceptions()
        {
            var world = Engine.NewWorld("lang-settle-001");
            Engine.AdvanceYears(world, 300);
            var settled = world.Settlements.SelectMany(s => s.Rules).Where(r => r.State == RuleState.Settled).ToList();
            Assert.NotEmpty(settled);
            foreach (var r in settled)
            {
                Assert.Equal(r.MaxChanged, r.AppliedCount);
                var expected = r.EligibleMeaningIds.Where(id => !r.AppliedMeaningIds.Contains(id)).OrderBy(id => id);
                Assert.Equal(expected, r.ExceptionMeaningIds);
            }
        }

        [Fact]
        public void Borrowing_OccursAndFeedsPrestige()
        {
            var world = Engine.NewWorld("lang-borrow-001");
            Engine.AdvanceYears(world, 250);
            Assert.Contains(world.FormHistory, h => h.Cause == "BORROW");
            Assert.NotEmpty(world.BorrowPairCounts);
            Assert.All(world.Settlements, s => Assert.InRange(s.Prestige, 0.5, 1.5));
        }

        // ---------- 锁定与复兴（通过修正注入） ----------

        [Fact]
        public void LockedWord_ResistsSoundChange()
        {
            var world = Engine.NewWorld("lang-lock-001");
            var target = world.Settlements.OrderBy(s => s.Id).First();
            var fire = world.Meanings.First(m => m.Code == "fire");
            var before = world.Lexicon.First(e => e.SettlementId == target.Id && e.MeaningId == fire.Id).CurrentForm;
            var mods = new LanguageModifiers();
            mods.IsLocked = (sid, mid) => sid == target.Id && mid == fire.Id;
            // 强制该聚落获得词首浊化并给足扩散时间
            var lang = Engine.CreateLanguageEngine();
            var rule = Engine.Config.SoundRules.First(r => r.Code == "InitialVoicing");
            var grouped = world.Lexicon.GroupBy(e => e.SettlementId)
                .ToDictionary(g => g.Key, g => g.ToDictionary(e => e.MeaningId, e => e));
            lang.AcquireRule(world, target, rule, "INNOVATION", null, 1, grouped, mods);
            for (int y = 0; y < 60; y++) lang.AdvanceYear(world, mods);
            var after = world.Lexicon.First(e => e.SettlementId == target.Id && e.MeaningId == fire.Id).CurrentForm;
            Assert.Equal(before, after);
        }

        [Fact]
        public void Revival_TriggersUnderStandardizationPressure()
        {
            var world = Engine.NewWorld("lang-revival-001");
            Engine.AdvanceYears(world, 80); // 先产生一些历史词形
            // 选一个确有可恢复历史词形的聚落，保证触发条件可达。
            var target = world.Settlements
                .Where(s => world.FormHistory.Any(h => h.SettlementId == s.Id && h.OldTokens.Count > 0))
                .OrderByDescending(s => world.FormHistory.Count(h => h.SettlementId == s.Id))
                .First();
            target.LanguageIdentity = 20; // 低于 25
            var mods = new LanguageModifiers();
            mods.StandardizationSettlements.Add(target.Id);
            var lang = Engine.CreateLanguageEngine();
            lang.AdvanceYear(world, mods);
            Assert.Equal(50, target.LanguageIdentity);
            Assert.NotNull(target.LastRevivalYear);
            Assert.Contains(world.Events, e => e.EventType == "REVIVAL" && e.SettlementId == target.Id);
            Assert.Contains(world.FormHistory, h => h.Cause == "REVIVAL" && h.SettlementId == target.Id);
        }

        [Fact]
        public void Revival_RequiresStandardizationPresence()
        {
            var world = Engine.NewWorld("lang-revival-002");
            Engine.AdvanceYears(world, 80);
            var target = world.Settlements.OrderBy(s => s.Id).First();
            target.LanguageIdentity = 20;
            var mods = new LanguageModifiers(); // 无标准化行动
            var lang = Engine.CreateLanguageEngine();
            lang.AdvanceYear(world, mods);
            Assert.Null(target.LastRevivalYear);
            Assert.DoesNotContain(world.Events, e => e.EventType == "REVIVAL");
        }
    }
}