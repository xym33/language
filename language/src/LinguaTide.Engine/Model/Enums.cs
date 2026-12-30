using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace LinguaTide.Engine.Model
{
    [JsonConverter(typeof(StringEnumConverter))]
    public enum Era
    {
        Oral = 0,
        Script = 1,
        Print = 2,
        Broadcast = 3
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum DoctrineCode
    {
        TongWen = 0,
        BaoYu = 1,
        TongYi = 2
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum CulturalPolicy
    {
        Neutral = 0,
        Plural = 1,
        Assimilate = 2
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum SettlementStatus
    {
        Active = 0,
        Abandoned = 1,
        Ruins = 2
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum CultureStatus
    {
        Active = 0,
        Dormant = 1
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum PolityStatus
    {
        Active = 0,
        Historical = 1
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum RuleState
    {
        Active = 0,
        Settled = 1
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum SchoolStatus
    {
        Active = 0,
        Marginalized = 1,
        Historical = 2
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum HouseType
    {
        Academy = 0,
        Printshop = 1,
        Radio = 2
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum HouseState
    {
        Building = 0,
        Active = 1,
        Underground = 2,
        Seized = 3,
        Suspended = 4,
        Destroyed = 5
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum SchoolActionType
    {
        TongWenLecture = 0,
        ReverseLecture = 1,
        Conserve = 2,
        Translate = 3,
        Print = 4,
        Broadcast = 5
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum SchoolActionState
    {
        Queued = 0,
        Active = 1,
        Withdrawing = 2,
        Ended = 3
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum CanonRevisionState
    {
        Pending = 0,
        Completed = 1,
        Cancelled = 2
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum CommissionTypeCode
    {
        LecturingPermit = 0,
        LanguageDelegation = 1,
        MediaTrust = 2
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum SuppressionResponse
    {
        Comply = 0,
        GoUnderground = 1,
        Martyr = 2,
        Exile = 3
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum PlayerCommandType
    {
        BuildHouse = 0,
        StartAction = 1,
        StopAction = 2,
        ReviseCanon = 3,
        Lobby = 4,
        RespondAppointment = 5,
        RespondPressure = 6,
        SplitSchool = 7,
        // 8 曾为 ChangeDoctrine（学派改宗，v1.13 已去除，留空不复用）
        MergeSchool = 9,
        SkipYear = 10,
        ResolvePending = 11,
        RivalChallenge = 12,
        Develop = 13,
        Exclusive = 14,
        Compete = 15,
        /// <summary>v1.13：扩建院舍（书院→印坊→电台，1 行动点，工期 school.houseUpgradeYears）。</summary>
        UpgradeHouse = 16
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum DecisionClass
    {
        Open = 0,
        Mid = 1,
        High = 2
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum WarState
    {
        Active = 0,
        EndedByPeace = 1,
        EndedByCollapse = 2,
        EndedByTimeout = 3
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum TreatyType
    {
        Trade = 0,
        Culture = 1,
        Alliance = 2,
        Vassal = 3,
        PeaceClause = 4
    }
}
