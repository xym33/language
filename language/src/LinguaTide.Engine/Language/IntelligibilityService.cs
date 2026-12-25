using System;
using System.Linq;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Language
{
    /// <summary>5.7 互通度：音素 token 级归一化 Levenshtein；只统计 20 个核心词。</summary>
    public static class IntelligibilityService
    {
        public static double FormSimilarity(string[] a, string[] b)
        {
            if (a == null) a = new string[0];
            if (b == null) b = new string[0];
            int maxLen = Math.Max(a.Length, b.Length);
            if (maxLen == 0) return 1.0;
            int distance = Levenshtein(a, b);
            return 1.0 - (double)distance / maxLen;
        }

        public static int Levenshtein(string[] a, string[] b)
        {
            int n = a.Length, m = b.Length;
            var dp = new int[n + 1, m + 1];
            for (int i = 0; i <= n; i++) dp[i, 0] = i;
            for (int j = 0; j <= m; j++) dp[0, j] = j;
            for (int i = 1; i <= n; i++)
            {
                for (int j = 1; j <= m; j++)
                {
                    int cost = string.Equals(a[i - 1], b[j - 1], StringComparison.Ordinal) ? 0 : 1;
                    dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + cost);
                }
            }
            return dp[n, m];
        }

        public static int FormIntelligibility(WorldState world, int settlementA, int settlementB,
            Func<int, int, string[]> getTokens)
        {
            if (settlementA == settlementB) return 100;
            double sum = 0.0;
            int count = 0;
            foreach (var meaning in world.Meanings.Where(m => m.IsCore).OrderBy(m => m.Id))
            {
                var ta = getTokens(settlementA, meaning.Id);
                var tb = getTokens(settlementB, meaning.Id);
                if (ta == null || tb == null) continue;
                sum += FormSimilarity(ta, tb);
                count++;
            }
            if (count == 0) return 100;
            int score = (int)Math.Round(100.0 * sum / count, MidpointRounding.AwayFromZero);
            return Math.Max(0, Math.Min(100, score));
        }

        public static int FormIntelligibility(WorldState world, int settlementA, int settlementB)
        {
            return FormIntelligibility(world, settlementA, settlementB, (sid, mid) =>
            {
                var e = world.Lexicon.FirstOrDefault(x => x.SettlementId == sid && x.MeaningId == mid);
                return e != null ? e.FormTokens.ToArray() : null;
            });
        }
    }
}
