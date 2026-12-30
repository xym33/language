using System.Collections.Generic;
using LinguaTide.Engine.Configuration;
using Newtonsoft.Json.Converters;

namespace LinguaTide.Engine.Model
{
    /// <summary>
    /// 世界的唯一权威运行态。全部字段可序列化为快照；只存放稳定 ID，不存放对象引用。
    /// </summary>
    public sealed class WorldState
    {
        public string SchemaVersion { get; set; } = "1.6";
        public string WorldId { get; set; }
        public string WorldlineId { get; set; }
        public string Seed { get; set; }
        public int Year { get; set; }
        public Era Era { get; set; } = Era.Oral;
        public bool AiSchoolsEnabled { get; set; }
        public bool PoliticsEnabled { get; set; }
        public WorldChallengeCode Challenge { get; set; } = WorldChallengeCode.Free;

        public int NextSettlementId { get; set; } = 1;
        public int NextRouteId { get; set; } = 1;
        public int NextPolityId { get; set; } = 1;
        public int NextCultureId { get; set; } = 1;
        public int NextEventId { get; set; } = 1;
        public int NextHistoryId { get; set; } = 1;
        public int NextCandidateId { get; set; } = 1;
        public int NextSchoolId { get; set; } = 1;
        public int NextHouseId { get; set; } = 1;
        public int NextSchoolActionId { get; set; } = 1;
        public int NextCanonVersionId { get; set; } = 1;
        public int NextCanonRevisionId { get; set; } = 1;
        public int NextCommissionId { get; set; } = 1;
        public int NextAchievementId { get; set; } = 1;
        public int NextLanguageArchiveId { get; set; } = 1;
        /// <summary>v1.13：专属行为产生的持续效果（按到期年份失效）。</summary>
        public int NextExclusiveEffectId { get; set; } = 1;
        public int NextLobbyId { get; set; } = 1;
        public int NextAppointmentOfferId { get; set; } = 1;
        public int NextMartyrId { get; set; } = 1;
        public int NextDecisionLogId { get; set; } = 1;
        public int NextTreatyId { get; set; } = 1;
        public int NextWarId { get; set; } = 1;
        public int NextTruceId { get; set; } = 1;
        public int NextCasusBelliId { get; set; } = 1;
        public int NextLanguageActionId { get; set; } = 1;
        public int NextOrthographyLockId { get; set; } = 1;

        public List<CultureCircle> Cultures { get; set; } = new List<CultureCircle>();
        public List<Polity> Polities { get; set; } = new List<Polity>();
        public List<Settlement> Settlements { get; set; } = new List<Settlement>();
        public List<Route> Routes { get; set; } = new List<Route>();
        public List<WorldMeaning> Meanings { get; set; } = new List<WorldMeaning>();
        public List<LexiconEntry> Lexicon { get; set; } = new List<LexiconEntry>();
        public List<WorldEvent> Events { get; set; } = new List<WorldEvent>();
        public List<FormHistoryEntry> FormHistory { get; set; } = new List<FormHistoryEntry>();
        public List<WordCandidate> WordCandidates { get; set; } = new List<WordCandidate>();
        public Dictionary<string, int> BorrowPairCounts { get; set; } = new Dictionary<string, int>();
        public List<School> Schools { get; set; } = new List<School>();
        public List<SchoolSupport> SchoolSupports { get; set; } = new List<SchoolSupport>();
        public List<House> Houses { get; set; } = new List<House>();
        public List<SchoolAction> SchoolActions { get; set; } = new List<SchoolAction>();
        public List<SchoolCanon> Canons { get; set; } = new List<SchoolCanon>();
        public List<SchoolRelation> SchoolRelations { get; set; } = new List<SchoolRelation>();
        public List<SchoolPolityRelation> SchoolPolityRelations { get; set; } = new List<SchoolPolityRelation>();
        public List<CanonRevision> CanonRevisions { get; set; } = new List<CanonRevision>();
        public List<LanguageCommission> LanguageCommissions { get; set; } = new List<LanguageCommission>();
        public List<SchoolAchievement> SchoolAchievements { get; set; } = new List<SchoolAchievement>();
        public List<LanguageArchive> LanguageArchives { get; set; } = new List<LanguageArchive>();
        public List<SchoolLobby> SchoolLobbies { get; set; } = new List<SchoolLobby>();
        public List<AppointmentOffer> AppointmentOffers { get; set; } = new List<AppointmentOffer>();
        /// <summary>v1.13：待处理事件（未处理不可推进）。</summary>
        public List<PendingDecision> PendingDecisions { get; set; } = new List<PendingDecision>();
        /// <summary>v1.13：每年 1 个学派行动点；用完不可再下主动命令；未用可跳过。</summary>
        public int ActionPoints { get; set; } = 2;
        public int NextDecisionId { get; set; } = 1;
        /// <summary>v1.13：待办事件冷却表（键 = "事件类型:主体"，值 = 上次触发年份）。</summary>
        public Dictionary<string, int> Cooldowns { get; set; } = new Dictionary<string, int>();
        /// <summary>v1.13：上一推进年末与玩家相关的变化记录（供前端“推进后告知”）。</summary>
        public List<PlayerChangeNotice> LastChangeNotices { get; set; } = new List<PlayerChangeNotice>();
        public List<MartyrRecord> Martyrs { get; set; } = new List<MartyrRecord>();
        public List<AIDecisionLog> AIDecisionLogs { get; set; } = new List<AIDecisionLog>();
        public List<PolityRelation> PolityRelations { get; set; } = new List<PolityRelation>();
        public List<Treaty> Treaties { get; set; } = new List<Treaty>();
        public List<War> Wars { get; set; } = new List<War>();
        public List<WarParticipant> WarParticipants { get; set; } = new List<WarParticipant>();
        public List<Truce> Truces { get; set; } = new List<Truce>();
        public List<CasusBelli> CasusBellis { get; set; } = new List<CasusBelli>();
        public List<WorldSummary> Summaries { get; set; } = new List<WorldSummary>();
        public WorldEnding Ending { get; set; }
        public List<PolityLanguageAction> PolityLanguageActions { get; set; } = new List<PolityLanguageAction>();
        public List<OrthographyLock> OrthographyLocks { get; set; } = new List<OrthographyLock>();
        /// <summary>v1.13：专属行为产生的持续效果列表（逐年由引擎消费，到期自动移除）。</summary>
        public List<ExclusiveEffect> ExclusiveEffects { get; set; } = new List<ExclusiveEffect>();
        public List<PolityIntel> PolityIntel { get; set; } = new List<PolityIntel>();
        public List<MigrationPending> PendingMigrations { get; set; } = new List<MigrationPending>();

        /// <summary>v1.13 地形疆域（格子地形 + 无人区）；旧存档可为空。</summary>
        public TerrainWorld Terrain { get; set; }
        /// <summary>v1.10 4.5.7：每对 (来源→目的地) 累计迁入人数，达阈值必转移一个迁移词形。</summary>
        public Dictionary<string, int> MigrationWordAccrual { get; set; } = new Dictionary<string, int>();
    }

    [Newtonsoft.Json.JsonConverter(typeof(StringEnumConverter))]
    public enum PolityLanguageActionType
    {
        OfficialSchool,
        Orthography,
        StateMedia,
        BilingualAdmin,
        SupportSchool,
        Suppress
    }

    [Newtonsoft.Json.JsonConverter(typeof(StringEnumConverter))]
    public enum PolityLanguageActionState
    {
        Active,
        Suspended,
        Exited,
        Revoked
    }

    public sealed class PolityLanguageAction
    {
        public int Id { get; set; }
        public int PolityId { get; set; }
        public PolityLanguageActionType Type { get; set; }
        public int? TargetSettlementId { get; set; }
        public int? TargetSchoolId { get; set; }
        public List<int> LockedMeaningIds { get; set; } = new List<int>();
        public int StartYear { get; set; }
        public int? EndYear { get; set; }
        public PolityLanguageActionState State { get; set; } = PolityLanguageActionState.Active;
        public double AnnualLegitimacyCost { get; set; }
        public int ZeroAdoptionYears { get; set; }
        public int? LastAdoptionYear { get; set; }
        /// <summary>v1.13：挂在这个语言行政上的学派（如官话推广 → 同文派），用于“范本一致率”加成。</summary>
        public int? SchoolId { get; set; }
    }

    public sealed class OrthographyLock
    {
        public int Id { get; set; }
        public int PolityId { get; set; }
        public int MeaningId { get; set; }
        public List<string> FormTokens { get; set; } = new List<string>();
        public int LockedYear { get; set; }
        public int? AbolishedYear { get; set; }
        public string State { get; set; } = "Active";
    }

    [Newtonsoft.Json.JsonConverter(typeof(StringEnumConverter))]
    public enum WorldChallengeCode
    {
        Free,
        ShuTongWen,
        BabelTower,
        Watcher
    }

    public sealed class WorldSummary
    {
        public int Year { get; set; }
        public string SchoolPattern { get; set; }
        public string LanguageIndex { get; set; }
        public List<string> MajorEvents { get; set; } = new List<string>();
        public string NextWatch { get; set; }
    }

    /// <summary>v1.13：时间推进后告知玩家的“上一年变化记录”（只记与玩家相关的变化，供前端提示）。</summary>
    public sealed class PlayerChangeNotice
    {
        public int Id { get; set; }
        public int Year { get; set; }
        public string Kind { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
    }

    public sealed class WorldEnding
    {
        public int Year { get; set; }
        public bool ClaimEstablished { get; set; }
        public string ClaimRule { get; set; }
        public string ClaimEvidence { get; set; }
        public bool SchoolSurvived { get; set; }
        public string SurvivalText { get; set; }
        public double HeritageRatio { get; set; }
        public int MaxFormSettlements { get; set; }
        public string Outcome { get; set; }
        public string Comment { get; set; }
        public WorldChallengeCode Challenge { get; set; }
        public bool ChallengeMet { get; set; }
        public string ChallengeDetail { get; set; }
    }

    public sealed class CultureCircle
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Color { get; set; }
        public CultureTraitCode Trait1 { get; set; }
        public CultureTraitCode Trait2 { get; set; }
        public CultureStatus Status { get; set; } = CultureStatus.Active;
    }

    public sealed class Polity
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public int StateCultureId { get; set; }
        public CulturalPolicy CulturalPolicy { get; set; } = CulturalPolicy.Neutral;
        public int CapitalSettlementId { get; set; }
        /// <summary>v1.12：战争期间原都失陷时的临时首都（战时不改法理首都 CapitalSettlementId）。</summary>
        public int? TemporaryCapitalSettlementId { get; set; }
        public int OfficialStandardSettlementId { get; set; }
        public double Legitimacy { get; set; }
        public int WarExhaustion { get; set; }
        public PolityStatus Status { get; set; } = PolityStatus.Active;
        public int LastDiplomacyYear { get; set; } = -100;
        public int LastGovernanceReviewYear { get; set; } = -100;
        public int LowLegitimacyYears { get; set; }
        public int? StateCultureCandidateId { get; set; }
        public int StateCultureShareYears { get; set; }
        public int LastLanguageAdminYear { get; set; } = -100;
        public int LastSchoolSupportYear { get; set; } = -100;
        public int? LastCoupYear { get; set; }
        /// <summary>v1.13：国家学派（原“采经典”升格）——政权正式立为国家学府的学派；null=无。</summary>
        public int? AdoptedSchoolId { get; set; }
        public int? AdoptedCanonVersion { get; set; }
        /// <summary>v1.13：国家学派设立年份（0=未设）。</summary>
        public int StateSchoolSince { get; set; }
        /// <summary>v1.13：国家学派上一次续期/评估年份。</summary>
        public int StateSchoolReviewYear { get; set; } = -100;
        /// <summary>v1.13：上次换派年份（换派后 20 年内不得再换）。</summary>
        public int? LastStateSchoolSwitchYear { get; set; }
        public bool IsAtWar { get; set; }
        public List<int> SuppressedSchoolIds { get; set; } = new List<int>();
        public int? LastFoundSettlementYear { get; set; }
        public int? LastWarEndYear { get; set; }
        public int CapitalLostYears { get; set; }
        public int ZeroLegitimacyYears { get; set; }
        public int? LastDefeatYear { get; set; }
        public int? OverlordPolityId { get; set; }
        /// <summary>v1.7：宗主曾拒绝援助（驱动附庸脱离/独立战争评估）；与宗主同国家文化连续年数（驱动合并）。</summary>
        public bool ProtectionBroken { get; set; }
        public int SameCultureYears { get; set; }
        // v1.12 补丁：政权国策（""=无；RITUAL/RELIEF/REARM/REFORM）与连续和平年数
        public string ActivePolicy { get; set; } = "";
        public int PolicyEndYear { get; set; } = -100;
        public int LastPolicyYear { get; set; } = -100;
        /// <summary>v1.13：上一次施行/续任的国策代码（用于判断“换策”与切换冷却；空=从未施行）。</summary>
        public string LastPolicyCode { get; set; } = "";
        public int PeaceYears { get; set; }
        /// <summary>v1.13：政权对某派镇压的解除年份（缺省/0=未记）；到达后自动解除并写事件。</summary>
        public Dictionary<int, int> SuppressionExpiryYear { get; set; } = new Dictionary<int, int>();
        /// <summary>v1.13：政权最近一次“语言行政决定”的净收益摘要（供解释“为什么”，不参与计算）。</summary>
        public string LastGovernanceReason { get; set; }
    }

    public sealed class Settlement
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public TerrainCode Terrain { get; set; }
        public int CultureId { get; set; }
        public int PolityId { get; set; }
        public int Population { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public double LanguageIdentity { get; set; }
        public double PoliticalLoyalty { get; set; }
        public double Prestige { get; set; }
        public bool IsBlockaded { get; set; }
        public bool MixedCulture { get; set; }
        public SettlementStatus Status { get; set; } = SettlementStatus.Active;
        public int FoundedYear { get; set; }
        public int? AbandonedYear { get; set; }
        public int? ParentSettlementId { get; set; }
        public int? LastRevivalYear { get; set; }
        public int RevivalUntilYear { get; set; }
        public List<SettlementRuleState> Rules { get; set; } = new List<SettlementRuleState>();
        public Dictionary<int, double> CulturalAffinities { get; set; } = new Dictionary<int, double>();
        public int CultureShiftYears { get; set; }
        public int LanguageCasusYears { get; set; }
        public int PopRemainderPermille { get; set; }
        public int CultureLeadYears { get; set; }
        public int LowPopYears { get; set; }
        public int? LastPlagueYear { get; set; }
        public int? LastFamineYear { get; set; }
        public int? LastFloodYear { get; set; }
        // ===== v1.12 聚落级政治属性 =====
        public int AutonomyLevel { get; set; } = 1;
        public int AutonomyBufferUntilYear { get; set; }
        public double LinguisticIntegration { get; set; } = 1.0;
        public double Tension { get; set; }
        public int LowLinguisticYears { get; set; }
        public int? OccupiedByPolityId { get; set; }
        public int? OccupiedSinceYear { get; set; }
        public int IndependenceYears { get; set; }
        /// <summary>v1.12 7.7.5：聚落级高忠诚连续年数（PoliticalLoyalty &gt; 75 则 +1，否则清零；≥5 才可被整合）。</summary>
        public int HighLoyaltyYears { get; set; }
    }

    public sealed class Route
    {
        public int Id { get; set; }
        public int FromSettlementId { get; set; }
        public int ToSettlementId { get; set; }
        public RouteTypeCode RouteType { get; set; }
        public string RouteTypeName { get; set; }
        public double Passability { get; set; }
        public bool IsWater { get; set; }
        public double InfraBonus { get; set; }
        public double Tension { get; set; }
        public int? TensionUntilYear { get; set; }
        public int? DisabledUntilYear { get; set; }
        public bool IsShortcut { get; set; }
    }

    public sealed class WorldMeaning
    {
        public int Id { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public bool IsCore { get; set; } = true;
        public int EraUnlocked { get; set; }
        public List<string> ProtoTokens { get; set; } = new List<string>();
    }

    public sealed class LexiconEntry
    {
        public int SettlementId { get; set; }
        public int MeaningId { get; set; }
        public string CurrentForm { get; set; }
        public List<string> FormTokens { get; set; } = new List<string>();
        public int UpdatedYear { get; set; }
        public string UpdatedCause { get; set; } = "PROTO";
        public string FormationType { get; set; }
        public string ComponentsJson { get; set; }
        public string Gloss { get; set; }
    }

    public sealed class SettlementRuleState
    {
        public int RuleId { get; set; }
        public int AcquiredYear { get; set; }
        public int AcquireOrder { get; set; }
        public string Origin { get; set; } = "INNOVATION";
        public int? SourceSettlementId { get; set; }
        public int EligibleAtAcquire { get; set; }
        public int MaxChanged { get; set; }
        public int AppliedCount { get; set; }
        public List<int> EligibleMeaningIds { get; set; } = new List<int>();
        public List<int> AppliedMeaningIds { get; set; } = new List<int>();
        public List<int> ExceptionMeaningIds { get; set; } = new List<int>();
        public RuleState State { get; set; } = RuleState.Active;
    }

    public sealed class FormHistoryEntry
    {
        public int Id { get; set; }
        public int SettlementId { get; set; }
        public int MeaningId { get; set; }
        public int Year { get; set; }
        public string Cause { get; set; }
        public int? RuleId { get; set; }
        public int? SourceSettlementId { get; set; }
        public string OldForm { get; set; }
        public string NewForm { get; set; }
        public List<string> OldTokens { get; set; } = new List<string>();
        public List<string> NewTokens { get; set; } = new List<string>();
        public string Detail { get; set; }
    }

    public sealed class WordCandidate
    {
        public int Id { get; set; }
        public int MeaningId { get; set; }
        public int SettlementId { get; set; }
        public string Form { get; set; }
        public List<string> FormTokens { get; set; } = new List<string>();
        public string FormationType { get; set; }
        public string ComponentsJson { get; set; }
        public string Gloss { get; set; }
        public bool IsDefault { get; set; }
        public int CreatedYear { get; set; }
        public string State { get; set; } = "Candidate";
    }

    public sealed class WorldEvent
    {
        public int Id { get; set; }
        public int Year { get; set; }
        public string EventType { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public int? PolityId { get; set; }
        public int? SettlementId { get; set; }
        public string PayloadJson { get; set; }
    }
}
