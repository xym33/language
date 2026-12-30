using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Schools
{
    /// <summary>
    /// v1.13：专属行为的“持续效果”读写服务。
    /// 专属行为以前只扣名望 + 写一条事件（空壳）；现在真正的效果（受保护聚落、互通加成、外来采纳抑制等）
    /// 全部以 <see cref="ExclusiveEffect"/> 存进 world.ExclusiveEffects，按年份到期失效，由语言层与年度结算消费。
    /// </summary>
    public static class ExclusiveEffectService
    {
        public const string ConserveGuard = "CONSERVE_GUARD";        // 聚落级：外来采纳倍率（× Value）
        public const string TranslatePairBonus = "TRANSLATE_BONUS";  // 聚落对：有效互通 +Value
        public const string HubTranslate = "HUB_TRANSLATE";          // 聚落级：与所有邻接聚落互通 +Value
        public const string StandardGuard = "STANDARD_GUARD";        // 聚落级：不被官方标准改写（锁定，按年）
        public const string IdentityBonus = "IDENTITY_BONUS";        // 聚落级：每年语言认同 +Value
        public const string IdentityDrain = "IDENTITY_DRAIN";        // 聚落级：每年语言认同 −Value
        public const string SupportBonus = "SUPPORT_BONUS";          // 聚落级：每年该派支持 +Value（以 TargetId 聚落, PartnerId 学派）
        public const string StandingBonus = "STANDING_BONUS";        // 学派级：每年名望 +Value（TargetId 学派）
        public const string PolityLegitimacyDrain = "LEGITIMACY_DRAIN"; // 政权级：每年正统性 −Value（TargetId 政权）

        /// <summary>加一条效果，返回其 Id（幂等：同 Kind+SchoolId+TargetId+PartnerId 存在则刷新到期年）。</summary>
        public static int Add(WorldState world, string kind, int schoolId, int targetId, int partnerId,
            double value, int startYear, int endYear)
        {
            if (world.ExclusiveEffects == null) world.ExclusiveEffects = new List<ExclusiveEffect>();
            var existing = world.ExclusiveEffects.FirstOrDefault(e => e.Kind == kind && e.SchoolId == schoolId
                && e.TargetId == targetId && e.PartnerId == partnerId);
            if (existing != null)
            {
                existing.Value = value;
                existing.StartYear = startYear;
                existing.EndYear = Math.Max(existing.EndYear, endYear);
                return existing.Id;
            }
            var effect = new ExclusiveEffect
            {
                Id = world.NextExclusiveEffectId++,
                Kind = kind,
                SchoolId = schoolId,
                TargetId = targetId,
                PartnerId = partnerId,
                Value = value,
                StartYear = startYear,
                EndYear = endYear
            };
            world.ExclusiveEffects.Add(effect);
            return effect.Id;
        }

        /// <summary>取某 Kind 在 year 仍有效的全部效果。</summary>
        public static List<ExclusiveEffect> Active(WorldState world, string kind, int year)
        {
            if (world.ExclusiveEffects == null) return new List<ExclusiveEffect>();
            return world.ExclusiveEffects.Where(e => e.Kind == kind && e.EndYear >= year).OrderBy(e => e.Id).ToList();
        }

        /// <summary>清理过期效果（每年调用一次，保持列表干净）。</summary>
        public static void Prune(WorldState world, int year)
        {
            if (world.ExclusiveEffects == null) return;
            world.ExclusiveEffects.RemoveAll(e => e.EndYear < year);
        }

        /// <summary>某聚落当前的外来采纳倍率（多条取最小值，最低 0.1）。</summary>
        public static double ForeignMultiplier(WorldState world, int settlementId, int year)
        {
            double mul = 1.0;
            foreach (var e in Active(world, ConserveGuard, year).Where(e => e.TargetId == settlementId))
                mul = Math.Min(mul, e.Value);
            return Math.Max(0.1, mul);
        }

        /// <summary>某聚落是否被“官学/标准锁定”（标准守护：不可被官方标准改写）。</summary>
        public static bool IsStandardGuarded(WorldState world, int settlementId, int year)
        {
            return Active(world, StandardGuard, year).Any(e => e.TargetId == settlementId);
        }

        /// <summary>某聚落对的语言认同年度增量（含专属效果）。</summary>
        public static double IdentityDelta(WorldState world, int settlementId, int year)
        {
            double delta = 0.0;
            foreach (var e in Active(world, IdentityBonus, year).Where(e => e.TargetId == settlementId))
                delta += e.Value;
            foreach (var e in Active(world, IdentityDrain, year).Where(e => e.TargetId == settlementId))
                delta -= e.Value;
            return delta;
        }

        /// <summary>
        /// v1.13：通译/双语类专属效果（对照词典、译经堂、双语学堂、通商译馆、广播译音）在以下情况失效：
        /// 相关聚落被封锁（通路断），或主办学派被该聚落所属政权镇压。
        /// </summary>
        private static bool TranslateEffectValid(WorldState world, ExclusiveEffect e, int year)
        {
            int endpointA, endpointB;
            if (e.Kind == TranslatePairBonus)
            {
                endpointA = e.TargetId;
                endpointB = e.PartnerId;
            }
            else if (e.Kind == HubTranslate)
            {
                endpointA = e.TargetId;
                endpointB = e.TargetId;
            }
            else return true;
            Settlement a = world.Settlements.FirstOrDefault(s => s.Id == endpointA);
            Settlement b = world.Settlements.FirstOrDefault(s => s.Id == endpointB);
            if (a == null || b == null || a.Status != SettlementStatus.Active || b.Status != SettlementStatus.Active)
                return false;
            if (a.IsBlockaded || b.IsBlockaded) return false;
            if (IsSuppressedByPolity(world, e.SchoolId, a.PolityId)) return false;
            if (IsSuppressedByPolity(world, e.SchoolId, b.PolityId)) return false;
            return true;
        }

        private static bool IsSuppressedByPolity(WorldState world, int schoolId, int polityId)
        {
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == polityId && p.Status == PolityStatus.Active);
            return polity != null && polity.SuppressedSchoolIds != null && polity.SuppressedSchoolIds.Contains(schoolId);
        }

        /// <summary>某对聚落的有效互通加成（含专属效果）。</summary>
        public static double TranslateBonusFor(WorldState world, int a, int b, int year)
        {
            double bonus = 0.0;
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            foreach (var e in Active(world, TranslatePairBonus, year))
            {
                int elo = Math.Min(e.TargetId, e.PartnerId), ehi = Math.Max(e.TargetId, e.PartnerId);
                if (elo == lo && ehi == hi && TranslateEffectValid(world, e, year))
                    bonus = Math.Max(bonus, e.Value);
            }
            // 枢纽：任一端是枢纽 → 与所有邻接聚落互通 +Value（这里按两端均有通路判断由调用方保证，简化：任一端是枢纽即计）
            foreach (var e in Active(world, HubTranslate, year))
            {
                if ((e.TargetId == a || e.TargetId == b) && TranslateEffectValid(world, e, year))
                    bonus = Math.Max(bonus, e.Value);
            }
            return bonus;
        }

        /// <summary>某政权每年正统性流失（专属效果，如刻石立碑）。</summary>
        public static double LegitimacyDrain(WorldState world, int polityId, int year)
        {
            return Active(world, PolityLegitimacyDrain, year).Where(e => e.TargetId == polityId).Sum(e => e.Value);
        }
    }
}
