-- 语脉 v1.5 / P8 SQL Server schema
-- 执行前请创建空数据库。脚本不包含 USE，便于由部署方指定目标库。
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

CREATE TABLE dbo.Worlds(
    WorldId NVARCHAR(80) NOT NULL PRIMARY KEY,
    Name NVARCHAR(160) NULL,
    ActiveWorldlineId NVARCHAR(80) NULL,
    CurrentYear INT NOT NULL DEFAULT 0,
    Era NVARCHAR(24) NOT NULL DEFAULT 'Oral',
    IsPaused BIT NOT NULL DEFAULT 0,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);

CREATE TABLE dbo.Worldlines(
    WorldlineId NVARCHAR(80) NOT NULL PRIMARY KEY,
    WorldId NVARCHAR(80) NOT NULL,
    ParentSnapshotId NVARCHAR(80) NULL,
    ParentWorldlineId NVARCHAR(80) NULL,
    Seed NVARCHAR(260) NOT NULL,
    StartYear INT NOT NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Reason NVARCHAR(24) NOT NULL,
    LoadOrdinal INT NOT NULL DEFAULT 0,
    InitialSnapshotId NVARCHAR(80) NULL,
    LatestSnapshotId NVARCHAR(80) NULL,
    CONSTRAINT UQ_Worldlines_World_Line UNIQUE(WorldId, WorldlineId),
    CONSTRAINT UQ_Worldlines_Seed UNIQUE(Seed),
    CONSTRAINT FK_Worldlines_Worlds FOREIGN KEY(WorldId) REFERENCES dbo.Worlds(WorldId)
);

CREATE TABLE dbo.Snapshots(
    SnapshotId NVARCHAR(80) NOT NULL PRIMARY KEY,
    WorldId NVARCHAR(80) NOT NULL,
    WorldlineId NVARCHAR(80) NOT NULL,
    Name NVARCHAR(160) NULL,
    SavedYear INT NOT NULL,
    SnapshotJson NVARCHAR(MAX) NOT NULL,
    IsAuto BIT NOT NULL DEFAULT 0,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_Snapshots_Worldline FOREIGN KEY(WorldlineId) REFERENCES dbo.Worldlines(WorldlineId)
);

CREATE TABLE dbo.Civilizations(
    WorldId NVARCHAR(80) NOT NULL,
    CivId INT NOT NULL,
    Name NVARCHAR(160) NOT NULL,
    CoreTradition NVARCHAR(160) NULL,
    TraitCode1 NVARCHAR(32) NOT NULL,
    TraitCode2 NVARCHAR(32) NOT NULL,
    Status NVARCHAR(24) NOT NULL DEFAULT 'Active',
    PRIMARY KEY(WorldId, CivId)
);

CREATE TABLE dbo.Polities(
    WorldId NVARCHAR(80) NOT NULL,
    PolityId INT NOT NULL,
    Name NVARCHAR(160) NOT NULL,
    StateCultureId INT NOT NULL,
    CulturalPolicy NVARCHAR(24) NOT NULL DEFAULT 'Neutral',
    CapitalSettlementId INT NOT NULL,
    OfficialStandardSettlementId INT NOT NULL,
    AdoptedCanonId INT NULL,
    AdoptedCanonSchoolId INT NULL,
    Legitimacy DECIMAL(18,6) NOT NULL DEFAULT 60,
    WarExhaustion INT NOT NULL DEFAULT 0,
    IsActive BIT NOT NULL DEFAULT 1,
    LastDiplomacyYear INT NOT NULL DEFAULT -100,
    LastInfraYear INT NOT NULL DEFAULT -100,
    LastGovernanceReviewYear INT NOT NULL DEFAULT -100,
    LastCultureReviewYear INT NOT NULL DEFAULT -100,
    LastStandardReviewYear INT NOT NULL DEFAULT -100,
    LastCoupYear INT NULL,
    LastLanguageAdminYear INT NOT NULL DEFAULT -100,
    LastSchoolReviewYear INT NOT NULL DEFAULT -100,
    LowStateCultureShareYears INT NOT NULL DEFAULT 0,
    LowLegitimacyYears INT NOT NULL DEFAULT 0,
    -- v1.6 7.4/7.5：建城冷却、战后恢复、失都/零正统计时、败仗年份、宗主（附庸）
    LastFoundSettlementYear INT NULL,
    LastWarEndYear INT NULL,
    CapitalLostYears INT NOT NULL DEFAULT 0,
    ZeroLegitimacyYears INT NOT NULL DEFAULT 0,
    LastDefeatYear INT NULL,
    OverlordPolityId INT NULL,
    -- v1.7 附庸：宗主曾拒绝援助 / 与宗主同国家文化连续年数
    ProtectionBroken BIT NOT NULL DEFAULT 0,
    SameCultureYears INT NOT NULL DEFAULT 0,
    PRIMARY KEY(WorldId, PolityId)
);

CREATE TABLE dbo.Settlements(
    WorldId NVARCHAR(80) NOT NULL,
    SettlementId INT NOT NULL,
    PrimaryCultureId INT NOT NULL,
    PolityId INT NOT NULL,
    AutonomyLevel INT NOT NULL DEFAULT 1,
    AutonomyBufferUntilYear INT NOT NULL DEFAULT 0,
    OccupiedByPolityId INT NULL,
    OccupiedSinceYear INT NULL,
    LinguisticIntegration DECIMAL(18,6) NOT NULL DEFAULT 1,
    Tension DECIMAL(18,6) NOT NULL DEFAULT 0,
    LowLinguisticYears INT NOT NULL DEFAULT 0,
    HighLoyaltyYears INT NOT NULL DEFAULT 0,
    IndependenceYears INT NOT NULL DEFAULT 0,
    TerrainCode NVARCHAR(24) NOT NULL,
    Name NVARCHAR(160) NOT NULL,
    Population INT NOT NULL,
    LanguageIdentity DECIMAL(18,6) NOT NULL,
    Prestige DECIMAL(18,6) NOT NULL,
    PoliticalLoyalty DECIMAL(18,6) NOT NULL,
    MixedCulture BIT NOT NULL DEFAULT 0,
    X INT NOT NULL,
    Y INT NOT NULL,
    FoundedYear INT NOT NULL DEFAULT 0,
    AbandonedYear INT NULL,
    ParentSettlementId INT NULL,
    Status NVARCHAR(24) NOT NULL DEFAULT 'Active',
    LastRevivalYear INT NULL,
    -- v1.6 4.5/7.6：千分位人口蓄积、文化主导年数、低人口年数、灾害冷却、主文化转变计数
    PopRemainderPermille INT NOT NULL DEFAULT 0,
    CultureLeadYears INT NOT NULL DEFAULT 0,
    CultureShiftYears INT NOT NULL DEFAULT 0,
    LanguageCasusYears INT NOT NULL DEFAULT 0,
    LowPopYears INT NOT NULL DEFAULT 0,
    LastPlagueYear INT NULL,
    LastFamineYear INT NULL,
    LastFloodYear INT NULL,
    PRIMARY KEY(WorldId, SettlementId)
);

CREATE TABLE dbo.SettlementCulturalAffinities(
    WorldId NVARCHAR(80) NOT NULL,
    SettlementId INT NOT NULL,
    CivId INT NOT NULL,
    Affinity DECIMAL(18,6) NOT NULL,
    PRIMARY KEY(WorldId, SettlementId, CivId)
);

CREATE TABLE dbo.TerrainTypes(
    TerrainId INT NOT NULL PRIMARY KEY,
    Code NVARCHAR(24) NOT NULL UNIQUE,
    Name NVARCHAR(80) NOT NULL,
    InnovationMul DECIMAL(18,6) NOT NULL,
    BorrowMul DECIMAL(18,6) NOT NULL,
    DefenseBonus DECIMAL(18,6) NOT NULL,
    StandardMul DECIMAL(18,6) NOT NULL,
    IdentityDrift DECIMAL(18,6) NOT NULL,
    InitialPopBase INT NOT NULL
);

CREATE TABLE dbo.RouteTypes(
    RouteTypeId INT NOT NULL PRIMARY KEY,
    Code NVARCHAR(48) NOT NULL UNIQUE,
    Name NVARCHAR(80) NOT NULL,
    Passability DECIMAL(18,6) NOT NULL,
    IsWater BIT NOT NULL
);

CREATE TABLE dbo.Routes(
    WorldId NVARCHAR(80) NOT NULL,
    RouteId INT NOT NULL,
    FromSettlementId INT NOT NULL,
    ToSettlementId INT NOT NULL,
    RouteTypeId INT NOT NULL,
    InfraBonus DECIMAL(18,6) NOT NULL DEFAULT 0,
    DisabledUntilYear INT NULL,
    Tension DECIMAL(18,6) NOT NULL DEFAULT 0,
    TensionUntilYear INT NULL,
    PRIMARY KEY(WorldId, RouteId)
);

CREATE TABLE dbo.Meanings(
    MeaningId INT NOT NULL PRIMARY KEY,
    Code NVARCHAR(80) NOT NULL UNIQUE,
    Name NVARCHAR(80) NOT NULL,
    IsCore BIT NOT NULL,
    EraUnlocked INT NOT NULL DEFAULT 0,
    ProtoForm NVARCHAR(80) NULL,
    FormationFramesJson NVARCHAR(MAX) NULL
);

CREATE TABLE dbo.SoundRules(
    RuleId INT NOT NULL PRIMARY KEY,
    Code NVARCHAR(80) NOT NULL UNIQUE,
    Name NVARCHAR(160) NOT NULL,
    ConditionType NVARCHAR(48) NOT NULL,
    ChangeSpec NVARCHAR(MAX) NOT NULL,
    Description NVARCHAR(400) NULL
);

CREATE TABLE dbo.SettlementRules(
    WorldId NVARCHAR(80) NOT NULL,
    SettlementId INT NOT NULL,
    RuleId INT NOT NULL,
    AcquiredYear INT NOT NULL,
    AcquireOrder INT NOT NULL,
    EligibleAtAcquire INT NOT NULL,
    MaxChanged INT NOT NULL,
    AppliedCount INT NOT NULL,
    ExceptionMeaningIdsJson NVARCHAR(MAX) NULL,
    State NVARCHAR(24) NOT NULL,
    PRIMARY KEY(WorldId, SettlementId, RuleId)
);

CREATE TABLE dbo.Lexicon(
    LexiconId INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    WorldId NVARCHAR(80) NOT NULL,
    SettlementId INT NOT NULL,
    MeaningId INT NOT NULL,
    CurrentForm NVARCHAR(80) NOT NULL,
    FormTokens NVARCHAR(160) NOT NULL,
    FormationType NVARCHAR(48) NULL,
    ComponentsJson NVARCHAR(MAX) NULL,
    UpdatedYear INT NOT NULL,
    UpdatedCause NVARCHAR(64) NOT NULL
);
CREATE UNIQUE INDEX UX_Lexicon_World_Settlement_Meaning ON dbo.Lexicon(WorldId, SettlementId, MeaningId);

CREATE TABLE dbo.FormHistory(
    WorldId NVARCHAR(80) NOT NULL,
    HistoryId INT NOT NULL,
    SettlementId INT NOT NULL,
    MeaningId INT NOT NULL,
    Form NVARCHAR(80) NULL,
    FormTokens NVARCHAR(160) NULL,
    ChangedYear INT NOT NULL,
    Cause NVARCHAR(64) NOT NULL,
    SourceSettlementId INT NULL,
    RuleId INT NULL,
    SchoolId INT NULL,
    PolityId INT NULL,
    Detail NVARCHAR(800) NULL,
    PRIMARY KEY(WorldId, HistoryId)
);

CREATE TABLE dbo.WordCandidates(
    WorldId NVARCHAR(80) NOT NULL,
    CandidateId INT NOT NULL,
    MeaningId INT NOT NULL,
    SettlementId INT NOT NULL,
    Form NVARCHAR(80) NOT NULL,
    FormTokens NVARCHAR(160) NOT NULL,
    FormationType NVARCHAR(48) NULL,
    ComponentsJson NVARCHAR(MAX) NULL,
    Gloss NVARCHAR(400) NULL,
    IsDefault BIT NOT NULL,
    CreatedYear INT NOT NULL,
    State NVARCHAR(48) NOT NULL,
    PRIMARY KEY(WorldId, CandidateId)
);

CREATE TABLE dbo.Schools(
    WorldId NVARCHAR(80) NOT NULL,
    SchoolId INT NOT NULL,
    DoctrineCode NVARCHAR(24) NOT NULL,
    ApproachCode NVARCHAR(24) NULL,
    Name NVARCHAR(160) NOT NULL,
    CanonId INT NULL,
    StartSettlementId INT NOT NULL,
    Standing DECIMAL(18,6) NOT NULL,
    IsPlayer BIT NOT NULL,
    Origin NVARCHAR(32) NOT NULL,
    Status NVARCHAR(24) NOT NULL,
    NoHouseYears INT NOT NULL DEFAULT 0,
    LastDoctrineChangeYear INT NULL,
    FoundedYear INT NOT NULL,
    EndedYear INT NULL,
    ParentSchoolId INT NULL,
    MergedIntoId INT NULL,
    MartyrYear INT NULL,
    PRIMARY KEY(WorldId, SchoolId)
);
CREATE UNIQUE INDEX UX_Schools_OnePlayer ON dbo.Schools(WorldId) WHERE IsPlayer = 1;

CREATE TABLE dbo.Canons(
    WorldId NVARCHAR(80) NOT NULL,
    CanonId INT NOT NULL,
    SchoolId INT NOT NULL,
    CreatedYear INT NOT NULL,
    CurrentVersionNo INT NOT NULL,
    PRIMARY KEY(WorldId, CanonId)
);

CREATE TABLE dbo.CanonVersions(
    WorldId NVARCHAR(80) NOT NULL,
    CanonId INT NOT NULL,
    VersionNo INT NOT NULL,
    SchoolId INT NOT NULL,
    CreatedYear INT NOT NULL,
    Note NVARCHAR(400) NULL,
    PRIMARY KEY(WorldId, CanonId, VersionNo)
);

CREATE TABLE dbo.CanonForms(
    WorldId NVARCHAR(80) NOT NULL,
    CanonId INT NOT NULL,
    VersionNo INT NOT NULL,
    MeaningId INT NOT NULL,
    FormTokens NVARCHAR(160) NOT NULL,
    CreatedYear INT NOT NULL,
    Cause NVARCHAR(64) NULL,
    PRIMARY KEY(WorldId, CanonId, VersionNo, MeaningId)
);

CREATE TABLE dbo.Houses(
    WorldId NVARCHAR(80) NOT NULL,
    HouseId INT NOT NULL,
    SettlementId INT NOT NULL,
    SchoolId INT NOT NULL,
    HouseType NVARCHAR(24) NOT NULL,
    State NVARCHAR(24) NOT NULL,
    BuiltYear INT NOT NULL,
    CompletedYear INT NOT NULL,
    ActionCode NVARCHAR(32) NULL,
    ActionStartYear INT NULL,
    ActionEndYear INT NULL,
    LinkedHouseId INT NULL,
    PartnerSettlementId INT NULL,
    SeizedByPolityId INT NULL,
    SuspendedByPolityId INT NULL,
    PendingSeizureYear INT NULL,
    WarningYear INT NULL,
    PRIMARY KEY(WorldId, HouseId)
);

CREATE TABLE dbo.SettlementSchoolSupport(
    WorldId NVARCHAR(80) NOT NULL,
    SettlementId INT NOT NULL,
    SchoolId INT NOT NULL,
    Support DECIMAL(18,6) NOT NULL,
    LastUpdateYear INT NOT NULL,
    PRIMARY KEY(WorldId, SettlementId, SchoolId)
);

CREATE TABLE dbo.SchoolRelations(
    WorldId NVARCHAR(80) NOT NULL,
    SchoolAId INT NOT NULL,
    SchoolBId INT NOT NULL,
    RelationValue DECIMAL(18,6) NOT NULL,
    RelationType NVARCHAR(24) NOT NULL DEFAULT 'NONE',
    UpdatedYear INT NULL,
    MergeYears INT NOT NULL DEFAULT 0,
    PRIMARY KEY(WorldId, SchoolAId, SchoolBId)
);

CREATE TABLE dbo.SchoolPolityRelations(
    WorldId NVARCHAR(80) NOT NULL,
    SchoolId INT NOT NULL,
    PolityId INT NOT NULL,
    Value DECIMAL(18,6) NOT NULL,
    PRIMARY KEY(WorldId, SchoolId, PolityId)
);

CREATE TABLE dbo.SchoolAchievements(
    WorldId NVARCHAR(80) NOT NULL,
    AchievementId INT NOT NULL,
    SchoolId INT NOT NULL,
    Code NVARCHAR(64) NOT NULL,
    Year INT NOT NULL,
    Detail NVARCHAR(400) NULL,
    PRIMARY KEY(WorldId, AchievementId)
);

CREATE TABLE dbo.SchoolSplits(
    WorldId NVARCHAR(80) NOT NULL,
    SplitId INT NOT NULL,
    OldSchoolId INT NOT NULL,
    NewSchoolId INT NOT NULL,
    Year INT NOT NULL,
    Cause NVARCHAR(160) NULL,
    PRIMARY KEY(WorldId, SplitId)
);

CREATE TABLE dbo.LanguageCommissions(
    WorldId NVARCHAR(80) NOT NULL,
    CommissionId INT NOT NULL,
    PolityId INT NOT NULL,
    SchoolId INT NOT NULL,
    SettlementId INT NOT NULL DEFAULT 0,
    CommissionType NVARCHAR(32) NOT NULL,
    StartYear INT NOT NULL,
    EndYear INT NOT NULL,
    Active BIT NOT NULL,
    Fulfilled BIT NOT NULL,
    Source NVARCHAR(80) NULL,
    TreatyId INT NULL,
    PRIMARY KEY(WorldId, CommissionId)
);

CREATE TABLE dbo.CanonAdoptions(
    WorldId NVARCHAR(80) NOT NULL,
    AdoptionId INT NOT NULL,
    PolityId INT NOT NULL,
    SchoolId INT NOT NULL,
    CanonId INT NULL,
    VersionNo INT NULL,
    AdoptedYear INT NOT NULL,
    AbolishedYear INT NULL,
    State NVARCHAR(24) NOT NULL,
    PRIMARY KEY(WorldId, AdoptionId)
);

CREATE TABLE dbo.OrthographyLocks(
    WorldId NVARCHAR(80) NOT NULL,
    PolityId INT NOT NULL,
    MeaningId INT NOT NULL,
    FormTokens NVARCHAR(160) NOT NULL,
    LockedYear INT NOT NULL,
    AbolishedYear INT NULL,
    State NVARCHAR(24) NOT NULL,
    PRIMARY KEY(WorldId, PolityId, MeaningId, LockedYear)
);

CREATE TABLE dbo.LanguageArchives(
    WorldId NVARCHAR(80) NOT NULL,
    ArchiveId INT NOT NULL,
    SettlementId INT NOT NULL,
    SchoolId INT NOT NULL,
    VersionYear INT NOT NULL,
    FormsJson NVARCHAR(MAX) NOT NULL,
    PRIMARY KEY(WorldId, ArchiveId)
);
CREATE UNIQUE INDEX UX_LanguageArchives_Unique ON dbo.LanguageArchives(WorldId, SettlementId, SchoolId, VersionYear);

CREATE TABLE dbo.SettlementOwnershipHistory(
    WorldId NVARCHAR(80) NOT NULL,
    HistoryId INT NOT NULL,
    SettlementId INT NOT NULL,
    PolityId INT NOT NULL,
    FromYear INT NOT NULL,
    ToYear INT NULL,
    PRIMARY KEY(WorldId, HistoryId)
);

CREATE TABLE dbo.PolityLanguageActions(
    WorldId NVARCHAR(80) NOT NULL,
    LanguageActionId INT NOT NULL,
    PolityId INT NOT NULL,
    ActionCode NVARCHAR(48) NOT NULL,
    TargetSettlementId INT NULL,
    TargetSchoolId INT NULL,
    TargetHouseId INT NULL,
    LockedMeaningIdsJson NVARCHAR(MAX) NULL,
    PayloadJson NVARCHAR(MAX) NULL,
    StartYear INT NOT NULL,
    EndYear INT NULL,
    State NVARCHAR(24) NOT NULL,
    AnnualLegitimacyCost DECIMAL(18,6) NOT NULL DEFAULT 0,
    PRIMARY KEY(WorldId, LanguageActionId)
);

CREATE TABLE dbo.PolityRelations(
    WorldId NVARCHAR(80) NOT NULL,
    PolityAId INT NOT NULL,
    PolityBId INT NOT NULL,
    Value DECIMAL(18,6) NOT NULL,
    TradeAgreement BIT NOT NULL DEFAULT 0,
    CultureAgreement BIT NOT NULL DEFAULT 0,
    Alliance BIT NOT NULL DEFAULT 0,
    UpdatedYear INT NULL,
    PRIMARY KEY(WorldId, PolityAId, PolityBId)
);

-- v1.6 7.5.6.3：战争评估的敌方兵力情报缓存（感知模型，不读取真实忠诚）
CREATE TABLE dbo.PolityIntel(
    WorldId NVARCHAR(80) NOT NULL,
    PolityId INT NOT NULL,
    TargetPolityId INT NOT NULL,
    ObservedYear INT NOT NULL,
    ObservedStrength DECIMAL(18,6) NOT NULL,
    PRIMARY KEY(WorldId, PolityId, TargetPolityId)
);

CREATE TABLE dbo.Treaties(
    WorldId NVARCHAR(80) NOT NULL,
    TreatyId INT NOT NULL,
    Type NVARCHAR(24) NOT NULL,
    PolityAId INT NOT NULL,
    PolityBId INT NOT NULL,
    StartYear INT NOT NULL,
    EndYear INT NOT NULL,
    TermsJson NVARCHAR(MAX) NULL,
    Active BIT NOT NULL,
    Source NVARCHAR(160) NULL,
    PRIMARY KEY(WorldId, TreatyId)
);

CREATE TABLE dbo.Wars(
    WorldId NVARCHAR(80) NOT NULL,
    WarId INT NOT NULL,
    AttackerLeaderId INT NOT NULL,
    DefenderLeaderId INT NOT NULL,
    StartYear INT NOT NULL,
    EndYear INT NULL,
    State NVARCHAR(32) NOT NULL,
    WarScore DECIMAL(18,6) NOT NULL,
    InitiativeSide NVARCHAR(24) NOT NULL,
    LastBattleYear INT NULL,
    CasusBelli NVARCHAR(64) NULL,
    PRIMARY KEY(WorldId, WarId)
);

CREATE TABLE dbo.WarParticipants(
    WorldId NVARCHAR(80) NOT NULL,
    WarId INT NOT NULL,
    PolityId INT NOT NULL,
    Side NVARCHAR(24) NOT NULL,
    JoinedYear INT NOT NULL,
    Active BIT NOT NULL,
    WarExhaustion INT NOT NULL DEFAULT 0,
    PRIMARY KEY(WorldId, WarId, PolityId)
);

CREATE TABLE dbo.Truces(
    WorldId NVARCHAR(80) NOT NULL,
    TruceId INT NOT NULL,
    PolityAId INT NOT NULL,
    PolityBId INT NOT NULL,
    StartYear INT NOT NULL,
    EndYear INT NOT NULL,
    PRIMARY KEY(WorldId, TruceId)
);

CREATE TABLE dbo.CasusBellis(
    WorldId NVARCHAR(80) NOT NULL,
    CasusId INT NOT NULL,
    ClaimantPolityId INT NOT NULL,
    TargetPolityId INT NOT NULL,
    Type NVARCHAR(48) NOT NULL,
    SettlementId INT NULL,
    CreatedYear INT NOT NULL,
    ExpiresYear INT NULL,
    Active BIT NOT NULL,
    PRIMARY KEY(WorldId, CasusId)
);

CREATE TABLE dbo.Events(
    WorldId NVARCHAR(80) NOT NULL,
    WorldlineId NVARCHAR(80) NOT NULL,
    EventId INT NOT NULL,
    Year INT NOT NULL,
    EventType NVARCHAR(64) NOT NULL,
    PolityId INT NULL,
    SettlementId INT NULL,
    SchoolId INT NULL,
    Title NVARCHAR(400) NOT NULL,
    Description NVARCHAR(MAX) NULL,
    PayloadJson NVARCHAR(MAX) NULL,
    PRIMARY KEY(WorldId, WorldlineId, EventId)
);

CREATE TABLE dbo.AIDecisionLogs(
    WorldId NVARCHAR(80) NOT NULL,
    WorldlineId NVARCHAR(80) NOT NULL,
    LogId INT NOT NULL,
    Year INT NOT NULL,
    StageCode NVARCHAR(64) NOT NULL,
    DecisionCode NVARCHAR(96) NOT NULL,
    ActorType NVARCHAR(24) NOT NULL,
    ActorId INT NOT NULL,
    DecisionClass NVARCHAR(16) NULL,
    PolicyMode NVARCHAR(24) NOT NULL,
    Threshold DECIMAL(18,6) NOT NULL,
    CandidatesJson NVARCHAR(MAX) NOT NULL,
    PoolJson NVARCHAR(MAX) NOT NULL,
    WeightsJson NVARCHAR(MAX) NULL,
    BestScore DECIMAL(18,6) NULL,
    ChosenKey NVARCHAR(400) NULL,
    ChosenScore DECIMAL(18,6) NULL,
    NearOptimalRatio DECIMAL(18,6) NULL,
    RandKey NVARCHAR(800) NULL,
    RandValue DECIMAL(18,10) NULL,
    ConflictVoided BIT NOT NULL,
    Reason NVARCHAR(200) NULL,
    PRIMARY KEY(WorldId, WorldlineId, LogId)
);
GO
