using System.Collections.Generic;
using LinguaTide.Engine.Model;
using Newtonsoft.Json;

namespace LinguaTide.Engine.Configuration
{
    public sealed class BorrowWeightsConf
    {
        [JsonProperty("core")] public double Core { get; set; }
        [JsonProperty("newConcept")] public double NewConcept { get; set; }
        [JsonProperty("other")] public double Other { get; set; }
    }

    public sealed class FormationWeightsConf
    {
        [JsonProperty("Compound")] public double Compound { get; set; }
        [JsonProperty("Extend")] public double Extend { get; set; }
        [JsonProperty("Blend")] public double Blend { get; set; }
        [JsonProperty("Neo")] public double Neo { get; set; }
    }

    public sealed class LanguageConf
    {
        [JsonProperty("newRuleChance")] public double NewRuleChance { get; set; }
        [JsonProperty("vocabularyDiffusionRate")] public double VocabularyDiffusionRate { get; set; }
        [JsonProperty("ruleCoverage")] public double RuleCoverage { get; set; }
        [JsonProperty("ruleSpreadChance")] public double RuleSpreadChance { get; set; }
        [JsonProperty("borrowChance")] public double BorrowChance { get; set; }
        [JsonProperty("wordMaxTokens")] public int WordMaxTokens { get; set; }
        [JsonProperty("minTokens")] public int MinTokens { get; set; }
        [JsonProperty("borrowWeights")] public BorrowWeightsConf BorrowWeights { get; set; }
        [JsonProperty("formationWeights")] public FormationWeightsConf FormationWeights { get; set; }
        [JsonProperty("revivalCooldownYears")] public int RevivalCooldownYears { get; set; }
        [JsonProperty("revivalReboundYears")] public int RevivalReboundYears { get; set; }
        [JsonProperty("revivalIdentityReset")] public int RevivalIdentityReset { get; set; }
        [JsonProperty("prestigeBase")] public double PrestigeBase { get; set; }
        [JsonProperty("prestigeMin")] public double PrestigeMin { get; set; }
        [JsonProperty("prestigeMax")] public double PrestigeMax { get; set; }
        [JsonProperty("prestigeDecay")] public double PrestigeDecay { get; set; }
    }

    public sealed class SoundRuleConf
    {
        [JsonProperty("id")] public int Id { get; set; }
        [JsonProperty("code")] public string Code { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("condition")] public string Condition { get; set; }
        [JsonProperty("operation")] public string Operation { get; set; }
        [JsonProperty("targets")] public List<string> Targets { get; set; }
        [JsonProperty("replacements")] public Dictionary<string, string> Replacements { get; set; }
        [JsonProperty("followingToken")] public string FollowingToken { get; set; }
        [JsonProperty("appendToken")] public string AppendToken { get; set; }
        [JsonProperty("prependToken")] public string PrependToken { get; set; }
    }

    public sealed class SoundRuleDef
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Condition { get; set; }
        public string Operation { get; set; }
        public List<string> Targets { get; set; } = new List<string>();
        public Dictionary<string, string> Replacements { get; set; } = new Dictionary<string, string>();
        public string FollowingToken { get; set; }
        public string AppendToken { get; set; }
        public string PrependToken { get; set; }
    }

    public sealed class FormationFrameConf
    {
        [JsonProperty("type")] public string Type { get; set; }
        [JsonProperty("roots")] public List<string> Roots { get; set; }
        [JsonProperty("gloss")] public string Gloss { get; set; }
    }

    public sealed class ConceptConf
    {
        [JsonProperty("id")] public int Id { get; set; }
        [JsonProperty("code")] public string Code { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("unlockYear")] public int UnlockYear { get; set; }
        /// <summary>所属时代（Script / Print / Broadcast），概念解锁记为该时代。</summary>
        [JsonProperty("era")] public string Era { get; set; }
        /// <summary>解锁条件：该聚落须有对应院舍（Academy / Printshop / Radio），为空则无条件。</summary>
        [JsonProperty("requiresHouse")] public string RequiresHouse { get; set; }
        /// <summary>地形概念：只在该地形聚落出现（如 Plain / Mountain / Water…），为空则非地形概念。</summary>
        [JsonProperty("terrain")] public string Terrain { get; set; }
        /// <summary>地形概念每年出现的概率（如 0.02）；<=0 表示不使用随机出现。</summary>
        [JsonProperty("terrainChance")] public double TerrainChance { get; set; }
        [JsonProperty("frames")] public List<FormationFrameConf> Frames { get; set; }
    }

    public sealed class FormationFrameDef
    {
        public string Type { get; set; }
        public List<string> Roots { get; set; } = new List<string>();
        public string Gloss { get; set; }
    }

    public sealed class ConceptDef
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public int UnlockYear { get; set; }
        public Era Era { get; set; } = Era.Oral;
        /// <summary>须存在的院舍类型；null 表示无条件解锁。</summary>
        public HouseType? RequiresHouse { get; set; }
        /// <summary>地形概念：只在该地形聚落出现；null 表示非地形概念。</summary>
        public TerrainCode? Terrain { get; set; }
        /// <summary>地形概念每年出现概率；<=0 表示不使用随机出现。</summary>
        public double TerrainChance { get; set; }
        public List<FormationFrameDef> Frames { get; set; } = new List<FormationFrameDef>();
    }
}
