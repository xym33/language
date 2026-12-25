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
        public int? LastDoctrineChangeYear { get; set; }
        public int NoHouseYears { get; set; }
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
        public double Value { get; set; }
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
