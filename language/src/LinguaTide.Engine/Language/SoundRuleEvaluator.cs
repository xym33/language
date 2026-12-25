using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;

namespace LinguaTide.Engine.Language
{
    /// <summary>
    /// 按配置求值一条条件音变规则。只返回“匹配且确实改变词形、结果合法”的新 token 序列。
    /// 规则引擎不依赖具体规则名，新增规则只需改 sound-rules.json。
    /// </summary>
    public static class SoundRuleEvaluator
    {
        public static bool TryApply(SoundRuleDef rule, IReadOnlyList<string> input,
            int minTokens, int maxTokens, out List<string> output)
        {
            output = null;
            if (rule == null || input == null || input.Count == 0) return false;
            var tokens = new List<string>(input);

            switch (rule.Condition)
            {
                case "WordInitial":
                    if (!ApplyInitial(tokens, rule)) return false;
                    break;
                case "WordInitialVowel":
                    if (!LanguageMath.IsVowel(tokens[0])) return false;
                    if (rule.Operation != "Prepend" || string.IsNullOrEmpty(rule.PrependToken)) return false;
                    tokens.Insert(0, rule.PrependToken);
                    break;
                case "WordFinalVowel":
                    if (!ApplyFinal(tokens, rule, true)) return false;
                    break;
                case "WordFinal":
                    if (!ApplyFinal(tokens, rule, false)) return false;
                    break;
                case "Intervocalic":
                    if (!ApplyIntervocalic(tokens, rule)) return false;
                    break;
                case "BeforeToken":
                    if (!ApplyBefore(tokens, rule)) return false;
                    break;
                default:
                    return false;
            }

            if (!LanguageMath.IsValidTokens(tokens, minTokens, maxTokens)) return false;
            if (tokens.Count == input.Count)
            {
                bool same = true;
                for (int i = 0; i < tokens.Count; i++)
                    if (!string.Equals(tokens[i], input[i], StringComparison.Ordinal)) { same = false; break; }
                if (same) return false;
            }
            output = tokens;
            return true;
        }

        private static bool ApplyInitial(List<string> tokens, SoundRuleDef rule)
        {
            if (!rule.Targets.Contains(tokens[0])) return false;
            if (rule.Operation == "Delete")
            {
                tokens.RemoveAt(0);
                return true;
            }
            if (rule.Operation == "Replace" && rule.Replacements != null && rule.Replacements.ContainsKey(tokens[0]))
            {
                tokens[0] = rule.Replacements[tokens[0]];
                return true;
            }
            return false;
        }

        private static bool ApplyFinal(List<string> tokens, SoundRuleDef rule, bool requireVowel)
        {
            string last = tokens[tokens.Count - 1];
            if (requireVowel && !LanguageMath.IsVowel(last)) return false;
            if (rule.Targets != null && rule.Targets.Count > 0 && !rule.Targets.Contains(last)) return false;
            switch (rule.Operation)
            {
                case "Delete":
                    tokens.RemoveAt(tokens.Count - 1);
                    return true;
                case "Append":
                    if (string.IsNullOrEmpty(rule.AppendToken)) return false;
                    tokens.Add(rule.AppendToken);
                    return true;
                case "Replace":
                    if (rule.Replacements != null && rule.Replacements.ContainsKey(last))
                    {
                        tokens[tokens.Count - 1] = rule.Replacements[last];
                        return true;
                    }
                    return false;
                default:
                    return false;
            }
        }

        private static bool ApplyIntervocalic(List<string> tokens, SoundRuleDef rule)
        {
            var positions = new List<int>();
            for (int i = 1; i < tokens.Count - 1; i++)
            {
                if (rule.Targets.Contains(tokens[i])
                    && LanguageMath.IsVowel(tokens[i - 1])
                    && LanguageMath.IsVowel(tokens[i + 1]))
                    positions.Add(i);
            }
            if (positions.Count == 0) return false;
            bool changed = false;
            if (rule.Operation == "Replace" && rule.Replacements != null)
            {
                foreach (var i in positions)
                {
                    string repl;
                    if (rule.Replacements.TryGetValue(tokens[i], out repl))
                    {
                        tokens[i] = repl;
                        changed = true;
                    }
                }
            }
            else if (rule.Operation == "Delete")
            {
                for (int p = positions.Count - 1; p >= 0; p--)
                    tokens.RemoveAt(positions[p]);
                changed = true;
            }
            return changed;
        }

        private static bool ApplyBefore(List<string> tokens, SoundRuleDef rule)
        {
            if (string.IsNullOrEmpty(rule.FollowingToken)) return false;
            var positions = new List<int>();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (!rule.Targets.Contains(tokens[i])) continue;
                bool match = false;
                if (i + 1 < tokens.Count && tokens[i + 1] == rule.FollowingToken) match = true;
                // 兼容汉语拼音式复韵母：sui 中的 s 位于 i 前（中间带 u 滑音），与规则表示例 *sui → *shui 一致。
                if (!match && rule.FollowingToken == "i" && i + 2 < tokens.Count
                    && tokens[i + 1] == "u" && tokens[i + 2] == "i") match = true;
                if (match) positions.Add(i);
            }
            if (positions.Count == 0) return false;
            if (rule.Operation == "Replace" && rule.Replacements != null)
            {
                bool changed = false;
                foreach (var i in positions)
                {
                    string repl;
                    if (rule.Replacements.TryGetValue(tokens[i], out repl))
                    {
                        tokens[i] = repl;
                        changed = true;
                    }
                }
                return changed;
            }
            return false;
        }
    }
}
