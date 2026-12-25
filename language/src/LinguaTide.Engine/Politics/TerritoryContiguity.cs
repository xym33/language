using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Politics
{
    /// <summary>
    /// v1.13 领土连续性约束：一个政权的聚落集合必须在通路上连通（没有"飞地"分块）。
    /// 用于世界生成的分省/分国、新建聚落选址等需要"落点属于本政权连续领土"的场合。
    /// </summary>
    public static class TerritoryContiguity
    {
        /// <summary>给定聚落集合（子集）在通路上是否连通（只用两端都在集合内的通路）。</summary>
        public static bool IsConnected(WorldState world, IEnumerable<int> settlementIds)
        {
            var set = new HashSet<int>(settlementIds);
            if (set.Count <= 1) return true;
            var adj = new Dictionary<int, List<int>>();
            foreach (int id in set) adj[id] = new List<int>();
            foreach (var r in world.Routes)
            {
                if (!set.Contains(r.FromSettlementId) || !set.Contains(r.ToSettlementId)) continue;
                if (r.DisabledUntilYear.HasValue && r.DisabledUntilYear.Value >= 9999) continue;
                adj[r.FromSettlementId].Add(r.ToSettlementId);
                adj[r.ToSettlementId].Add(r.FromSettlementId);
            }
            var seen = new HashSet<int> { set.Min() };
            var queue = new Queue<int>();
            queue.Enqueue(set.Min());
            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                foreach (int v in adj[u])
                    if (seen.Add(v)) queue.Enqueue(v);
            }
            return seen.Count == set.Count;
        }

        /// <summary>在候选聚落中，挑一个"接到指定连接集合"后仍保持连通的最小代价点（考虑位置+地形通行度）。</summary>
        public static int PickCheapestAttach(int newSettlementId, IList<int> connectionIds,
            Dictionary<int, Settlement> settlements, Func<Settlement, Settlement, double> cost)
        {
            int best = -1;
            double bestCost = double.MaxValue;
            foreach (int attach in connectionIds)
            {
                if (!settlements.TryGetValue(attach, out Settlement a)) continue;
                if (!settlements.TryGetValue(newSettlementId, out Settlement b)) continue;
                double c = cost != null ? cost(a, b) : Distance(a, b);
                if (c < bestCost - 1e-9 || (Math.Abs(c - bestCost) <= 1e-9 && (best < 0 || attach < best)))
                {
                    bestCost = c;
                    best = attach;
                }
            }
            return best;
        }

        public static double Distance(Settlement a, Settlement b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }
}
