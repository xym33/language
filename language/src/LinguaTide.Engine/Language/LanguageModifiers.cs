using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Language
{
    /// <summary>
    /// 由学派行动、政权语言行政、战争、封锁、正字法、复兴反弹期等注入的年度修正。
    /// P2（A0）全部取默认值（1.0 / 无标准行动 / 无锁定），后续阶段只填这个对象，不改语言内核。
    /// </summary>
    public sealed class LanguageModifiers
    {
        /// <summary>聚落级新规则获得倍率（顺化/逆化×0.3、保育×1.5、官学×0.3 等）。未列出一律 1.0。</summary>
        public Dictionary<int, double> InnovationMultiplier { get; } = new Dictionary<int, double>();

        /// <summary>聚落级外来采纳倍率（保育×0.4、复兴反弹×0.3、战时×0.5 等），作用于借词与规则传播。</summary>
        public Dictionary<int, double> ForeignAdoptionMultiplier { get; } = new Dictionary<int, double>();

        /// <summary>该聚落是否处于“存在生效标准化行动”的状态，用于方言复兴触发判定。</summary>
        public HashSet<int> StandardizationSettlements { get; } = new HashSet<int>();

        /// <summary>被政权封锁的聚落：新规则获得 ×2.5（5.3 封锁修正），C_eff 政治系数为 0 由 PoliticalCoefficient 提供。</summary>
        public HashSet<int> BlockadedSettlements { get; } = new HashSet<int>();

        /// <summary>聚落级语言认同年度增量（学派行动、政权行政等注入；地形自然回复由引擎内置）。</summary>
        public Dictionary<int, double> IdentityDelta { get; } = new Dictionary<int, double>();

        public double IdentityDeltaFor(int settlementId)
        {
            double v;
            return IdentityDelta.TryGetValue(settlementId, out v) ? v : 0.0;
        }

        /// <summary>可选锁定查询：正字法/词典锁定的词不接受音变、借词；两项都返回 true。</summary>
        public Func<int, int, bool> IsLocked { get; set; }

        /// <summary>可选通路政治系数覆盖；P2/A0 默认同政权 1.0、异政权和平 0.6。</summary>
        public Func<WorldState, Route, double> PoliticalCoefficient { get; set; }

        /// <summary>可选条约倍率覆盖（互市/文化协定/宗主附庸）；默认 1.0。</summary>
        public Func<WorldState, Route, double> TreatyMultiplier { get; set; }

        /// <summary>可选方向性条约倍率（5.4 规则扩散：文化协定 ×1.2、宗主→附庸 ×1.2），参数为来源聚落与目标聚落。</summary>
        public Func<WorldState, Settlement, Settlement, double> SpreadTreatyMultiplier { get; set; }

        /// <summary>可选方向性条约倍率（5.5 借词：互市 ×1.2 × 文化协定 ×1.2 × 宗主→附庸 ×1.2）。</summary>
        public Func<WorldState, Settlement, Settlement, double> BorrowTreatyMultiplier { get; set; }

        public double InnovationFor(int settlementId)
        {
            double v;
            return InnovationMultiplier.TryGetValue(settlementId, out v) ? v : 1.0;
        }

        public double ForeignAdoptionFor(int settlementId)
        {
            double v;
            return ForeignAdoptionMultiplier.TryGetValue(settlementId, out v) ? v : 1.0;
        }

        public bool IsMeaningLocked(int settlementId, int meaningId)
        {
            return IsLocked != null && IsLocked(settlementId, meaningId);
        }

        public double PoliticalCoefficientFor(WorldState world, Route route)
        {
            return PoliticalCoefficient != null
                ? PoliticalCoefficient(world, route)
                : LanguageMath.DefaultPoliticalCoefficient(world, route);
        }

        public double TreatyMultiplierFor(WorldState world, Route route)
        {
            return TreatyMultiplier != null ? TreatyMultiplier(world, route) : 1.0;
        }

        public double SpreadTreatyFor(WorldState world, Settlement source, Settlement target)
        {
            if (SpreadTreatyMultiplier != null) return SpreadTreatyMultiplier(world, source, target);
            Route route = FindRoute(world, source.Id, target.Id);
            return route != null ? TreatyMultiplierFor(world, route) : 1.0;
        }

        public double BorrowTreatyFor(WorldState world, Settlement source, Settlement target)
        {
            if (BorrowTreatyMultiplier != null) return BorrowTreatyMultiplier(world, source, target);
            Route route = FindRoute(world, source.Id, target.Id);
            return route != null ? TreatyMultiplierFor(world, route) : 1.0;
        }

        private static Route FindRoute(WorldState world, int a, int b)
        {
            return world.Routes.FirstOrDefault(r =>
                (r.FromSettlementId == a && r.ToSettlementId == b)
                || (r.FromSettlementId == b && r.ToSettlementId == a));
        }

        /// <summary>为单年管线复制一份修正对象，避免跨年累积字典。</summary>
        public LanguageModifiers Clone()
        {
            var clone = new LanguageModifiers
            {
                IsLocked = IsLocked,
                PoliticalCoefficient = PoliticalCoefficient,
                TreatyMultiplier = TreatyMultiplier,
                SpreadTreatyMultiplier = SpreadTreatyMultiplier,
                BorrowTreatyMultiplier = BorrowTreatyMultiplier
            };
            foreach (var kv in InnovationMultiplier) clone.InnovationMultiplier[kv.Key] = kv.Value;
            foreach (var kv in ForeignAdoptionMultiplier) clone.ForeignAdoptionMultiplier[kv.Key] = kv.Value;
            clone.StandardizationSettlements.UnionWith(StandardizationSettlements);
            clone.BlockadedSettlements.UnionWith(BlockadedSettlements);
            foreach (var kv in IdentityDelta) clone.IdentityDelta[kv.Key] = kv.Value;
            return clone;
        }
    }
}
