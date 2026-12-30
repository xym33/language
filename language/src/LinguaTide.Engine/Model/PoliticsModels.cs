using System.Collections.Generic;

namespace LinguaTide.Engine.Model
{
    public sealed class PolityRelation
    {
        public int PolityAId { get; set; }
        public int PolityBId { get; set; }
        public double Value { get; set; }
        public int? LastUpdatedYear { get; set; }
        public bool TradeAgreement { get; set; }
        public bool CultureAgreement { get; set; }
        public bool Alliance { get; set; }
    }

    public sealed class Treaty
    {
        public int Id { get; set; }
        public TreatyType Type { get; set; }
        public int PolityAId { get; set; }
        public int PolityBId { get; set; }
        public int StartYear { get; set; }
        public int EndYear { get; set; }
        public bool Active { get; set; } = true;
        public string TermsJson { get; set; }
        public string Source { get; set; }
    }

    public sealed class War
    {
        public int Id { get; set; }
        public int AttackerLeaderId { get; set; }
        public int DefenderLeaderId { get; set; }
        public int StartYear { get; set; }
        public int? EndYear { get; set; }
        public WarState State { get; set; } = WarState.Active;
        public double WarScore { get; set; }
        public string InitiativeSide { get; set; } = "Attacker";
        public int? LastBattleYear { get; set; }
        public string CasusBelli { get; set; }
        /// <summary>v1.12：和约结算的实际胜方/败方（仅被占或灭国的档写入）、结算标记（VASSAL/ANNEX/RETURN/CEDE…），供 WAR_ENDED 汇总结果。</summary>
        public int? DeclaredWinnerId { get; set; }
        public int? DeclaredLoserId { get; set; }
        public string DeclaredFlag { get; set; }
    }

    public sealed class WarParticipant
    {
        public int WarId { get; set; }
        public int PolityId { get; set; }
        public string Side { get; set; }
        public int JoinedYear { get; set; }
        public bool Active { get; set; } = true;
    }

    public sealed class Truce
    {
        public int Id { get; set; }
        public int PolityAId { get; set; }
        public int PolityBId { get; set; }
        public int StartYear { get; set; }
        public int EndYear { get; set; }
    }

    public sealed class CasusBelli
    {
        public int Id { get; set; }
        public int ClaimantPolityId { get; set; }
        public int TargetPolityId { get; set; }
        public string Type { get; set; }
        /// <summary>v1.12：宣称指向的聚落。</summary>
        public int? SettlementId { get; set; }
        public int CreatedYear { get; set; }
        public int? ExpiresYear { get; set; }
        public bool Active { get; set; } = true;
    }

    /// <summary>v1.6 7.5.6.3：战争评估用的敌方兵力情报缓存。</summary>
    public sealed class PolityIntel
    {
        public int PolityId { get; set; }
        public int TargetPolityId { get; set; }
        public int ObservedYear { get; set; }
        public double ObservedStrength { get; set; }
    }

    /// <summary>v1.6 4.5：当年迁移流水（在年度第 11 步统一做文化混合与迁移词形后清空）。</summary>
    public sealed class MigrationPending
    {
        public int FromSettlementId { get; set; }
        public int ToSettlementId { get; set; }
        public int Amount { get; set; }
        public string Kind { get; set; } = "OVERSPILL";
    }

    /// <summary>v1.6 7.5.4 和约语言/文化条款类型。</summary>
    public static class PeaceClauseKinds
    {
        public const string OpenSchool = "OPEN_SCHOOL";
        public const string LanguageAutonomy = "LANGUAGE_AUTONOMY";
        public const string CultureAutonomy = "CULTURE_AUTONOMY";
        public const string OpenTradeRoute = "OPEN_TRADE_ROUTE";
    }

    public sealed class PeaceClause
    {
        public string Kind { get; set; }
        /// <summary>v1.12：条款指向的聚落。</summary>
        public int? ClauseSettlementId { get; set; }
        public int? SchoolId { get; set; }
        public int? RouteId { get; set; }
    }

    /// <summary>PeaceClause 条约的 TermsJson 结构（PolityAId=战胜国，PolityBId=战败国）。</summary>
    public sealed class PeaceTerms
    {
        public int WinnerPolityId { get; set; }
        public int LoserPolityId { get; set; }
        public int StartYear { get; set; }
        public int EndYear { get; set; }
        public List<PeaceClause> Clauses { get; set; } = new List<PeaceClause>();
    }
}
