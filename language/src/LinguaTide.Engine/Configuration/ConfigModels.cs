using System.Collections.Generic;
using LinguaTide.Engine.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace LinguaTide.Engine.Configuration
{
    public sealed class TerrainConf
    {
        [JsonProperty("code")] public string Code { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("lambda")] public double Lambda { get; set; }
        [JsonProperty("minCount")] public int MinCount { get; set; }
        [JsonProperty("maxCount")] public int MaxCount { get; set; }
        [JsonProperty("initialPopBase")] public int InitialPopBase { get; set; }
        [JsonProperty("innovationMul")] public double InnovationMul { get; set; }
        [JsonProperty("borrowMul")] public double BorrowMul { get; set; }
        [JsonProperty("defenseBonus")] public double DefenseBonus { get; set; }
        [JsonProperty("standardMul")] public double StandardMul { get; set; }
        [JsonProperty("identityDrift")] public double IdentityDrift { get; set; }
        [JsonProperty("nameSuffixes")] public List<string> NameSuffixes { get; set; }
    }

    public sealed class RouteTypeConf
    {
        [JsonProperty("code")] public string Code { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("passability")] public double Passability { get; set; }
        [JsonProperty("isWater")] public bool IsWater { get; set; }
    }

    public sealed class RoutePairConf
    {
        [JsonProperty("a")] public string A { get; set; }
        [JsonProperty("b")] public string B { get; set; }
        [JsonProperty("route")] public string Route { get; set; }
    }

    public sealed class RoutesFile
    {
        [JsonProperty("types")] public List<RouteTypeConf> Types { get; set; }
        [JsonProperty("pairs")] public List<RoutePairConf> Pairs { get; set; }
    }

    public sealed class MeaningConf
    {
        [JsonProperty("id")] public int Id { get; set; }
        [JsonProperty("code")] public string Code { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("tokens")] public List<string> Tokens { get; set; }
    }

    public sealed class TraitConf
    {
        [JsonProperty("code")] public string Code { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("terrainAffinity")] public Dictionary<string, double> TerrainAffinity { get; set; }
    }

    public sealed class WorldGenConf
    {
        [JsonProperty("minSettlements")] public int MinSettlements { get; set; }
        [JsonProperty("maxSettlements")] public int MaxSettlements { get; set; }
        [JsonProperty("mapSize")] public int MapSize { get; set; }
        [JsonProperty("anchorMinSpacing")] public int AnchorMinSpacing { get; set; }
        [JsonProperty("anchorOffset")] public int AnchorOffset { get; set; }
        [JsonProperty("minSettlementSpacing")] public int MinSettlementSpacing { get; set; }
        [JsonProperty("settlementRetryLimit")] public int SettlementRetryLimit { get; set; }
        [JsonProperty("extraRouteMin")] public int ExtraRouteMin { get; set; }
        [JsonProperty("extraRouteMax")] public int ExtraRouteMax { get; set; }
        [JsonProperty("anchorAttempts")] public int AnchorAttempts { get; set; }
        // 地形疆域（v1.13）：格子边长、无人区噪声区间/频率、边缘留白、各区域面积权重与海岛半径。
        [JsonProperty("wildCellSize")] public int WildCellSize { get; set; }
        [JsonProperty("wildNoiseMin")] public double WildNoiseMin { get; set; }
        [JsonProperty("wildNoiseMax")] public double WildNoiseMax { get; set; }
        [JsonProperty("wildFrequency")] public double WildFrequency { get; set; }
        [JsonProperty("wildMargin")] public int WildMargin { get; set; }
        [JsonProperty("terrainAreaWeight")] public Dictionary<string, double> TerrainAreaWeight { get; set; }
        [JsonProperty("islandRadius")] public double IslandRadius { get; set; }
    }

    public sealed class InitialValuesConf
    {
        [JsonProperty("politicalLoyalty")] public int PoliticalLoyalty { get; set; }
        [JsonProperty("languageIdentity")] public int LanguageIdentity { get; set; }
        [JsonProperty("prestige")] public double Prestige { get; set; }
        [JsonProperty("legitimacy")] public int Legitimacy { get; set; }
        [JsonProperty("warExhaustion")] public int WarExhaustion { get; set; }
        [JsonProperty("autonomyLevel")] public int AutonomyLevel { get; set; }
    }

    public sealed class CultureNamesConf
    {
        [JsonProperty("names")] public List<string> Names { get; set; }
        [JsonProperty("colors")] public List<string> Colors { get; set; }
    }

    public sealed class BalanceConfig
    {
        [JsonProperty("schemaVersion")] public string SchemaVersion { get; set; }
        [JsonProperty("worldGen")] public WorldGenConf WorldGen { get; set; }
        [JsonProperty("initial")] public InitialValuesConf Initial { get; set; }
        [JsonProperty("culture")] public CultureNamesConf Culture { get; set; }
        [JsonProperty("settlementPrefixes")] public List<string> SettlementPrefixes { get; set; }
        [JsonProperty("language")] public LanguageConf Language { get; set; }
        [JsonProperty("school")] public SchoolConf School { get; set; }
        [JsonProperty("decision")] public DecisionConf Decision { get; set; }
        [JsonProperty("aiSchool")] public AiSchoolConf AiSchool { get; set; }
        [JsonProperty("politics")] public PoliticsConf Politics { get; set; }
    }

    public sealed class PoliticsConf
    {
        [JsonProperty("diplomacyIntervalYears")] public int DiplomacyIntervalYears { get; set; }
        [JsonProperty("truceYears")] public int TruceYears { get; set; }
        [JsonProperty("standoffExhaustion")] public int StandoffExhaustion { get; set; }
        [JsonProperty("standoffWarScore")] public double StandoffWarScore { get; set; }
        [JsonProperty("sueScoreLine")] public double SueScoreLine { get; set; }
        [JsonProperty("sueExhaustion")] public int SueExhaustion { get; set; }
        [JsonProperty("pressExhaustionLimit")] public int PressExhaustionLimit { get; set; }
        [JsonProperty("vassalMergeYears")] public int VassalMergeYears { get; set; }
        [JsonProperty("vassalMaxSettlements")] public int VassalMaxSettlements { get; set; }
        [JsonProperty("overlordMaxSettlements")] public int OverlordMaxSettlements { get; set; }
        [JsonProperty("vassalIndepTruceYears")] public int VassalIndepTruceYears { get; set; }
        [JsonProperty("overlordAidExhaustionCap")] public int OverlordAidExhaustionCap { get; set; }
        [JsonProperty("indepWarMinRatio")] public double IndepWarMinRatio { get; set; }
        // v1.9：同化（向本地主文化）与官方文化推广（向国家文化）两组速率、政策门槛与忠诚/正统性校准项。
        [JsonProperty("assimilationLocalRate")] public double AssimilationLocalRate { get; set; }
        [JsonProperty("assimilationStateRate")] public double AssimilationStateRate { get; set; }
        [JsonProperty("officialPromotionMinShare")] public double OfficialPromotionMinShare { get; set; }
        [JsonProperty("coupLowLegitimacyYears")] public int CoupLowLegitimacyYears { get; set; }
        [JsonProperty("legitimacyRecoveryPerYear")] public double LegitimacyRecoveryPerYear { get; set; }
        [JsonProperty("legitimacyRecoveryCap")] public double LegitimacyRecoveryCap { get; set; }
        [JsonProperty("exhaustionLegitimacyPenalty")] public double ExhaustionLegitimacyPenalty { get; set; }
        [JsonProperty("exhaustionLoyaltyPenalty")] public double ExhaustionLoyaltyPenalty { get; set; }
        [JsonProperty("warLoyaltyPenalty")] public double WarLoyaltyPenalty { get; set; }
        [JsonProperty("occupationLoyaltyPenalty")] public double OccupationLoyaltyPenalty { get; set; }
        [JsonProperty("lowLegitimacyLoyaltyPenalty")] public double LowLegitimacyLoyaltyPenalty { get; set; }
        [JsonProperty("criticalLegitimacyLoyaltyPenalty")] public double CriticalLegitimacyLoyaltyPenalty { get; set; }
        // v1.9：人口压力外流（原超载外流）阈值与速率；u > start 即产生外流，到 fullAt 达到最大速率。
        [JsonProperty("pressureMigrationStart")] public double PressureMigrationStart { get; set; }
        [JsonProperty("pressureMigrationFullAt")] public double PressureMigrationFullAt { get; set; }
        [JsonProperty("pressureMigrationBaseRate")] public double PressureMigrationBaseRate { get; set; }
        [JsonProperty("pressureMigrationMaxRate")] public double PressureMigrationMaxRate { get; set; }
        // v1.10：高承载压力外流（阈值 0.80）、特殊位置（首都）承载与接收加成、增长率辅助倍率。
        [JsonProperty("growthRateMultiplier")] public double GrowthRateMultiplier { get; set; }
        [JsonProperty("capitalCapacityBonus")] public double CapitalCapacityBonus { get; set; }
        [JsonProperty("capitalReceptionCap")] public double CapitalReceptionCap { get; set; }
        [JsonProperty("defaultReceptionCap")] public double DefaultReceptionCap { get; set; }
        [JsonProperty("casusBelliYears")] public int CasusBelliYears { get; set; }
        [JsonProperty("borderFrictionChance")] public double BorderFrictionChance { get; set; }
        [JsonProperty("borderFrictionRelationPenalty")] public double BorderFrictionRelationPenalty { get; set; }
        [JsonProperty("warLegitimacyCost")] public double WarLegitimacyCost { get; set; }
        [JsonProperty("warExhaustionPerYear")] public int WarExhaustionPerYear { get; set; }
        [JsonProperty("warExhaustionRecovery")] public int WarExhaustionRecovery { get; set; }
        [JsonProperty("warExhaustionPeaceThreshold")] public int WarExhaustionPeaceThreshold { get; set; }
        [JsonProperty("warScorePeaceThreshold")] public double WarScorePeaceThreshold { get; set; }
        [JsonProperty("warScoreWhiteThreshold")] public double WarScoreWhiteThreshold { get; set; }
        [JsonProperty("occupationThreshold")] public double OccupationThreshold { get; set; }
        [JsonProperty("militaryPopulationRate")] public double MilitaryPopulationRate { get; set; }
        [JsonProperty("capitalDefenseBonus")] public double CapitalDefenseBonus { get; set; }
        [JsonProperty("vassalStrengthRatio")] public double VassalStrengthRatio { get; set; }
        [JsonProperty("peaceClauseYears")] public int PeaceClauseYears { get; set; }
        [JsonProperty("clauseBreachRelationPenalty")] public double ClauseBreachRelationPenalty { get; set; }
        // v1.13 国策实施细则：任期、切换冷却、落地门槛、增量数值（见 7.7.9 国策）。
        [JsonProperty("policyTermYears")] public int PolicyTermYears { get; set; }
        [JsonProperty("policySwitchCooldownYears")] public int PolicySwitchCooldownYears { get; set; }
        [JsonProperty("policyMinLegitimacy")] public double PolicyMinLegitimacy { get; set; }
        [JsonProperty("policyRitualLoyalty")] public double PolicyRitualLoyalty { get; set; }
        [JsonProperty("policyRitualFirstGain")] public double PolicyRitualFirstGain { get; set; }
        [JsonProperty("policyReliefLoyalty")] public double PolicyReliefLoyalty { get; set; }
        [JsonProperty("policyReliefTension")] public double PolicyReliefTension { get; set; }
        [JsonProperty("policyRearmLoyalty")] public double PolicyRearmLoyalty { get; set; }
        [JsonProperty("policyRearmTension")] public double PolicyRearmTension { get; set; }
        [JsonProperty("policyRearmMilitaryMul")] public double PolicyRearmMilitaryMul { get; set; }
        [JsonProperty("policyRearmExhaustionCut")] public int PolicyRearmExhaustionCut { get; set; }
        [JsonProperty("policyRearmLegitimacy")] public double PolicyRearmLegitimacy { get; set; }
        [JsonProperty("policyReformLoyalty")] public double PolicyReformLoyalty { get; set; }
        [JsonProperty("policyReformTension")] public double PolicyReformTension { get; set; }
        [JsonProperty("policyReformLegitimacy")] public double PolicyReformLegitimacy { get; set; }
        [JsonProperty("policyReformAdminRatio")] public double PolicyReformAdminRatio { get; set; }
        [JsonProperty("policyOfficialSchoolRatio")] public double PolicyOfficialSchoolRatio { get; set; }
    }

    public sealed class DecisionConf
    {
        [JsonProperty("defaultThreshold")] public double DefaultThreshold { get; set; }
        [JsonProperty("openK")] public int OpenK { get; set; }
        [JsonProperty("openQ")] public double OpenQ { get; set; }
        [JsonProperty("openWeights")] public List<double> OpenWeights { get; set; }
        [JsonProperty("midK")] public int MidK { get; set; }
        [JsonProperty("midQ")] public double MidQ { get; set; }
        [JsonProperty("midWeights")] public List<double> MidWeights { get; set; }
        [JsonProperty("highSecondQ")] public double HighSecondQ { get; set; }
        [JsonProperty("highWeights")] public List<double> HighWeights { get; set; }
    }

    public sealed class AiSchoolConf
    {
        [JsonProperty("initialSupport")] public double InitialSupport { get; set; }
        [JsonProperty("initialStanding")] public double InitialStanding { get; set; }
        [JsonProperty("minSettlementPopulation")] public int MinSettlementPopulation { get; set; }
        [JsonProperty("maxLocalSchoolSupport")] public double MaxLocalSchoolSupport { get; set; }
        [JsonProperty("checkYears")] public List<int> CheckYears { get; set; }
        [JsonProperty("mainWindowInterval")] public int MainWindowInterval { get; set; }
        [JsonProperty("officialConflictNormalization")] public double OfficialConflictNormalization { get; set; }
        [JsonProperty("revivalNormalization")] public double RevivalNormalization { get; set; }
    }

    public sealed class SchoolConf
    {
        [JsonProperty("initialSupport")] public double InitialSupport { get; set; }
        [JsonProperty("initialStanding")] public double InitialStanding { get; set; }
        [JsonProperty("baseCapacity")] public int BaseCapacity { get; set; }
        [JsonProperty("supportPerCapacity")] public int SupportPerCapacity { get; set; }
        [JsonProperty("capacityEraCaps")] public List<int> CapacityEraCaps { get; set; }
        [JsonProperty("commissionCapacityBonus")] public int CommissionCapacityBonus { get; set; }
        [JsonProperty("maxSchools")] public int MaxSchools { get; set; }
        [JsonProperty("houseBuildYears")] public int HouseBuildYears { get; set; }
        /// <summary>v1.13：院舍扩建/升级工期（年）：书院→印坊、印坊→电台。</summary>
        [JsonProperty("houseUpgradeYears")] public int HouseUpgradeYears { get; set; }
        [JsonProperty("lectureSlots")] public int LectureSlots { get; set; }
        [JsonProperty("mediaSlots")] public int MediaSlots { get; set; }
        [JsonProperty("housePopulationMin")] public int HousePopulationMin { get; set; }
        [JsonProperty("houseSoftLimitFactor")] public int HouseSoftLimitFactor { get; set; }
        [JsonProperty("lectureMinSupport")] public double LectureMinSupport { get; set; }
        [JsonProperty("buildMinSupport")] public double BuildMinSupport { get; set; }
        [JsonProperty("supportLectureGain")] public double SupportLectureGain { get; set; }
        [JsonProperty("supportConserveGain")] public double SupportConserveGain { get; set; }
        [JsonProperty("supportTranslateGain")] public double SupportTranslateGain { get; set; }
        [JsonProperty("supportNoHouse")] public double SupportNoHouse { get; set; }
        [JsonProperty("supportIdleHouse")] public double SupportIdleHouse { get; set; }
        /// <summary>v1.13：闲置院舍的自动支持增长天花板——支持 ≥ 此值后不再自动增长（仍可靠行动/制度推高）。</summary>
        [JsonProperty("supportIdleHouseCap")] public double SupportIdleHouseCap { get; set; }
        [JsonProperty("supportSuppressed")] public double SupportSuppressed { get; set; }
        [JsonProperty("supportMartyrGain")] public double SupportMartyrGain { get; set; }
        [JsonProperty("supportMartyrCap")] public double SupportMartyrCap { get; set; }
        [JsonProperty("supportCanonAdoptedGain")] public double SupportCanonAdoptedGain { get; set; }
        [JsonProperty("supportCanonAdoptedCap")] public double SupportCanonAdoptedCap { get; set; }
        [JsonProperty("supportAnnualClamp")] public double SupportAnnualClamp { get; set; }
        [JsonProperty("supportMax")] public double SupportMax { get; set; }
        [JsonProperty("lectureAdoptionChance")] public double LectureAdoptionChance { get; set; }
        [JsonProperty("lectureIdentityDelta")] public double LectureIdentityDelta { get; set; }
        [JsonProperty("reverseIdentityDelta")] public double ReverseIdentityDelta { get; set; }
        [JsonProperty("reversePrestigeGain")] public double ReversePrestigeGain { get; set; }
        [JsonProperty("conserveIdentityDelta")] public double ConserveIdentityDelta { get; set; }
        [JsonProperty("conserveInnovationMultiplier")] public double ConserveInnovationMultiplier { get; set; }
        [JsonProperty("conserveForeignMultiplier")] public double ConserveForeignMultiplier { get; set; }
        [JsonProperty("teachingInnovationMultiplier")] public double TeachingInnovationMultiplier { get; set; }
        [JsonProperty("translationIntelligibilityBonus")] public double TranslationIntelligibilityBonus { get; set; }
        [JsonProperty("translationSupportGain")] public double TranslationSupportGain { get; set; }
        [JsonProperty("translationCapacity")] public int TranslationCapacity { get; set; }
        [JsonProperty("tongYiTranslationCapacity")] public int TongYiTranslationCapacity { get; set; }
        [JsonProperty("archiveYears")] public int ArchiveYears { get; set; }
        [JsonProperty("printAdoptionChance")] public double PrintAdoptionChance { get; set; }
        [JsonProperty("printWaveYears")] public int PrintWaveYears { get; set; }
        [JsonProperty("printMaxWords")] public int PrintMaxWords { get; set; }
        [JsonProperty("printIdentityDelta")] public double PrintIdentityDelta { get; set; }
        [JsonProperty("printStandingPerAdoption")] public double PrintStandingPerAdoption { get; set; }
        [JsonProperty("broadcastAdoptionChance")] public double BroadcastAdoptionChance { get; set; }
        [JsonProperty("broadcastIdentityDelta")] public double BroadcastIdentityDelta { get; set; }
        [JsonProperty("broadcastStandingPerAdoption")] public double BroadcastStandingPerAdoption { get; set; }
        [JsonProperty("broadcastMaxWords")] public int BroadcastMaxWords { get; set; }
        [JsonProperty("canonRevisionYears")] public int CanonRevisionYears { get; set; }
        [JsonProperty("canonRevisionStandingCost")] public double CanonRevisionStandingCost { get; set; }
        [JsonProperty("canonRevisionIdentityDelta")] public double CanonRevisionIdentityDelta { get; set; }
        [JsonProperty("canonMaxChanges")] public int CanonMaxChanges { get; set; }
        [JsonProperty("canonMinStanding")] public double CanonMinStanding { get; set; }
        [JsonProperty("schismChance")] public double SchismChance { get; set; }
        [JsonProperty("schismAttemptSupportFactor")] public double SchismAttemptSupportFactor { get; set; }
        [JsonProperty("lobbyCooldownYears")] public int LobbyCooldownYears { get; set; }
        [JsonProperty("lobbyBaseChance")] public double LobbyBaseChance { get; set; }
        [JsonProperty("lobbyStandingDivisor")] public double LobbyStandingDivisor { get; set; }
        [JsonProperty("lobbySupportDivisor")] public double LobbySupportDivisor { get; set; }
        [JsonProperty("lobbyFeatureBonus")] public double LobbyFeatureBonus { get; set; }
        [JsonProperty("lobbyOtherCanonPenalty")] public double LobbyOtherCanonPenalty { get; set; }
        [JsonProperty("lobbyWarPenalty")] public double LobbyWarPenalty { get; set; }
        [JsonProperty("lobbyMinChance")] public double LobbyMinChance { get; set; }
        [JsonProperty("lobbyMaxChance")] public double LobbyMaxChance { get; set; }
        [JsonProperty("appointmentMinStanding")] public double AppointmentMinStanding { get; set; }
        [JsonProperty("appointmentMinSupport")] public double AppointmentMinSupport { get; set; }
        [JsonProperty("appointmentDurationYears")] public int AppointmentDurationYears { get; set; }
        [JsonProperty("appointmentStandingGain")] public double AppointmentStandingGain { get; set; }
        [JsonProperty("appointmentLegitimacyGain")] public int AppointmentLegitimacyGain { get; set; }
        [JsonProperty("appointmentCapacityBonus")] public int AppointmentCapacityBonus { get; set; }
        [JsonProperty("complianceSupportFactor")] public double ComplianceSupportFactor { get; set; }
        [JsonProperty("complianceStandingCost")] public double ComplianceStandingCost { get; set; }
        [JsonProperty("martyrStandingGain")] public double MartyrStandingGain { get; set; }
        [JsonProperty("martyrLegitimacyPenalty")] public double MartyrLegitimacyPenalty { get; set; }
        [JsonProperty("martyrDurationYears")] public int MartyrDurationYears { get; set; }
        [JsonProperty("undergroundEffectMultiplier")] public double UndergroundEffectMultiplier { get; set; }
        [JsonProperty("exitDurationYears")] public int ExitDurationYears { get; set; }
        [JsonProperty("exitEffectMultiplier")] public double ExitEffectMultiplier { get; set; }
        [JsonProperty("standingMin")] public double StandingMin { get; set; }
        [JsonProperty("standingMax")] public double StandingMax { get; set; }
    }

    public sealed class DoctrineConf
    {
        [JsonProperty("code")] public string Code { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("favorableTerrains")] public List<string> FavorableTerrains { get; set; }
        [JsonProperty("favorableMultiplier")] public double FavorableMultiplier { get; set; }
        [JsonProperty("unfavorableTerrains")] public List<string> UnfavorableTerrains { get; set; }
        [JsonProperty("unfavorableMultiplier")] public double UnfavorableMultiplier { get; set; }
        [JsonProperty("standardSourceFavorable")] public bool StandardSourceFavorable { get; set; }
        [JsonProperty("favorableAutonomyLevel")] public int FavorableAutonomyLevel { get; set; }
        [JsonProperty("hubPassability")] public double HubPassability { get; set; }
        [JsonProperty("matchTraits")] public List<string> MatchTraits { get; set; }
    }

    public sealed class DoctrineDef
    {
        public DoctrineCode Code { get; set; }
        public string Name { get; set; }
        public HashSet<TerrainCode> FavorableTerrains { get; set; }
        public double FavorableMultiplier { get; set; }
        public HashSet<TerrainCode> UnfavorableTerrains { get; set; }
        public double UnfavorableMultiplier { get; set; }
        public bool StandardSourceFavorable { get; set; }
        public int FavorableAutonomyLevel { get; set; }
        public double HubPassability { get; set; }
        public HashSet<CultureTraitCode> MatchTraits { get; set; }
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum TerrainCode
    {
        Plain = 0,
        Valley = 1,
        Coast = 2,
        Hills = 3,
        Wetland = 4,
        Island = 5
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum RouteTypeCode
    {
        PlainRoad = 0,
        ValleyCorridor = 1,
        CoastRoad = 2,
        HillTrail = 3,
        HillTrailSteep = 4,
        ValleyFerry = 5,
        WetlandWaterway = 6,
        RiverSeaPlain = 7,
        FoothillGorge = 8,
        ArchipelagoRoute = 9,
        StraitRoute = 10
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum CultureTraitCode
    {
        Martial = 0,
        Builder = 1,
        Mercantile = 2,
        Inclusive = 3
    }

    public sealed class TerrainDef
    {
        public TerrainCode Code { get; set; }
        public string Name { get; set; }
        public double Lambda { get; set; }
        public int MinCount { get; set; }
        public int MaxCount { get; set; }
        public int InitialPopBase { get; set; }
        public double InnovationMul { get; set; }
        public double BorrowMul { get; set; }
        public double DefenseBonus { get; set; }
        public double StandardMul { get; set; }
        public double IdentityDrift { get; set; }
        public List<string> NameSuffixes { get; set; }
    }

    public sealed class RouteTypeDef
    {
        public RouteTypeCode Code { get; set; }
        public string Name { get; set; }
        public double Passability { get; set; }
        public bool IsWater { get; set; }
    }

    public sealed class TraitDef
    {
        public CultureTraitCode Code { get; set; }
        public string Name { get; set; }
        public Dictionary<TerrainCode, double> TerrainAffinity { get; set; }
    }

    public sealed class MeaningDef
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public List<string> Tokens { get; set; }
    }
}
