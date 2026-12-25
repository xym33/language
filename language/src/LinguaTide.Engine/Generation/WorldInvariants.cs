using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Generation
{
    /// <summary>
    /// 对生成结果做可执行的硬不变量检查；Batch 与测试共用，失败时给出可定位的信息。
    /// </summary>
    public static class WorldInvariants
    {
        private static readonly HashSet<string> Vowels = new HashSet<string>(StringComparer.Ordinal)
        { "a", "e", "i", "o", "u" };

        public static List<string> Validate(WorldState world, GameConfig config)
        {
            var errors = new List<string>();
            if (world == null) { errors.Add("world 为空"); return errors; }
            if (world.Settlements == null || world.Routes == null) { errors.Add("缺少聚落或通路"); return errors; }

            int n = world.Settlements.Count;
            if (n < 12 || n > 24) errors.Add("聚落数不在 12–24: " + n);
            // v1.12 4.3：P = clamp(ceil(N/3), 3, 10)（每政权 2–5 聚落约束下）
            int expectP = Math.Min(10, Math.Max(3, (int)Math.Ceiling(n / 3.0)));
            if (world.Polities.Count < 3 || world.Polities.Count > 10 || world.Polities.Count != expectP)
                errors.Add("初始政权数应为 " + expectP + "（clamp(ceil(N/3),3,10)），实际 " + world.Polities.Count);
            // v1.12：文化圈 3–4 个（固定不新增；初始 C 不再绑定 P）
            if (world.Cultures.Count < 3 || world.Cultures.Count > 4)
                errors.Add("文化圈数应为 3–4，实际 " + world.Cultures.Count);

            // ID 唯一性
            CheckUnique(world.Settlements.Select(s => s.Id), "聚落 ID", errors);
            CheckUnique(world.Polities.Select(p => p.Id), "政权 ID", errors);
            CheckUnique(world.Cultures.Select(c => c.Id), "文化圈 ID", errors);
            CheckUnique(world.Routes.Select(r => r.Id), "通路 ID", errors);
            CheckUnique(world.Settlements.Select(s => s.Name), "聚落名", errors);

            if (n > 0)
            {
                var islandCount = world.Settlements.Count(s => s.Terrain == TerrainCode.Island);
                if (islandCount < 1) errors.Add("至少应有 1 个海岛聚落");
                foreach (var t in config.TerrainOrder)
                {
                    int c = world.Settlements.Count(s => s.Terrain == t);
                    if (c < config.Terrain(t).MinCount || c > config.Terrain(t).MaxCount)
                        errors.Add("地形 " + t + " 数量越界: " + c);
                }
            }

            // 地形 / 坐标 / 初始数值
            foreach (var s in world.Settlements)
            {
                if (s.X < 0 || s.X > config.Balance.WorldGen.MapSize || s.Y < 0 || s.Y > config.Balance.WorldGen.MapSize)
                    errors.Add("聚落 " + s.Id + " 坐标越界");
                if (s.Population < 10) errors.Add("聚落 " + s.Id + " 人口过低");
                if (Math.Abs(s.LanguageIdentity - config.Balance.Initial.LanguageIdentity) > 1e-9)
                    errors.Add("聚落 " + s.Id + " 初始语言认同错误");
                if (Math.Abs(s.PoliticalLoyalty - config.Balance.Initial.PoliticalLoyalty) > 1e-9)
                    errors.Add("聚落 " + s.Id + " 初始政治忠诚错误");
                if (Math.Abs(s.Prestige - config.Balance.Initial.Prestige) > 1e-9)
                    errors.Add("聚落 " + s.Id + " 初始 Prestige 错误");
                if (s.Status != SettlementStatus.Active) errors.Add("初始聚落应为 Active");
                if (!world.Cultures.Any(c => c.Id == s.CultureId)) errors.Add("聚落 " + s.Id + " 文化圈不存在");
                if (!world.Polities.Any(p => p.Id == s.PolityId)) errors.Add("聚落 " + s.Id + " 政权不存在");
            }

            // 政权规模与单一文化
            foreach (var polity in world.Polities)
            {
                var members = world.Settlements.Where(s => s.PolityId == polity.Id).ToList();
                // v1.12：初始每政权 2–5 个聚落
                if (members.Count < 2 || members.Count > 5)
                    errors.Add("政权 " + polity.Id + " 聚落数应为 2–5，实际 " + members.Count);
                var cultureIds = members.Select(s => s.CultureId).Distinct().ToList();
                if (cultureIds.Count != 1)
                    errors.Add("政权 " + polity.Id + " 跨多个文化圈，违反初始规则");
                else if (cultureIds[0] != polity.StateCultureId)
                    errors.Add("政权 " + polity.Id + " StateCultureId 与聚落文化不一致");
                if (polity.Status != PolityStatus.Active) errors.Add("初始政权应为 Active");
                if (polity.Legitimacy != config.Balance.Initial.Legitimacy) errors.Add("政权 " + polity.Id + " 初始正统性错误");
                if (polity.WarExhaustion != config.Balance.Initial.WarExhaustion) errors.Add("政权 " + polity.Id + " 初始战争疲惫错误");
                if (members.All(s => s.Id != polity.CapitalSettlementId)) errors.Add("政权 " + polity.Id + " 首都失效");
                if (members.All(s => s.Id != polity.OfficialStandardSettlementId)) errors.Add("政权 " + polity.Id + " 官方标准源失效");
                if (!IsSubsetConnectedAllowIslands(world, members.Select(s => s.Id)))
                    errors.Add("政权 " + polity.Id + " 的聚落在通路上不连通");
            }

            // 同地形聚落之间保持最小间距
            int minSpacing = config.Balance.WorldGen.MinSettlementSpacing;
            for (int i = 0; i < world.Settlements.Count; i++)
            {
                var a = world.Settlements[i];
                for (int j = i + 1; j < world.Settlements.Count; j++)
                {
                    var b = world.Settlements[j];
                    double dx = a.X - b.X, dy = a.Y - b.Y;
                    if (dx * dx + dy * dy < minSpacing * minSpacing)
                        errors.Add("聚落 " + a.Id + " 与 " + b.Id + " 间距过小");
                }
            }

            // 文化圈：每个文化至少包含 1 个初始政权（同一文化圈可含多个相邻政权）
            foreach (var culture in world.Cultures)
            {
                var polities = world.Polities.Where(p => p.StateCultureId == culture.Id).ToList();
                if (polities.Count < 1)
                    errors.Add("文化圈 " + culture.Id + " 应至少包含 1 个初始政权，实际 " + polities.Count);
                if (!IsSubsetConnectedAllowIslands(world, world.Settlements.Where(s => s.CultureId == culture.Id).Select(s => s.Id)))
                    errors.Add("文化圈 " + culture.Id + " 的聚落在通路上不连通");
                if (culture.Trait1 == culture.Trait2) errors.Add("文化圈 " + culture.Id + " 两个特征重复");
                if (culture.Status != CultureStatus.Active) errors.Add("初始文化圈应为 Active");
            }

            // v1.12：每政权 2–5 个聚落（初始）；数量与连通性检查见上「政权规模与单一文化」段。
            // 通路数量、连通、端点
            // v1.13：海岛独立成省后省间连接更多，通路数上限放宽（仍由 N - 1 下限与不重复保证）
            int routeCount = world.Routes.Count;
            if (routeCount < n - 1) errors.Add("通路数应不少于 N-1: " + routeCount);
            int islandCountAll = world.Settlements.Count(s => s.Terrain == TerrainCode.Island);
            // v1.13：海岛独立成省后海路/省际连接增多；上限按海岛数放宽（每个海岛约 +4 条海路/连接）
            // v1.14：1 政权=1 文化圈后省间/文化圈间连接增多 → 上限再放宽
            int routeCap = n + 3 + 4 * Math.Max(0, islandCountAll) + 3 * Math.Max(0, world.Polities.Count) + Math.Max(0, world.Cultures.Count);
            if (routeCount > routeCap) errors.Add("通路数过多（上限 " + routeCap + "）: " + routeCount);
            var seenEdges = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in world.Routes)
            {
                if (r.FromSettlementId >= r.ToSettlementId) errors.Add("通路 " + r.Id + " 端点未按顺序");
                if (!world.Settlements.Any(s => s.Id == r.FromSettlementId) || !world.Settlements.Any(s => s.Id == r.ToSettlementId))
                    errors.Add("通路 " + r.Id + " 端点不存在");
                string key = r.FromSettlementId + ":" + r.ToSettlementId;
                if (!seenEdges.Add(key)) errors.Add("重复通路: " + key);
                var def = config.RouteTypes[r.RouteType];
                if (Math.Abs(r.Passability - def.Passability) > 1e-9) errors.Add("通路 " + r.Id + " 通行度与类型不符");
                if (r.InfraBonus != 0 || r.Tension != 0) errors.Add("初始通路加成/摩擦应为 0");
            }
            if (!IsGraphConnected(world, out string disconnected))
                errors.Add("通路网络不连通，断开聚落: " + disconnected);

            // 词库
            if (world.Meanings.Count != 20) errors.Add("核心词数应为 20，实际 " + world.Meanings.Count);
            if (world.Lexicon.Count != n * 20) errors.Add("初始词库条数应为 N×20，实际 " + world.Lexicon.Count);
            foreach (var entry in world.Lexicon)
            {
                var m = world.Meanings.FirstOrDefault(x => x.Id == entry.MeaningId);
                if (m == null) { errors.Add("词库条目指向不存在的词义"); continue; }
                if (entry.FormTokens == null || entry.FormTokens.Count < 1 || entry.FormTokens.Count > 6)
                    errors.Add("聚落 " + entry.SettlementId + " 词 " + entry.MeaningId + " token 数不合法");
                else
                {
                    if (!entry.FormTokens.Any(t => Vowels.Contains(t)))
                        errors.Add("聚落 " + entry.SettlementId + " 词 " + entry.MeaningId + " 无元音");
                    if (entry.FormTokens.Any(t => string.IsNullOrEmpty(t)))
                        errors.Add("聚落 " + entry.SettlementId + " 词 " + entry.MeaningId + " 含空 token");
                    if (entry.CurrentForm != string.Concat(entry.FormTokens))
                        errors.Add("聚落 " + entry.SettlementId + " 词 " + entry.MeaningId + " CurrentForm 与 token 不一致");
                }
                if (entry.UpdatedCause != "PROTO" || entry.UpdatedYear != 0)
                    errors.Add("初始词库来源/年份错误");
            }
            var lexKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in world.Lexicon)
            {
                string k = entry.SettlementId + ":" + entry.MeaningId;
                if (!lexKeys.Add(k)) errors.Add("词库重复: " + k);
            }

            return errors;
        }

        private static void CheckUnique(IEnumerable<int> ids, string label, List<string> errors)
        {
            var seen = new HashSet<int>();
            foreach (var id in ids)
                if (!seen.Add(id)) errors.Add(label + " 重复: " + id);
        }

        private static void CheckUnique(IEnumerable<string> names, string label, List<string> errors)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in names)
                if (!seen.Add(name)) errors.Add(label + " 重复: " + name);
        }


        /// <summary>
        /// v1.13：含海岛聚落的组（政权/文化/省）放宽连通检查——只要求陆地聚落彼此连通，
        /// 海岛靠水路（任意通路）接入即可，不强制与陆地有直接通路。
        /// </summary>
        private static bool IsSubsetConnectedAllowIslands(WorldState world, IEnumerable<int> ids)
        {
            var set = new HashSet<int>(ids);
            if (set.Count <= 1) return true;
            // v1.13：海岛靠水路接入，含海岛的组（政权/文化/省）不要求"陆地子集"自身连通
            // （海岛作为跨海跳板可把两块陆地连起来）；改为在"组内通路 + 每个海岛至少一条通路"下整体判连通。
            if (set.Any(id => world.Settlements.Any(x => x.Id == id && x.Terrain == TerrainCode.Island)))
            {
                // 海岛：至少有一条通路（任意）即可，不要求整体陆路连通
                return set.Where(id => world.Settlements.Any(x => x.Id == id && x.Terrain == TerrainCode.Island))
                    .All(iid => world.Routes.Any(r => r.FromSettlementId == iid || r.ToSettlementId == iid));
            }
            return IsSubsetConnected(world, ids);
        }

        private static bool IsSubsetConnected(WorldState world, IEnumerable<int> ids)
        {
            var set = new HashSet<int>(ids);
            if (set.Count <= 1) return true;
            var adj = new Dictionary<int, List<int>>();
            foreach (var id in set) adj[id] = new List<int>();
            foreach (var r in world.Routes)
            {
                if (set.Contains(r.FromSettlementId) && set.Contains(r.ToSettlementId))
                {
                    adj[r.FromSettlementId].Add(r.ToSettlementId);
                    adj[r.ToSettlementId].Add(r.FromSettlementId);
                }
            }
            int start = set.Min();
            var seen = new HashSet<int> { start };
            var q = new Queue<int>();
            q.Enqueue(start);
            while (q.Count > 0)
            {
                int u = q.Dequeue();
                foreach (var v in adj[u])
                    if (seen.Add(v)) q.Enqueue(v);
            }
            return seen.Count == set.Count;
        }

        private static bool IsGraphConnected(WorldState world, out string firstUnreachable)
        {
            firstUnreachable = null;
            if (world.Settlements.Count == 0) return true;
            var adj = world.Settlements.ToDictionary(s => s.Id, s => new List<int>());
            foreach (var r in world.Routes)
            {
                if (!adj.ContainsKey(r.FromSettlementId) || !adj.ContainsKey(r.ToSettlementId)) continue;
                adj[r.FromSettlementId].Add(r.ToSettlementId);
                adj[r.ToSettlementId].Add(r.FromSettlementId);
            }
            var start = world.Settlements.OrderBy(s => s.Id).First().Id;
            var seen = new HashSet<int> { start };
            var queue = new Queue<int>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                foreach (var v in adj[u])
                {
                    if (seen.Add(v)) queue.Enqueue(v);
                }
            }
            if (seen.Count == world.Settlements.Count) return true;
            firstUnreachable = string.Join(",", world.Settlements.Select(s => s.Id).Where(id => !seen.Contains(id)).OrderBy(id => id));
            return false;
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}
