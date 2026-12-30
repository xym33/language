using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using LinguaTide.Engine.Model;
using Newtonsoft.Json;

namespace LinguaTide.Engine.Configuration
{
    /// <summary>
    /// 全部静态规则的只读入口。配置从程序集内嵌 JSON 读取，加载后不随世界状态改变。
    /// </summary>
    public sealed class GameConfig
    {
        public BalanceConfig Balance { get; private set; }
        public IReadOnlyDictionary<TerrainCode, TerrainDef> Terrains { get; private set; }
        public IReadOnlyList<TerrainCode> TerrainOrder { get; private set; }
        public IReadOnlyDictionary<RouteTypeCode, RouteTypeDef> RouteTypes { get; private set; }
        public IReadOnlyList<MeaningDef> Meanings { get; private set; }
        public IReadOnlyList<TraitDef> Traits { get; private set; }
        public IReadOnlyList<SoundRuleDef> SoundRules { get; private set; }
        public IReadOnlyList<ConceptDef> Concepts { get; private set; }
        public IReadOnlyDictionary<DoctrineCode, DoctrineDef> Doctrines { get; private set; }

        private Dictionary<string, RouteTypeDef> _routePairs;

        private GameConfig() { }

        public static GameConfig LoadDefault()
        {
            var terrainsConf = ReadJson<List<TerrainConf>>("terrain.json");
            var routesConf = ReadJson<RoutesFile>("routes.json");
            var meaningsConf = ReadJson<List<MeaningConf>>("meanings.json");
            var traitsConf = ReadJson<List<TraitConf>>("traits.json");
            var balance = ReadJson<BalanceConfig>("balance.json");
            var soundConf = ReadJson<List<SoundRuleConf>>("sound-rules.json");
            var conceptConf = ReadJson<List<ConceptConf>>("concepts.json");
            var doctrineConf = ReadJson<List<DoctrineConf>>("doctrines.json");

            var terrains = new Dictionary<TerrainCode, TerrainDef>();
            var terrainOrder = new List<TerrainCode>();
            foreach (var t in terrainsConf)
            {
                var code = ParseEnum<TerrainCode>(t.Code);
                terrains[code] = new TerrainDef
                {
                    Code = code,
                    Name = t.Name,
                    Lambda = t.Lambda,
                    MinCount = t.MinCount,
                    MaxCount = t.MaxCount,
                    InitialPopBase = t.InitialPopBase,
                    InnovationMul = t.InnovationMul,
                    BorrowMul = t.BorrowMul,
                    DefenseBonus = t.DefenseBonus,
                    StandardMul = t.StandardMul,
                    IdentityDrift = t.IdentityDrift,
                    NameSuffixes = t.NameSuffixes ?? new List<string>()
                };
                terrainOrder.Add(code);
            }
            terrainOrder.Sort();

            var routeTypes = new Dictionary<RouteTypeCode, RouteTypeDef>();
            foreach (var r in routesConf.Types)
            {
                var code = ParseEnum<RouteTypeCode>(r.Code);
                routeTypes[code] = new RouteTypeDef
                {
                    Code = code,
                    Name = r.Name,
                    Passability = r.Passability,
                    IsWater = r.IsWater
                };
            }

            var routePairs = new Dictionary<string, RouteTypeDef>(StringComparer.Ordinal);
            foreach (var p in routesConf.Pairs)
            {
                var a = ParseEnum<TerrainCode>(p.A);
                var b = ParseEnum<TerrainCode>(p.B);
                var routeCode = ParseEnum<RouteTypeCode>(p.Route);
                RouteTypeDef def;
                if (!routeTypes.TryGetValue(routeCode, out def))
                    throw new InvalidOperationException("routes.json 引用了不存在的通路类型: " + p.Route);
                routePairs[PairKey(a, b)] = def;
            }

            var meanings = meaningsConf
                .OrderBy(m => m.Id)
                .Select(m => new MeaningDef
                {
                    Id = m.Id,
                    Code = m.Code,
                    Name = m.Name,
                    Tokens = new List<string>(m.Tokens)
                })
                .ToList();

            var traits = new List<TraitDef>();
            foreach (var t in traitsConf)
            {
                var affinity = new Dictionary<TerrainCode, double>();
                foreach (var kv in t.TerrainAffinity)
                    affinity[ParseEnum<TerrainCode>(kv.Key)] = kv.Value;
                traits.Add(new TraitDef
                {
                    Code = ParseEnum<CultureTraitCode>(t.Code),
                    Name = t.Name,
                    TerrainAffinity = affinity
                });
            }

            var soundRules = soundConf
                .OrderBy(s => s.Id)
                .Select(s => new SoundRuleDef
                {
                    Id = s.Id,
                    Code = s.Code,
                    Name = s.Name,
                    Condition = s.Condition,
                    Operation = s.Operation,
                    Targets = s.Targets ?? new List<string>(),
                    Replacements = s.Replacements ?? new Dictionary<string, string>(),
                    FollowingToken = s.FollowingToken,
                    AppendToken = s.AppendToken,
                    PrependToken = s.PrependToken
                })
                .ToList();

            var concepts = conceptConf
                .OrderBy(c => c.Id)
                .Select(c => new ConceptDef
                {
                    Id = c.Id,
                    Code = c.Code,
                    Name = c.Name,
                    UnlockYear = c.UnlockYear,
                    Era = string.IsNullOrWhiteSpace(c.Era) ? Era.Oral : ParseEnum<Era>(c.Era),
                    RequiresHouse = string.IsNullOrWhiteSpace(c.RequiresHouse)
                        ? (HouseType?)null
                        : ParseEnum<HouseType>(c.RequiresHouse),
                    Terrain = string.IsNullOrWhiteSpace(c.Terrain)
                        ? (TerrainCode?)null
                        : ParseEnum<TerrainCode>(c.Terrain),
                    TerrainChance = c.TerrainChance,
                    Frames = (c.Frames ?? new List<FormationFrameConf>())
                        .Select(f => new FormationFrameDef
                        {
                            Type = f.Type,
                            Roots = f.Roots ?? new List<string>(),
                            Gloss = f.Gloss
                        }).ToList()
                })
                .ToList();

            var doctrines = new Dictionary<DoctrineCode, DoctrineDef>();
            foreach (var d in doctrineConf)
            {
                var code = ParseEnum<DoctrineCode>(d.Code);
                var favorable = new HashSet<TerrainCode>();
                foreach (var t in d.FavorableTerrains ?? new List<string>())
                    favorable.Add(ParseEnum<TerrainCode>(t));
                var unfavorable = new HashSet<TerrainCode>();
                foreach (var t in d.UnfavorableTerrains ?? new List<string>())
                    unfavorable.Add(ParseEnum<TerrainCode>(t));
                var matchTraits = new HashSet<CultureTraitCode>();
                foreach (var t in d.MatchTraits ?? new List<string>())
                    matchTraits.Add(ParseEnum<CultureTraitCode>(t));
                doctrines[code] = new DoctrineDef
                {
                    Code = code,
                    Name = d.Name,
                    FavorableTerrains = favorable,
                    FavorableMultiplier = d.FavorableMultiplier,
                    UnfavorableTerrains = unfavorable,
                    UnfavorableMultiplier = d.UnfavorableMultiplier,
                    StandardSourceFavorable = d.StandardSourceFavorable,
                    FavorableAutonomyLevel = d.FavorableAutonomyLevel,
                    HubPassability = d.HubPassability,
                    MatchTraits = matchTraits
                };
            }

            var cfg = new GameConfig
            {
                Balance = balance,
                Terrains = terrains,
                TerrainOrder = terrainOrder,
                RouteTypes = routeTypes,
                Meanings = meanings,
                Traits = traits,
                SoundRules = soundRules,
                Concepts = concepts,
                Doctrines = doctrines,
                _routePairs = routePairs
            };
            cfg.Validate();
            return cfg;
        }

        public TerrainDef Terrain(TerrainCode code)
        {
            return Terrains[code];
        }

        public RouteTypeDef RouteFor(TerrainCode a, TerrainCode b)
        {
            RouteTypeDef def;
            if (!_routePairs.TryGetValue(PairKey(a, b), out def))
                throw new InvalidOperationException("routes.json 缺少地形组合: " + a + "|" + b);
            return def;
        }

        private void Validate()
        {
            if (Balance == null) throw new InvalidOperationException("balance.json 为空");
            if (Balance.WorldGen == null) throw new InvalidOperationException("balance.worldGen 缺失");
            if (Balance.Initial == null) throw new InvalidOperationException("balance.initial 缺失");
            if (Balance.Language == null) throw new InvalidOperationException("balance.language 缺失");
            if (Balance.School == null) throw new InvalidOperationException("balance.school 缺失");
            if (Balance.School.CapacityEraCaps == null || Balance.School.CapacityEraCaps.Count != 4)
                throw new InvalidOperationException("balance.school.capacityEraCaps 必须包含 4 个时代上限");
            if (Balance.School.MaxSchools < 1)
                throw new InvalidOperationException("balance.school.maxSchools 非法");
            if (Balance.School.HouseBuildYears < 1 || Balance.School.HouseUpgradeYears < 1)
                throw new InvalidOperationException("balance.school.houseBuildYears / houseUpgradeYears 必须 ≥ 1");
            if (Balance.School.SupportIdleHouseCap <= 0 || Balance.School.SupportIdleHouseCap > Balance.School.SupportMax)
                throw new InvalidOperationException("balance.school.supportIdleHouseCap 须在 (0, supportMax] 内");
            if (Balance.Decision == null) throw new InvalidOperationException("balance.decision 缺失");
            if (Balance.AiSchool == null) throw new InvalidOperationException("balance.aiSchool 缺失");
            if (Balance.Politics == null) throw new InvalidOperationException("balance.politics 缺失");
            if (Balance.Politics.PolicyTermYears < 1)
                throw new InvalidOperationException("balance.politics.policyTermYears 非法（国策任期至少 1 年）");
            if (Balance.Politics.PolicySwitchCooldownYears < 0)
                throw new InvalidOperationException("balance.politics.policySwitchCooldownYears 非法");
            if (Balance.Politics.PolicyRearmMilitaryMul <= 0)
                throw new InvalidOperationException("balance.politics.policyRearmMilitaryMul 非法");
            if (Balance.Decision.OpenWeights == null || Balance.Decision.OpenWeights.Count == 0
                || Balance.Decision.MidWeights == null || Balance.Decision.MidWeights.Count == 0
                || Balance.Decision.HighWeights == null || Balance.Decision.HighWeights.Count == 0)
                throw new InvalidOperationException("balance.decision 权重缺失");
            if (Balance.AiSchool.CheckYears == null || Balance.AiSchool.CheckYears.Count == 0
                || Balance.AiSchool.MainWindowInterval < 1)
                throw new InvalidOperationException("balance.aiSchool 配置非法");
            if (Doctrines == null || Doctrines.Count != 3)
                throw new InvalidOperationException("doctrines.json 必须包含同文/保育/通译三种主张");
            if (!Doctrines.ContainsKey(DoctrineCode.TongWen)
                || !Doctrines.ContainsKey(DoctrineCode.BaoYu)
                || !Doctrines.ContainsKey(DoctrineCode.TongYi))
                throw new InvalidOperationException("doctrines.json 缺少主张");
            if (TerrainOrder.Count != 6) throw new InvalidOperationException("terrain.json 必须包含 6 种地形");
            if (Meanings.Count != 20) throw new InvalidOperationException("meanings.json 必须包含 20 个核心词");
            foreach (var m in Meanings)
            {
                if (!Language.LanguageMath.IsValidTokens(m.Tokens, Balance.Language.MinTokens, Balance.Language.WordMaxTokens))
                    throw new InvalidOperationException("核心词 " + m.Code + " 的祖形含非法音素或长度不符: " + string.Join("", m.Tokens));
            }
            if (Traits.Count != 4) throw new InvalidOperationException("traits.json 必须包含 4 个特征");
            if (Balance.Culture == null || Balance.Culture.Names.Count < 4)
                throw new InvalidOperationException("balance.culture.names 至少需要 4 个文化圈名称");
            if (Balance.SettlementPrefixes == null || Balance.SettlementPrefixes.Count < 24)
                throw new InvalidOperationException("balance.settlementPrefixes 至少需要 24 个前缀");
            if (SoundRules == null || SoundRules.Count != 10)
                throw new InvalidOperationException("sound-rules.json 必须包含 10 条音变规则");
            if (Concepts == null || Concepts.Count == 0)
                throw new InvalidOperationException("concepts.json 至少需要 1 个新概念");
            if (SoundRules.Select(r => r.Id).Distinct().Count() != SoundRules.Count)
                throw new InvalidOperationException("sound-rules.json 规则 ID 重复");
            var allowedConditions = new HashSet<string>(StringComparer.Ordinal)
            { "WordInitial", "Intervocalic", "BeforeToken", "WordFinalVowel", "WordFinal", "WordInitialVowel" };
            foreach (var r in SoundRules)
            {
                if (!allowedConditions.Contains(r.Condition))
                    throw new InvalidOperationException("未知的音变条件类型: " + r.Condition);
                if (r.Operation != "Replace" && r.Operation != "Delete" && r.Operation != "Append" && r.Operation != "Prepend")
                    throw new InvalidOperationException("未知的音变操作类型: " + r.Operation);
            }
            foreach (var kv in _routePairs)
            {
                if (kv.Value == null) throw new InvalidOperationException("通路组合 ' + kv.Key + ' 未解析");
            }
        }

        private static string PairKey(TerrainCode a, TerrainCode b)
        {
            // 配置中的组合是无序对；用固定顺序保证不同调用写法得到同一 key。
            return (int)a <= (int)b ? a + "|" + b : b + "|" + a;
        }

        private static TEnum ParseEnum<TEnum>(string text) where TEnum : struct
        {
            return (TEnum)Enum.Parse(typeof(TEnum), text, false);
        }

        private static T ReadJson<T>(string fileName)
        {
            var asm = typeof(GameConfig).Assembly;
            var suffix = "." + fileName;
            var name = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.Ordinal));
            if (name == null)
                throw new InvalidOperationException("找不到内嵌配置: " + fileName);
            using (var stream = asm.GetManifestResourceStream(name))
            using (var reader = new StreamReader(stream))
            {
                var json = reader.ReadToEnd();
                var value = JsonConvert.DeserializeObject<T>(json);
                if (value == null) throw new InvalidOperationException("配置为空: " + fileName);
                return value;
            }
        }
    }
}
