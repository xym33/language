using System.Collections.Generic;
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
        public List<FormationFrameDef> Frames { get; set; } = new List<FormationFrameDef>();
    }
}
