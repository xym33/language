using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Language
{
    /// <summary>音素、词形合法性与有效交流强度的公共计算。</summary>
    public static class LanguageMath
    {
        public static readonly HashSet<string> Vowels = new HashSet<string>(StringComparer.Ordinal)
        { "a", "e", "i", "o", "u" };

        public static readonly HashSet<string> Consonants = new HashSet<string>(StringComparer.Ordinal)
        { "p", "b", "t", "d", "k", "g", "f", "s", "h", "m", "n", "l", "sh" };

        public static readonly HashSet<string> AllowedPhonemes = new HashSet<string>(
            Vowels.Concat(Consonants), StringComparer.Ordinal);

        public static bool IsVowel(string token)
        {
            return token != null && Vowels.Contains(token);
        }

        public static bool IsValidTokens(IReadOnlyList<string> tokens, int minTokens, int maxTokens)
        {
            if (tokens == null) return false;
            if (tokens.Count < minTokens || tokens.Count > maxTokens) return false;
            bool hasVowel = false;
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (t == null || !AllowedPhonemes.Contains(t)) return false;
                if (Vowels.Contains(t)) hasVowel = true;
            }
            return hasVowel;
        }

        public static string Join(IReadOnlyList<string> tokens)
        {
            if (tokens == null || tokens.Count == 0) return string.Empty;
            return string.Concat(tokens);
        }

        public static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        public static int ClampInt(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        /// <summary>5.6 C_eff = clamp(T + 基建 + 通商 + 迁徙 − 摩擦, 0, 1) × 政治系数。</summary>
        public static double CEff(WorldState world, Route route, LanguageModifiers modifiers)
        {
            double raw = route.Passability + route.InfraBonus - route.Tension;
            raw = Clamp(raw, 0.0, 1.0);
            return raw * modifiers.PoliticalCoefficientFor(world, route);
        }

        public static double DefaultPoliticalCoefficient(WorldState world, Route route)
        {
            var from = world.Settlements.First(s => s.Id == route.FromSettlementId);
            var to = world.Settlements.First(s => s.Id == route.ToSettlementId);
            // P2/A0 无战争/封锁/条约：同政权（同省或跨省）1.0，异政权和平 0.6。
            return from.PolityId == to.PolityId ? 1.0 : 0.60;
        }
    }
}
