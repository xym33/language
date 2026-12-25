using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Random;
using Newtonsoft.Json;

namespace LinguaTide.Engine.Language
{
    /// <summary>一次构词的结果：词形 token、方式、词根组成与释义。</summary>
    public sealed class FormationResult
    {
        public List<string> Tokens { get; set; }
        public string FormationType { get; set; }
        public string ComponentsJson { get; set; }
        public string Gloss { get; set; }
    }

    /// <summary>
    /// 5.8 组词：新概念出现时按构词框架与权重生成候选。
    /// 只使用目标聚落当前本地词根词形；一步构词；不允许自由拼写。
    /// </summary>
    public static class WordFormationService
    {
        private const string Stage = "LANG_FORMATION";
        private const int MaxAttempts = 24;

        /// <summary>为一个聚落的一个新概念生成 2 个不同候选（不写入世界）。</summary>
        public static List<FormationResult> GenerateCandidates(WorldState world, GameConfig config,
            Settlement settlement, ConceptDef concept, string seed, int year)
        {
            var lex = world.Lexicon
                .Where(e => e.SettlementId == settlement.Id)
                .ToDictionary(e => e.MeaningId, e => e);
            var meaningsByCode = world.Meanings.ToDictionary(m => m.Code, m => m, StringComparer.Ordinal);
            var results = new List<FormationResult>();

            for (int c = 0; c < 2; c++)
            {
                var rng = new RandStream(seed, Stage, "cand:" + concept.Id + ":" + c, settlement.Id, year);
                FormationResult result = null;
                for (int attempt = 0; attempt < MaxAttempts && result == null; attempt++)
                {
                    string type = PickType(config, concept, rng);
                    var candidate = TryBuild(world, config, settlement, concept, type, lex, meaningsByCode, rng);
                    if (candidate == null) continue;
                    if (!LanguageMath.IsValidTokens(candidate.Tokens,
                        config.Balance.Language.MinTokens, config.Balance.Language.WordMaxTokens)) continue;
                    string form = LanguageMath.Join(candidate.Tokens);
                    // 与同聚落同词义现有词形、以及已生成候选不重复。
                    LexiconEntry existing;
                    if (lex.TryGetValue(concept.Id, out existing) && existing.CurrentForm == form) continue;
                    if (results.Any(r => LanguageMath.Join(r.Tokens) == form)) continue;
                    result = candidate;
                }
                if (result == null)
                {
                    // 兜底：拟声新造（仍受本地音库与合法性约束）。
                    for (int attempt = 0; attempt < MaxAttempts && result == null; attempt++)
                    {
                        var neo = BuildNeo(world, settlement, lex, rng);
                        if (neo == null) continue;
                        string form = LanguageMath.Join(neo.Tokens);
                        if (results.Any(r => LanguageMath.Join(r.Tokens) == form)) continue;
                        result = neo;
                    }
                }
                if (result == null)
                    throw new InvalidOperationException(
                        string.Format("聚落 {0} 概念 {1} 无法生成合法候选", settlement.Id, concept.Code));
                results.Add(result);
            }
            return results;
        }

        private static string PickType(GameConfig config, ConceptDef concept, RandStream rng)
        {
            var w = config.Balance.Language.FormationWeights;
            var frameTypes = new HashSet<string>(concept.Frames.Select(f => f.Type), StringComparer.Ordinal);
            var options = new List<KeyValuePair<string, double>>();
            if (frameTypes.Contains("Compound")) options.Add(new KeyValuePair<string, double>("Compound", w.Compound));
            if (frameTypes.Contains("Extend")) options.Add(new KeyValuePair<string, double>("Extend", w.Extend));
            if (frameTypes.Contains("Blend")) options.Add(new KeyValuePair<string, double>("Blend", w.Blend));
            options.Add(new KeyValuePair<string, double>("Neo", w.Neo));
            double total = options.Sum(o => o.Value);
            if (total <= 0) return "Neo";
            double u = rng.Next() * total;
            foreach (var o in options)
            {
                if (u < o.Value) return o.Key;
                u -= o.Value;
            }
            return options[options.Count - 1].Key;
        }

        private static FormationResult TryBuild(WorldState world, GameConfig config, Settlement settlement,
            ConceptDef concept, string type, Dictionary<int, LexiconEntry> lex,
            Dictionary<string, WorldMeaning> meaningsByCode, RandStream rng)
        {
            if (type == "Neo") return BuildNeo(world, settlement, lex, rng);

            var frames = concept.Frames.Where(f => f.Type == type).ToList();
            if (frames.Count == 0) return null;
            var frame = frames[rng.NextInt(frames.Count)];
            var rootTokens = new List<List<string>>();
            foreach (var rootCode in frame.Roots)
            {
                WorldMeaning meaning;
                if (!meaningsByCode.TryGetValue(rootCode, out meaning)) return null;
                LexiconEntry entry;
                if (!lex.TryGetValue(meaning.Id, out entry)) return null;
                rootTokens.Add(entry.FormTokens);
            }

            List<string> tokens;
            switch (type)
            {
                case "Compound":
                    if (rootTokens.Count != 2) return null;
                    tokens = rootTokens[0].Concat(rootTokens[1]).ToList();
                    break;
                case "Extend":
                    if (rootTokens.Count != 1) return null;
                    tokens = new List<string>(rootTokens[0]);
                    break;
                case "Blend":
                    if (rootTokens.Count != 2) return null;
                    tokens = new List<string> { rootTokens[0][0], rootTokens[1][rootTokens[1].Count - 1] };
                    break;
                default:
                    return null;
            }

            return new FormationResult
            {
                Tokens = tokens,
                FormationType = type,
                ComponentsJson = JsonConvert.SerializeObject(new { type = type, roots = frame.Roots }),
                Gloss = frame.Gloss
            };
        }

        /// <summary>拟声/新造：用本聚落当前词库的音素频率生成 2–3 个 token，必须含元音。</summary>
        private static FormationResult BuildNeo(WorldState world, Settlement settlement,
            Dictionary<int, LexiconEntry> lex, RandStream rng)
        {
            var consonants = new Dictionary<string, int>(StringComparer.Ordinal);
            var vowels = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in lex.Values)
            {
                foreach (var t in entry.FormTokens)
                {
                    if (LanguageMath.IsVowel(t)) AddCount(vowels, t);
                    else if (LanguageMath.Consonants.Contains(t)) AddCount(consonants, t);
                }
            }
            if (vowels.Count == 0) return null;
            if (consonants.Count == 0) consonants["h"] = 1;

            // 音节模板：保证至少一个元音，且只产生常见 CV/VC/CVC/CVV 结构。
            string[] patterns = { "CV", "VC", "CVC", "CVV" };
            string pattern = patterns[rng.NextInt(patterns.Length)];
            var tokens = new List<string>();
            foreach (var slot in pattern)
            {
                var pool = slot == 'V' ? vowels : consonants;
                tokens.Add(PickWeighted(pool, rng));
            }
            if (!LanguageMath.IsValidTokens(tokens, 1, 6)) return null;
            return new FormationResult
            {
                Tokens = tokens,
                FormationType = "Neo",
                ComponentsJson = JsonConvert.SerializeObject(new { type = "Neo" }),
                Gloss = "拟声新造"
            };
        }

        private static void AddCount(Dictionary<string, int> counts, string token)
        {
            int v;
            counts[token] = counts.TryGetValue(token, out v) ? v + 1 : 1;
        }

        private static string PickWeighted(Dictionary<string, int> pool, RandStream rng)
        {
            int total = pool.Values.Sum();
            int u = rng.NextInt(total);
            foreach (var kv in pool.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (u < kv.Value) return kv.Key;
                u -= kv.Value;
            }
            return pool.Keys.OrderBy(k => k, StringComparer.Ordinal).Last();
        }
    }
}