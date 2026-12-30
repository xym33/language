using System.Collections.Generic;

namespace LinguaTide.Engine.Model
{
    public sealed class School
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public DoctrineCode Doctrine { get; set; }
        public bool IsPlayer { get; set; }
        public int StartSettlementId { get; set; }
        public double Standing { get; set; }
        public SchoolStatus Status { get; set; } = SchoolStatus.Active;
        public int FoundedYear { get; set; }
        public int NoHouseYears { get; set; }
        /// <summary>v1.13：转 Historical 的年份（缺省=未发生）；用于“灭亡 40 年后自动重生”。</summary>
        public int? HistoricalYear { get; set; }
        /// <summary>v1.13：重生处理年（0=未处理；非 0 表示已重生或当时在册已满，不再重复尝试）。</summary>
        public int RebirthHandledYear { get; set; }
        public List<int> CompliancePolityIds { get; set; } = new List<int>();
    }

    public sealed class SchoolSupport
    {
        public int SchoolId { get; set; }
        public int SettlementId { get; set; }
        public double Value { get; set; }
    }

    public sealed class House
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public int SettlementId { get; set; }
        public HouseType Type { get; set; }
        public HouseState State { get; set; } = HouseState.Building;
        public int StartYear { get; set; }
        public int CompleteYear { get; set; }
        public int? WarningYear { get; set; }
        public int? PendingSeizureYear { get; set; }
        public int? SeizedByPolityId { get; set; }
        public int? SeizedYear { get; set; }
        /// <summary>v1.13：讲坛（便宜、不占讲舍位、只能讲学）；该聚落建舍后讲坛效果消失。</summary>
        public bool IsPulpit { get; set; }
        /// <summary>v1.13：院舍按“书院 → 印坊 → 电台”渐进。非空表示正在扩建，完工后 Type 变为该类型（工期见 school.houseUpgradeYears）。</summary>
        public HouseType? UpgradeToType { get; set; }
    }

    public sealed class SchoolAction
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public SchoolActionType Type { get; set; }
        public int HouseId { get; set; }
        public int? PartnerHouseId { get; set; }
        public int SettlementId { get; set; }
        public SchoolActionState State { get; set; } = SchoolActionState.Queued;
        public int StartYear { get; set; }
        public int? NextWaveYear { get; set; }
        public int? WithdrawUntilYear { get; set; }
        public int? EndYear { get; set; }
    }

    /// <summary>
    /// v1.13 学派待处理事件（确定性/随机事件求值）：必须由玩家（或可自动时由引擎）处理，未处理不允许推进。
    /// </summary>
    public sealed class PendingDecision
    {
        public int Id { get; set; }
        /// <summary>BLOCKER：必须处理才能推进；NOTICE：可收起/忽略；SESSION：仅其余字段的兼容值。</summary>
        public string Kind { get; set; } = "BLOCKER";
        /// <summary>事件类型：SEIZURE / APPOINTMENT / RIVAL_CHALLENGE / SCHISM_PRESSURE / FAITHFUL_WAVE 等。</summary>
        public string Type { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public int Year { get; set; }
        public bool RequiresYield { get; set; } = true;
        public int PolityId { get; set; }
        public int TargetSchoolId { get; set; }
        public int SettlementId { get; set; }
        public int HouseId { get; set; }
        public int OfferId { get; set; }
        /// <summary>v1.13：挑战事件发起方含义——"RIVAL"（对手发起）或 "PLAYER"（玩家发起）。</summary>
        public string Challenger { get; set; }
        /// <summary>v1.13：挑战对决域（内容竞争）：Lexicon（词形）/ Canon（经典正统）/ Rite（仪式传承）。</summary>
        public string Field { get; set; }
        /// <summary>v1.13：挑战事件另一方（对手/发起者）在本年已选定的对决域。</summary>
        public string Azimuth { get; set; }
        /// <summary>v1.13：玩家已选定的对决域（待明年生效）。</summary>
        public string PlayerField { get; set; }
        /// <summary>v1.13：事件生效年份（次年；玩家今年选、对手次年应对）。</summary>
        public int EffectiveYear { get; set; }
        /// <summary>v1.13：对决胜负需在次年由引擎结算，本字段标记已选待决。</summary>
        public bool Decided { get; set; }
        /// <summary>选项：Code / Label / Hint / Enabled。</summary>
        public List<PendingOption> Options { get; set; } = new List<PendingOption>();
    }

    public sealed class PendingOption
    {
        public string Code { get; set; }
        public string Label { get; set; }
        public string Hint { get; set; }
        public bool Enabled { get; set; } = true;
    }

    public sealed class SchoolCanon
    {
        public int SchoolId { get; set; }
        public int CurrentVersion { get; set; }
        public List<CanonVersion> Versions { get; set; } = new List<CanonVersion>();
    }

    public sealed class CanonVersion
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public int Version { get; set; }
        public int CreatedYear { get; set; }
        public string Note { get; set; }
        public List<CanonForm> Forms { get; set; } = new List<CanonForm>();
    }

    public sealed class CanonForm
    {
        public int MeaningId { get; set; }
        public string Form { get; set; }
        public List<string> FormTokens { get; set; } = new List<string>();
        public string FormationType { get; set; }
        public string ComponentsJson { get; set; }
        public string Gloss { get; set; }
    }

    public sealed class CanonRevision
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public int StartYear { get; set; }
        public int DueYear { get; set; }
        public CanonRevisionState State { get; set; } = CanonRevisionState.Pending;
        public int? ResultVersion { get; set; }
        public List<CanonRevisionChange> Changes { get; set; } = new List<CanonRevisionChange>();
    }

    public sealed class CanonRevisionChange
    {
        public int MeaningId { get; set; }
        public string Form { get; set; }
        public List<string> FormTokens { get; set; } = new List<string>();
        public string FormationType { get; set; }
        public string ComponentsJson { get; set; }
        public string Gloss { get; set; }
    }

    public sealed class SchoolRelation
    {
        public int SchoolAId { get; set; }
        public int SchoolBId { get; set; }
        public double RelationValue { get; set; }
        public string State { get; set; } = "NONE";
        public int? LastUpdatedYear { get; set; }
        public int MergeYears { get; set; }
    }

    public sealed class SchoolPolityRelation
    {
        public int SchoolId { get; set; }
        public int PolityId { get; set; }
        /// <summary>v1.13：政权对该派的“接纳度”（−100..+100）；>0 愿合作/采经典，&lt;0 警惕/镇压倾向。</summary>
        public double Value { get; set; }
        /// <summary>v1.13：“国家学派倾向度”（0~0.5）：学派专属行为（官话推广/官方词典等）累积的“该政权愿立本派为国家学派”的倾向；
        /// 既是旧“范本一致率加成”，也是评估是否立国教时的加分项。</summary>
        public double CanonAffinityBonus { get; set; }
        public int CanonAffinityUntilYear { get; set; }
        /// <summary>v1.13：采经典名望门槛减免（正字整理），仅对该政权该派生效。</summary>
        public double StandingThresholdBonus { get; set; }
        public int StandingThresholdUntilYear { get; set; }
    }

    public sealed class LanguageCommission
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public int PolityId { get; set; }
        public int SettlementId { get; set; } // v1.12：聚落级
        public CommissionTypeCode Type { get; set; }
        public int StartYear { get; set; }
        public int EndYear { get; set; }
        public bool Active { get; set; } = true;
        public bool Fulfilled { get; set; }
        public string Source { get; set; }
        /// <summary>v1.6 7.5.4：由和约条款（开放官学）产生的许可关联的条约 ID。</summary>
        public int? TreatyId { get; set; }
    }

    public sealed class SchoolAchievement
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public string Code { get; set; }
        public int Year { get; set; }
        public string Description { get; set; }
    }

    /// <summary>v1.13：专属行为效果（持续型）。按 Kind 区分作用对象；到期即失效。</summary>
    public sealed class ExclusiveEffect
    {
        public int Id { get; set; }
        public string Kind { get; set; }
        public int SchoolId { get; set; }
        /// <summary>作用对象：聚落/政权/通路（视 Kind 而定）。</summary>
        public int TargetId { get; set; }
        /// <summary>第二对象（如通路两端、通译配对）。</summary>
        public int PartnerId { get; set; }
        public double Value { get; set; }
        public int StartYear { get; set; }
        public int EndYear { get; set; }
    }

    public sealed class LanguageArchive
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public int SettlementId { get; set; }
        public int Year { get; set; }
        public List<ArchiveForm> Forms { get; set; } = new List<ArchiveForm>();
    }

    public sealed class ArchiveForm
    {
        public int MeaningId { get; set; }
        public string Form { get; set; }
    }

    public sealed class SchoolLobby
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public int PolityId { get; set; }
        public int? LastAttemptYear { get; set; }
        public int? LastSuccessYear { get; set; }
        public bool PendingSuccess { get; set; }
        public double LastSuccessChance { get; set; }
    }

    public sealed class AppointmentOffer
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public int PolityId { get; set; }
        /// <summary>v1.12：邀请指向的聚落。</summary>
        public int SettlementId { get; set; }
        public int OfferedYear { get; set; }
        public int ExpiresYear { get; set; }
        public CommissionTypeCode Type { get; set; } = CommissionTypeCode.LanguageDelegation;
        public string State { get; set; } = "Pending";
    }

    public sealed class MartyrRecord
    {
        public int Id { get; set; }
        public int SchoolId { get; set; }
        public int PolityId { get; set; }
        public int StartYear { get; set; }
        public int EndYear { get; set; }
    }

    public sealed class SchoolStartSite
    {
        public int SettlementId { get; set; }
        public string SettlementName { get; set; }
        public string Terrain { get; set; }
        public string PolityName { get; set; }
        public int Population { get; set; }
        public double Affinity { get; set; }
    }
}
