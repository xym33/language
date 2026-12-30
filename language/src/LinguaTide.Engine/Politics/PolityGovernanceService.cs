using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Schools;

namespace LinguaTide.Engine.Politics
{
    /// <summary>
    /// v1.13：政权“语言治理账本”。
    /// 政权不再用固定 if-else 优先级决定做什么，而是对每个候选（镇压 / 委托 / 官学 / 正字法 / 传播 / 双语）
    /// 算“净收益 = 预期管控收益 − 预期代价”，取净收益最高且 &gt; 0 的一项；都不为正就什么都不做。
    ///
    /// 本类只负责“算账与选一个”，具体落地仍由 PoliticsYearService 里已有的 *Start* / 执行逻辑完成。
    /// </summary>
    public sealed class PolityGovernanceService
    {
        /// <summary>候选行为种类。</summary>
        public enum GovernanceKind
        {
            None = 0,
            Suppress = 1,
            Delegate = 2,
            OfficialSchool = 3,
            Orthography = 4,
            StateMedia = 5,
            Bilingual = 6
        }

        public sealed class Proposal
        {
            public GovernanceKind Kind;
            public double Net;
            public double Benefit;
            public double Cost;
            public int TargetSettlementId;
            public int TargetSchoolId;
            /// <summary>一句话解释（写给事件/日志，不暴露公式）。</summary>
            public string Why;
        }

        private readonly GameConfig _config;
        private readonly SchoolService _schools;

        public PolityGovernanceService(GameConfig config, SchoolService schools)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _schools = schools ?? throw new ArgumentNullException(nameof(schools));
        }

        /// <summary>
        /// 给一个政权算出所有可做候选的净收益，返回净收益最高且 &gt; 0 的那个（没有则 Kind=None）。
        /// 调用方（PoliticsYearService.Start...）拿到后再按原有落地逻辑执行。
        /// </summary>
        public Proposal Choose(WorldState world, Polity polity, int year,
            Func<Polity, PolityGovernanceService.Proposal> getSuppress,
            Func<Polity, PolityGovernanceService.Proposal> getDelegate,
            Func<Polity, PolityGovernanceService.Proposal> getOfficialSchool,
            Func<Polity, PolityGovernanceService.Proposal> getOrthography,
            Func<Polity, PolityGovernanceService.Proposal> getStateMedia,
            Func<Polity, PolityGovernanceService.Proposal> getBilingual)
        {
            var list = new List<Proposal>();
            AddIf(list, getSuppress, polity);
            AddIf(list, getDelegate, polity);
            AddIf(list, getOfficialSchool, polity);
            AddIf(list, getOrthography, polity);
            AddIf(list, getStateMedia, polity);
            AddIf(list, getBilingual, polity);
            if (list.Count == 0) return new Proposal { Kind = GovernanceKind.None };
            Proposal best = list.OrderByDescending(p => p.Net).ThenBy(p => (int)p.Kind).First();
            // 净收益必须为正才真的去做；否则政权“什么都不做”，这本身就是利益最优。
            if (best.Net <= 1e-6) return new Proposal { Kind = GovernanceKind.None, Net = best.Net, Why = "净收益不足，本年不行动" };
            return best;
        }

        private static void AddIf(List<Proposal> list, Func<Polity, Proposal> getter, Polity polity)
        {
            if (getter == null) return;
            Proposal p = getter(polity);
            if (p != null && p.Kind != GovernanceKind.None) list.Add(p);
        }

        // ============ 各项候选的“账目” ============

        /// <summary>
        /// v1.13 修复：该学派在该聚落是否正在运行“与官方标准冲突”的行动。
        /// 冲突行动 = 逆化讲学（把词形往回拉）、传抄/播送（扩散另一套标准范本）。
        /// 保育、顺化讲学、通译不算冲突：保育不改变别人的词形，顺化本身就在向官方标准靠。
        /// </summary>
        public static bool HasConflictingAction(WorldState world, int schoolId, int settlementId)
        {
            return world.SchoolActions.Any(a => a.SchoolId == schoolId && a.SettlementId == settlementId
                && (a.State == SchoolActionState.Active || a.State == SchoolActionState.Queued)
                && (a.Type == SchoolActionType.ReverseLecture
                    || a.Type == SchoolActionType.Print || a.Type == SchoolActionType.Broadcast));
        }

        /// <summary>
        /// 镇压：收益看“压下去能换回多少秩序”，代价看“正统性 + 民怨 + 被反弹风险”。
        /// v1.13 修复：原系数使“任何支持 ≥30 的学派都值得镇压”（收益 0.3+ vs 代价 0.03），
        /// 政权在开局第 5 年就把所有学派查封了 → 学派必定衰亡，国家学派/挑战/扩张全部失去前提。
        /// 现改为：小规模且名望低的学派压下去是净亏；只有“支持已成规模 / 与官方标准差得远”时才值得，
        /// 名望越高反弹越重（名望 80 的学派几乎压不动）。
        /// </summary>
        public double SuppressNet(WorldState world, Polity polity, School school, Settlement settle, out double benefit, out double cost)
        {
            double support = SupportInSettlement(world, school, settle.Id);
            double deviation = 1.0 - OfficialMatchRate(world, settle);
            // 收益：镇压消灭的是“有支持、且离官方标准有距离”的异议群体。
            // 支持不足 45 的小学派根本没有“异议规模”，压下去换不回秩序；
            // 与官方标准一致率越高（deviation 越小）收益越小，因为词形本就差不多。
            benefit = 0.008 * Math.Max(0.0, support - 45.0) * (0.5 + deviation);
            // 代价：正统性一次性支出 + 支持越大越招民怨 + 名望越高反弹越重 + 支持≥60 时执行还再扣正统性。
            cost = 0.08 + 0.0008 * support + 0.004 * Math.Max(0.0, school.Standing - 30.0)
                + (support >= 60 ? 0.04 : 0.0);
            return benefit - cost;
        }

        /// <summary>委托：收益看“该派能否低成本把低整合聚落拉起来”，代价看“舆论风险 + 给了该派合法身份”。</summary>
        public double DelegateNet(WorldState world, Polity polity, School school, Settlement settle, out double benefit, out double cost)
        {
            double integration = settle.LinguisticIntegration;
            // 收益：整合度越低，委托的边际收益越大；该派在此聚落支持越强、名望越高，越能真抬起来。
            benefit = 0.50 * Math.Max(0, 0.55 - integration) + 0.004 * school.Standing;
            // 代价：该派越强（名望高/支持大），政权越不放心把合法身份给它。
            cost = 0.02 + 0.0015 * Math.Max(0, school.Standing - 40) + 0.001 * SupportInSettlement(world, school, settle.Id);
            return benefit - cost;
        }

        /// <summary>官学：收益看“整合度低 + 与官方标准差距大”，代价看每年正统性成本。</summary>
        public double OfficialSchoolNet(WorldState world, Polity polity, Settlement settle, out double benefit, out double cost)
        {
            double match = OfficialMatchRate(world, settle);
            benefit = 0.40 * (1.0 - settle.LinguisticIntegration) + 0.30 * (1.0 - match);
            cost = 0.05; // 1.0 正统性/年
            return benefit - cost;
        }

        /// <summary>正字法：收益看全境差异度，代价看 2.0/年。</summary>
        public double OrthographyNet(WorldState world, Polity polity, out double benefit, out double cost)
        {
            var members = world.Settlements.Where(s => s.PolityId == polity.Id
                && s.Status == SettlementStatus.Active).ToList();
            if (members.Count == 0) { benefit = 0; cost = 1; return -1; }
            var standard = members.FirstOrDefault(s => s.Id == polity.OfficialStandardSettlementId);
            if (standard == null) { benefit = 0; cost = 1; return -1; }
            double avgMatch = members.Average(s => OfficialMatchRate(world, s, standard));
            benefit = 0.60 * (1.0 - avgMatch);
            cost = 0.08; // 2.0 正统性/年
            return benefit - cost;
        }

        /// <summary>官方传播：收益看“弱聚落数量”，代价 2.0/年。</summary>
        public double StateMediaNet(WorldState world, Polity polity, out double benefit, out double cost)
        {
            var members = world.Settlements.Where(s => s.PolityId == polity.Id
                && s.Status == SettlementStatus.Active).ToList();
            var standard = members.FirstOrDefault(s => s.Id == polity.OfficialStandardSettlementId);
            if (standard == null) { benefit = 0; cost = 1; return -1; }
            int weak = members.Count(s => OfficialMatchRate(world, s, standard) < 0.70);
            benefit = 0.08 * weak;
            cost = 0.08;
            return benefit - cost;
        }

        /// <summary>双语行政：收益看“低整合聚落”，代价 1.0/年。</summary>
        public double BilingualNet(WorldState world, Polity polity, Settlement settle, out double benefit, out double cost)
        {
            benefit = 0.60 * Math.Max(0, 0.55 - settle.LinguisticIntegration);
            cost = 0.05;
            return benefit - cost;
        }

        public static double SupportInSettlement(WorldState world, School school, int settlementId)
        {
            return world.SchoolSupports.Where(s => s.SchoolId == school.Id && s.SettlementId == settlementId)
                .Sum(s => s.Value);
        }

        public static double OfficialMatchRate(WorldState world, Settlement settlementUnit)
        {
            // v1.13 修复：原实现把“聚落与它自己”比较 → 永远返回 1.0，deviation 恒为 0。
            // 正确做法：与该聚落所属政权的官方标准源聚落比较。
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == settlementUnit.PolityId);
            Settlement standard = polity != null
                ? world.Settlements.FirstOrDefault(s => s.Id == polity.OfficialStandardSettlementId
                    && s.Status == SettlementStatus.Active)
                : null;
            if (standard == null) return 1.0;
            return OfficialMatchRate(world, settlementUnit, standard);
        }

        private static double OfficialMatchRate(WorldState world, Settlement settlementUnit, Settlement standard)
        {
            if (standard == null) return 1.0;
            var meanings = world.Meanings.Where(m => m.IsCore).Select(m => m.Id).ToList();
            if (meanings.Count == 0) return 1.0;
            int total = 0, match = 0;
            foreach (int meaningId in meanings)
            {
                var source = world.Lexicon.FirstOrDefault(e => e.SettlementId == standard.Id && e.MeaningId == meaningId);
                var current = world.Lexicon.FirstOrDefault(e => e.SettlementId == settlementUnit.Id && e.MeaningId == meaningId);
                if (source == null || current == null) continue;
                total++;
                if (source.CurrentForm == current.CurrentForm) match++;
            }
            return total == 0 ? 1.0 : match / (double)total;
        }
    }
}
