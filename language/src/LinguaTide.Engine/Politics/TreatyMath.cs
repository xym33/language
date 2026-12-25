using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Model;
using Newtonsoft.Json;

namespace LinguaTide.Engine.Politics
{
    /// <summary>
    /// v1.6 7.2 / 7.5.4 条约倍率与和约条款查询（语言层与政治层共用）。
    /// 方向约定：source 为来源（传播/借出方），target 为目标（接收方）；宗主→附庸 ×1.2 仅在该方向生效。
    /// v1.12：和约条款的“某地”为聚落（PeaceClause.ClauseSettlementId）。
    /// </summary>
    public static class TreatyMath
    {
        public static string Serialize(PeaceTerms terms)
        {
            return JsonConvert.SerializeObject(terms);
        }

        public static PeaceTerms Parse(Treaty treaty)
        {
            if (treaty == null || string.IsNullOrWhiteSpace(treaty.TermsJson)) return null;
            try
            {
                return JsonConvert.DeserializeObject<PeaceTerms>(treaty.TermsJson);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static IEnumerable<Treaty> ActiveClauseTreaties(WorldState world, int year)
        {
            if (world == null || world.Treaties == null) return Enumerable.Empty<Treaty>();
            return world.Treaties.Where(t => t != null && t.Active && t.Type == TreatyType.PeaceClause
                && t.EndYear > year).OrderBy(t => t.Id);
        }

        public static bool HasActiveClause(WorldState world, string kind, Func<PeaceClause, bool> match, int year)
        {
            foreach (var treaty in ActiveClauseTreaties(world, year))
            {
                var terms = Parse(treaty);
                if (terms == null || terms.EndYear <= year || terms.Clauses == null) continue;
                if (terms.Clauses.Any(c => c != null && c.Kind == kind && match(c))) return true;
            }
            return false;
        }

        /// <summary>v1.12：和平条款按聚落判定（ClauseSettlementId 取聚落 ID）。</summary>
        public static bool HasLanguageAutonomy(WorldState world, int settlementId, int year)
        {
            return HasActiveClause(world, PeaceClauseKinds.LanguageAutonomy,
                c => c.ClauseSettlementId == settlementId, year);
        }

        public static bool HasCultureAutonomy(WorldState world, int settlementId, int year)
        {
            return HasActiveClause(world, PeaceClauseKinds.CultureAutonomy,
                c => c.ClauseSettlementId == settlementId, year);
        }

        public static bool HasOpenTradeRoute(WorldState world, int routeId, int year)
        {
            return HasActiveClause(world, PeaceClauseKinds.OpenTradeRoute,
                c => c.RouteId == routeId, year);
        }

        /// <summary>战败国在开放官学条款有效期内不得镇压被保护的学派。</summary>
        public static bool HasOpenSchoolObligation(WorldState world, int polityId, int schoolId, int year)
        {
            foreach (var treaty in ActiveClauseTreaties(world, year))
            {
                var terms = Parse(treaty);
                if (terms == null || terms.EndYear <= year || terms.LoserPolityId != polityId) continue;
                if (terms.Clauses != null && terms.Clauses.Any(c => c != null
                    && c.Kind == PeaceClauseKinds.OpenSchool && c.SchoolId == schoolId)) return true;
            }
            return false;
        }

        // ---------- 条约倍率（7.2） ----------

        public static bool IsVassalOf(WorldState world, int vassalId, int overlordId)
        {
            if (vassalId <= 0 || overlordId <= 0 || vassalId == overlordId) return false;
            Polity vassal = world.Polities.FirstOrDefault(p => p.Id == vassalId);
            return vassal != null && vassal.Status == PolityStatus.Active && vassal.OverlordPolityId == overlordId;
        }

        private static PolityRelation FindRelation(WorldState world, int a, int b)
        {
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            return world.PolityRelations.FirstOrDefault(r => r.PolityAId == lo && r.PolityBId == hi);
        }

        public static bool HasTradeAgreement(WorldState world, int a, int b)
        {
            if (a <= 0 || b <= 0 || a == b) return false;
            var relation = FindRelation(world, a, b);
            if (relation != null && relation.TradeAgreement) return true;
            return world.Treaties.Any(t => t.Active && t.Type == TreatyType.Trade
                && ((t.PolityAId == a && t.PolityBId == b) || (t.PolityAId == b && t.PolityBId == a)));
        }

        public static bool HasCultureAgreement(WorldState world, int a, int b)
        {
            if (a <= 0 || b <= 0 || a == b) return false;
            var relation = FindRelation(world, a, b);
            if (relation != null && relation.CultureAgreement) return true;
            return world.Treaties.Any(t => t.Active && t.Type == TreatyType.Culture
                && ((t.PolityAId == a && t.PolityBId == b) || (t.PolityAId == b && t.PolityBId == a)));
        }

        /// <summary>5.4 音变规则扩散：文化协定 ×1.2；来源为宗主、目标为附庸 ×1.2。</summary>
        public static double RuleSpread(WorldState world, int sourcePolityId, int targetPolityId)
        {
            if (sourcePolityId <= 0 || targetPolityId <= 0 || sourcePolityId == targetPolityId) return 1.0;
            double factor = 1.0;
            if (HasCultureAgreement(world, sourcePolityId, targetPolityId)) factor *= 1.2;
            if (IsVassalOf(world, targetPolityId, sourcePolityId)) factor *= 1.2;
            return factor;
        }

        /// <summary>5.5 借词：互市 ×1.2 × 文化协定 ×1.2 × 宗主对附庸 ×1.2。</summary>
        public static double Borrow(WorldState world, int sourcePolityId, int targetPolityId)
        {
            if (sourcePolityId <= 0 || targetPolityId <= 0 || sourcePolityId == targetPolityId) return 1.0;
            double factor = 1.0;
            if (HasTradeAgreement(world, sourcePolityId, targetPolityId)) factor *= 1.2;
            if (HasCultureAgreement(world, sourcePolityId, targetPolityId)) factor *= 1.2;
            if (IsVassalOf(world, targetPolityId, sourcePolityId)) factor *= 1.2;
            return factor;
        }

        /// <summary>6.4 传抄/播送与官方传播：文化协定 ×1.2；宗主对附庸 ×1.2。</summary>
        public static double Transmission(WorldState world, int sourcePolityId, int targetPolityId)
        {
            return RuleSpread(world, sourcePolityId, targetPolityId);
        }
    }
}
