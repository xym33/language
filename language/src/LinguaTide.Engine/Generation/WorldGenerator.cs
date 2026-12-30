using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Generation
{
    /// <summary>
    /// 按 v1.5 §4 生成一个完整初始世界。只从当前世界线种子派生随机，不使用任何系统随机源。
    /// </summary>
    public sealed class WorldGenerator
    {
        private const string Stage = "WORLD_GEN";
        private readonly GameConfig _config;
        private readonly BalanceConfig _balance;
        private readonly WorldGenConf _gen;
        private readonly InitialValuesConf _initial;

        public WorldGenerator(GameConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _balance = config.Balance;
            _gen = _balance.WorldGen;
            _initial = _balance.Initial;
        }

        public WorldState Generate(string worldlineSeed, string worldlineId = null)
        {
            if (string.IsNullOrWhiteSpace(worldlineSeed))
                throw new ArgumentException("必须提供当前世界线种子", nameof(worldlineSeed));

            var world = new WorldState
            {
                SchemaVersion = _balance.SchemaVersion ?? "1.5",
                Seed = worldlineSeed,
                WorldId = "world-" + ShortSeed(worldlineSeed),
                WorldlineId = string.IsNullOrWhiteSpace(worldlineId) ? "wl-" + ShortSeed(worldlineSeed) + "-0" : worldlineId,
                Year = 0,
                Era = Era.Oral
            };

            // v1.13：先生成地形疆域（6 种地形 + 无人区），再按"落点位置"放置聚落并决定地形。
            var terrainWorld = GenerateTerrainWorld(worldlineSeed);
            world.Terrain = terrainWorld;
            var counts = SampleTerrainCounts(worldlineSeed, terrainWorld);
            var settlements = CreateSettlements(world, counts, terrainWorld, worldlineSeed);
            world.Settlements = settlements;
            world.NextSettlementId = settlements.Count + 1;

            BuildPolitiesAndCultures(world, worldlineSeed);

            world.Routes = BuildRoutes(world, worldlineSeed);
            world.NextRouteId = world.Routes.Count > 0 ? world.Routes.Max(r => r.Id) + 1 : 1;
            UpdateSettlementIntegrations(world);

            InitializeMeaningsAndLexicon(world);
            // v1.12：初始互通度按"政权内≈85 / 圈内≈60 / 跨文化≈40"生成，交通度随词库刷新。
            UpdateSettlementIntegrations(world);

            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = 0,
                EventType = "WORLD_GEN",
                Title = "世界生成",
                Description = string.Format("初始聚落 {0} 个，文化圈 {1} 个，政权 {2} 个，通路 {3} 条。",
                    world.Settlements.Count, world.Cultures.Count, world.Polities.Count, world.Routes.Count),
                PayloadJson = null
            });

            var errors = WorldInvariants.Validate(world, _config);
            if (errors.Count > 0)
                throw new InvalidOperationException("世界生成违反不变量: " + string.Join("; ", errors));
            return world;
        }

        private string ShortSeed(string seed)
        {
            var cleaned = new string(seed.Where(char.IsLetterOrDigit).ToArray());
            if (cleaned.Length == 0) cleaned = HashRng.HashKey(seed).ToString("x16");
            return cleaned.Length <= 8 ? cleaned : cleaned.Substring(0, 8);
        }

        private Dictionary<TerrainCode, int> SampleTerrainCounts(string seed, TerrainWorld tw)
        {
            var counts = new Dictionary<TerrainCode, int>();
            // 每个地形可容纳的聚落数上限：该地形疆域面积能放下的格子数 / 期望占地。
            double maxArea = 1.0;
            foreach (var t in _config.TerrainOrder)
            {
                double a = tw.CellCounts.ContainsKey(t.ToString()) ? tw.CellCounts[t.ToString()] : 0;
                if (a > maxArea) maxArea = a;
            }
            int cellSize = Math.Max(1, tw.CellSize);
            double perSettle = Math.Pow(Math.Max(1, _gen.MinSettlementSpacing), 2) / Math.Max(1, cellSize * cellSize);
            foreach (var terrain in _config.TerrainOrder)
            {
                var def = _config.Terrain(terrain);
                var rng = new RandStream(seed, Stage, "poisson:" + terrain);
                int n = SamplePoisson(rng, def.Lambda);
                if (n < def.MinCount) n = def.MinCount;
                if (n > def.MaxCount) n = def.MaxCount;
                double area = tw.CellCounts.ContainsKey(terrain.ToString()) ? tw.CellCounts[terrain.ToString()] : 0;
                int capByArea = (int)Math.Floor(area / Math.Max(1.0, perSettle)) + 1;
                if (n > capByArea) n = capByArea;
                // 区域面积不足以容纳下限时（例如海岛区很小时），以下限为准并让步高代价补充。
                if (n < def.MinCount) n = def.MinCount;
                if (n < 0) n = 0;
                counts[terrain] = n;
            }

            int total = counts.Values.Sum();
            int topupIndex = 0;
            while (total < _gen.MinSettlements)
            {
                var candidates = _config.TerrainOrder
                    .Where(t => counts[t] < _config.Terrain(t).MaxCount)
                    .ToList();
                if (candidates.Count == 0) break;
                double weightSum = candidates.Sum(t => _config.Terrain(t).Lambda);
                var rng = new RandStream(seed, Stage, "topup:" + topupIndex++);
                double pick = rng.Next() * weightSum;
                TerrainCode chosen = candidates[candidates.Count - 1];
                double acc = 0.0;
                foreach (var t in candidates)
                {
                    acc += _config.Terrain(t).Lambda;
                    if (pick < acc) { chosen = t; break; }
                }
                counts[chosen]++;
                total++;
            }

            while (total > _gen.MaxSettlements)
            {
                TerrainCode chosen = TerrainCode.Plain;
                int bestCount = -1;
                foreach (var t in _config.TerrainOrder)
                {
                    if (counts[t] <= _config.Terrain(t).MinCount) continue;
                    if (counts[t] > bestCount)
                    {
                        bestCount = counts[t];
                        chosen = t;
                    }
                }
                if (bestCount < 0) break;
                counts[chosen]--;
                total--;
            }
            return counts;
        }

        private static int SamplePoisson(RandStream rng, double lambda)
        {
            // Knuth 算法；λ 很小，速度足够且只消费 rng 的 Next。
            double l = Math.Exp(-lambda);
            int k = 0;
            double p = 1.0;
            do
            {
                k++;
                p *= Math.Max(1e-12, rng.Next());
            } while (p > l && k < 100);
            return k - 1;
        }

        private List<Settlement> CreateSettlements(WorldState world, Dictionary<TerrainCode, int> counts,
            TerrainWorld tw, string seed)
        {
            var result = new List<Settlement>();
            int map = _gen.MapSize;
            int cell = Math.Max(1, tw.CellSize);
            int minSpacing = _gen.MinSettlementSpacing;
            int margin = Math.Max(30, map / 20);

            foreach (var terrain in _config.TerrainOrder)
            {
                int count = counts[terrain];
                if (count <= 0) continue;
                var def = _config.Terrain(terrain);
                string code = terrain.ToString();
                var cells = new List<Point>();
                for (int cy = 0; cy < tw.GridHeight; cy++)
                {
                    for (int cx = 0; cx < tw.GridWidth; cx++)
                    {
                        if (tw.Cells[cy * tw.GridWidth + cx] != code) continue;
                        cells.Add(new Point { X = cx * cell + cell / 2, Y = cy * cell + cell / 2 });
                    }
                }
                if (cells.Count == 0)
                {
                    // 退化情况：该地形完全没有区域（不应发生），跳过并保持数量下限检查。
                    continue;
                }

                // 抖动 + 确定性回退：先在格子内随机尝试，失败后按就近格子确定性扫描（保证下限聚落一定能放下）。
                cells.Sort(delegate (Point a, Point b) { return a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y); });
                int placedHere = 0;
                for (int k = 0; k < count; k++)
                {
                    Point pos = null;
                    for (int attempt = 0; attempt < _gen.SettlementRetryLimit; attempt++)
                    {
                        var rng = new RandStream(seed, Stage, "settle:" + terrain + ":" + k + ":" + attempt);
                        var c = cells[rng.NextInt(cells.Count)];
                        // 在格子内抖动，避免所有聚落落在格心；并裁剪到世界范围内（保留 margin）。
                        int jx = rng.RangeInt(-cell / 2, cell / 2 + 1);
                        int jy = rng.RangeInt(-cell / 2, cell / 2 + 1);
                        int x = Math.Max(margin, Math.Min(map - margin, c.X + jx));
                        int y = Math.Max(margin, Math.Min(map - margin, c.Y + jy));
                        if (tw.CellAt(Math.Min(tw.GridWidth - 1, x / cell), Math.Min(tw.GridHeight - 1, y / cell)) != code) continue;
                        var p = new Point { X = x, Y = y };
                        bool ok = true;
                        foreach (var s in result)
                        {
                            if (DistanceSquared(p, new Point { X = s.X, Y = s.Y }) < minSpacing * minSpacing)
                            { ok = false; break; }
                        }
                        if (ok) { pos = p; break; }
                    }
                    if (pos == null)
                    {
                        // 确定性回退：按格子中心 + 网格偏移扫描该地形区的所有格子。
                        int step = Math.Max(8, minSpacing / 2);
                        for (int dy = -step; dy <= step && pos == null; dy += step)
                        {
                            for (int dx = -step; dx <= step && pos == null; dx += step)
                            {
                                foreach (var c in cells)
                                {
                                    int x = c.X + dx, y = c.Y + dy;
                                    if (x < margin || x > map - margin || y < margin || y > map - margin) continue;
                                    var p = new Point { X = x, Y = y };
                                    bool ok = true;
                                    foreach (var s in result)
                                    {
                                        if (DistanceSquared(p, new Point { X = s.X, Y = s.Y }) < minSpacing * minSpacing)
                                        { ok = false; break; }
                                    }
                                    if (ok) { pos = p; break; }
                                }
                            }
                        }
                    }
                    if (pos == null)
                    {
                        // 区域确实无法再容纳聚落：停止该地形继续放置（数量可能低于抽样值）。
                        break;
                    }
                    double u = new RandStream(seed, Stage, "population:" + terrain + ":" + k).Next();
                    int pop = (int)Math.Round(def.InitialPopBase * (0.7 + 0.6 * u), MidpointRounding.AwayFromZero);
                    if (pop < 10) pop = 10;
                    result.Add(new Settlement
                    {
                        Id = result.Count + 1,
                        Name = MakeSettlementName(result.Count + 1, terrain, placedHere, def),
                        Terrain = terrain,
                        Population = pop,
                        X = pos.X,
                        Y = pos.Y,
                        LanguageIdentity = _initial.LanguageIdentity,
                        PoliticalLoyalty = _initial.PoliticalLoyalty,
                        Prestige = _initial.Prestige,
                        MixedCulture = false,
                        Status = SettlementStatus.Active,
                        FoundedYear = 0
                    });
                    placedHere++;
                }
            }
            return result;
        }

        // ================= v1.13 地形疆域 =================

        /// <summary>
        /// 生成世界地形疆域：六个地形区（Voronoi 区域 + 海岛独立小圆盘）+ 边缘/低频噪声无人区。
        /// 全部地形范围合起来即世界疆域；无人区存在但不属于任何政权。
        /// </summary>
        private TerrainWorld GenerateTerrainWorld(string seed)
        {
            int map = _gen.MapSize;
            int cell = _gen.WildCellSize > 0 ? _gen.WildCellSize : 20;
            int gw = (map + cell - 1) / cell;
            int gh = gw;
            var tw = new TerrainWorld
            {
                GridWidth = gw,
                GridHeight = gh,
                CellSize = cell,
                MapSize = map
            };
            foreach (var t in _config.TerrainOrder) tw.CellCounts[t.ToString()] = 0;
            tw.CellCounts[TerrainWorldCodes.Wild] = 0;

            // 边缘留白 2 格固定：贴着坐标边界的格子为无人区，保证任何地形区都不碰世界边框。
            int marginCells = 2;

            // 1) 选择六个地形区种子点
            var seeds = PickTerrainSeeds(seed, gw, gh, marginCells);
            double islandRadius = _gen.IslandRadius > 0 ? _gen.IslandRadius : 70;

            // 2) 每格按归一化距离（多源 BFS 步数 / 面积权重）归属最占优的地形区
            var bestCost = new double[gw * gh];
            var bestTerrain = new int[gw * gh];
            for (int i = 0; i < bestCost.Length; i++) { bestCost[i] = double.MaxValue; bestTerrain[i] = -1; }
            var order = _config.TerrainOrder.ToList();
            for (int ti = 0; ti < order.Count; ti++)
            {
                var t = order[ti];
                double w = TerrainAreaWeight(t);
                var dist = new int[gw * gh];
                for (int i = 0; i < dist.Length; i++) dist[i] = -1;
                var queue = new Queue<int>();
                foreach (var sd in seeds)
                {
                    if (sd.Terrain != t) continue;
                    int idx = sd.Y * gw + sd.X;
                    if (dist[idx] == 0) continue;
                    dist[idx] = 0;
                    queue.Enqueue(idx);
                }
                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    int cx = cur % gw, cy = cur / gw;
                    for (int d = 0; d < 8; d++)
                    {
                        int nx = cx + (d == 0 ? 1 : d == 1 ? -1 : d == 2 ? 0 : d == 3 ? 0 : d == 4 ? 1 : d == 5 ? -1 : d == 6 ? 1 : -1);
                        int ny = cy + (d == 0 ? 0 : d == 1 ? 0 : d == 2 ? 1 : d == 3 ? -1 : d == 4 ? 1 : d == 5 ? 1 : d == 6 ? -1 : -1);
                        if (nx < 0 || ny < 0 || nx >= gw || ny >= gh) continue;
                        int ni = ny * gw + nx;
                        if (dist[ni] >= 0) continue;
                        dist[ni] = dist[cur] + 1;
                        queue.Enqueue(ni);
                    }
                }
                for (int i = 0; i < dist.Length; i++)
                {
                    if (dist[i] < 0) continue;
                    double cost = dist[i] / w;
                    if (cost < bestCost[i] - 1e-9 || (Math.Abs(cost - bestCost[i]) <= 1e-9 && (bestTerrain[i] < 0 || ti < bestTerrain[i])))
                    {
                        bestCost[i] = cost;
                        bestTerrain[i] = ti;
                    }
                }
            }

            // 3) 海岛为"海中的孤立小圆盘"：圆盘内强制海岛，圆盘外不允许海岛（海岸带只在圆盘边缘）
            var cellsOut = new List<string>(gw * gh);
            double lo = _gen.WildNoiseMin, hi = _gen.WildNoiseMax;
            if (hi < lo) { double tmp = lo; lo = hi; hi = tmp; }
            double freq = Math.Max(0.05, _gen.WildFrequency);
            // 噪声区间语义：wildNoiseMin = 无人区占比（落在无人区地形区的格子的比例），wildNoiseMax = 噪声空间频率。
            // 低噪声格（< 阈值）为无人区，因此阈值 = 该比例的分位点。
            double wildShare = Math.Max(0.0, Math.Min(0.5, lo));
            var noiseSamples = new List<double>();
            for (int y = 0; y < gh; y += 2)
                for (int x = 0; x < gw; x += 2)
                    noiseSamples.Add(TerrainNoise(seed, x, y, freq));
            noiseSamples.Sort();
            double wildThr = noiseSamples.Count > 0
                ? noiseSamples[(int)Math.Floor((noiseSamples.Count - 1) * wildShare)]
                : 0.0;
            for (int y = 0; y < gh; y++)
            {
                for (int x = 0; x < gw; x++)
                {
                    int idx = y * gw + x;
                    string val;
                    if (x < marginCells || y < marginCells || x >= gw - marginCells || y >= gh - marginCells)
                    {
                        // 世界边缘留白：贴近边缘的一圈是无人区（"海面"），保证任何地形区不碰世界边框。
                        val = TerrainWorldCodes.Wild;
                    }
                    else if (IsIslandCell(seeds, x, y, islandRadius, cell))
                    {
                        // 海岛：海面中的孤立小圆盘（四周是无人区/海面）。
                        val = TerrainCode.Island.ToString();
                    }
                    else if (bestTerrain[idx] >= 0 && order[bestTerrain[idx]] != TerrainCode.Island)
                    {
                        // 陆地区域；噪声低处并入内陆无人区（荒漠/山地无主之地）。
                        if (TerrainNoise(seed, x, y, freq) < wildThr) val = TerrainWorldCodes.Wild;
                        else val = order[bestTerrain[idx]].ToString();
                    }
                    else
                    {
                        // 距任何陆地都很远、又不在海岛圆盘内：海面（无人区）。
                        val = TerrainWorldCodes.Wild;
                    }

                    cellsOut.Add(val);
                    tw.CellCounts[val] = (tw.CellCounts.ContainsKey(val) ? tw.CellCounts[val] : 0) + 1;
                }
            }
            tw.Cells = cellsOut;
            return tw;
        }

        private double TerrainAreaWeight(TerrainCode t)
        {
            if (_gen.TerrainAreaWeight != null && _gen.TerrainAreaWeight.TryGetValue(t.ToString(), out double w) && w > 0)
                return w;
            return 1.0;
        }

        private List<SeedPoint> PickTerrainSeeds(string seed, int gw, int gh, int margin)
        {
            var seeds = new List<SeedPoint>();
            int inner = Math.Max(1, gw - 2 * margin - 1);
            var rng = new RandStream(seed, Stage, "terrain_seeds");
            var order = _config.TerrainOrder.Where(t => t != TerrainCode.Island).ToList();
            // 海岛：在海面（世界边缘附近）放一两个种子，圆盘半径由 islandRadius 决定；
            // 圆盘距边缘 ≥ 2 格，保证海岛四周都是海，不与边缘无人区或陆地相连。
            int islandCount = 1 + rng.NextInt(2);
            for (int i = 0; i < islandCount; i++)
            {
                int side = rng.NextInt(4);
                int along = 2 + rng.NextInt(Math.Max(1, gw - 4));
                int depth = 4 + rng.NextInt(5);
                int ix, iy;
                if (side == 0) { ix = depth; iy = along; }
                else if (side == 1) { ix = gw - 1 - depth; iy = along; }
                else if (side == 2) { ix = along; iy = depth; }
                else { ix = along; iy = gh - 1 - depth; }
                seeds.Add(new SeedPoint { Terrain = TerrainCode.Island, X = ix, Y = iy });
            }
            // 其余 5 个地形各一个种子，随机落点（区域生长后按面积权重分配大小）。
            // 种子之间至少间隔 minSeedDist 格（海岛/陆地），避免两个种子近到互相覆盖导致某地形区消失。
            int minSeedDist = Math.Max(4, Math.Max(1, (int)Math.Round(_gen.IslandRadius / 20.0)) + 3);
            foreach (var t in order)
            {
                int ax = margin, ay = margin;
                for (int attempt = 0; attempt < 400; attempt++)
                {
                    int cx = margin + rng.NextInt(inner);
                    int cy = margin + rng.NextInt(inner);
                    bool ok = true;
                    foreach (var sd in seeds)
                    {
                        double dx = cx - sd.X, dy = cy - sd.Y;
                        if (dx * dx + dy * dy < minSeedDist * minSeedDist) { ok = false; break; }
                    }
                    if (ok) { ax = cx; ay = cy; break; }
                }
                seeds.Add(new SeedPoint { Terrain = t, X = ax, Y = ay });
            }
            return seeds;
        }

        private static bool IsIslandCell(List<SeedPoint> seeds, int x, int y, double radius, int cell)
        {
            foreach (var s in seeds)
            {
                if (s.Terrain != TerrainCode.Island) continue;
                double dx = (x - s.X) * cell, dy = (y - s.Y) * cell;
                if (dx * dx + dy * dy <= radius * radius) return true;
            }
            return false;
        }

        /// <summary>海岛圆盘之外的格子：取离它最近的非海岛种子地形。</summary>
        private static string NearestLandTerrain(List<SeedPoint> seeds, List<TerrainCode> order, int x, int y)
        {
            double best = double.MaxValue;
            string result = TerrainWorldCodes.Wild;
            foreach (var s in seeds)
            {
                if (s.Terrain == TerrainCode.Island) continue;
                double dx = x - s.X, dy = y - s.Y;
                double d = dx * dx + dy * dy;
                if (d < best - 1e-9)
                {
                    best = d;
                    result = s.Terrain.ToString();
                }
            }
            return result;
        }

        /// <summary>低频值噪声：确定性由种子派生，取值 [0,1)。</summary>
        private static double TerrainNoise(string seed, int x, int y, double freq)
        {
            int gx = (int)Math.Floor(freq * x / 25.0);
            int gy = (int)Math.Floor(freq * y / 25.0);
            double fx = freq * x / 25.0 - gx;
            double fy = freq * y / 25.0 - gy;
            double v00 = HashRng.Uniform01(seed, gx, "TERRAIN_NOISE", "g", gy, 0);
            double v10 = HashRng.Uniform01(seed, gx + 1, "TERRAIN_NOISE", "g", gy, 0);
            double v01 = HashRng.Uniform01(seed, gx, "TERRAIN_NOISE", "g", gy + 1, 0);
            double v11 = HashRng.Uniform01(seed, gx + 1, "TERRAIN_NOISE", "g", gy + 1, 0);
            double a = v00 * (1 - fx) + v10 * fx;
            double b = v01 * (1 - fx) + v11 * fx;
            return a * (1 - fy) + b * fy;
        }

        private sealed class SeedPoint
        {
            public TerrainCode Terrain { get; set; }
            public int X { get; set; }
            public int Y { get; set; }
        }

        private string MakeSettlementName(int id, TerrainCode terrain, int terrainOrdinal, TerrainDef def)
        {
            // 前缀按 ID 轮转；总聚落数 <=24 时前缀不重复，因此名字全局唯一。
            var prefixes = _balance.SettlementPrefixes;
            var suffixes = def.NameSuffixes != null && def.NameSuffixes.Count > 0
                ? def.NameSuffixes
                : new List<string> { "聚" };
            string prefix = prefixes[(id - 1) % prefixes.Count];
            string suffix = suffixes[terrainOrdinal % suffixes.Count];
            return prefix + suffix;
        }

        private List<Route> BuildRoutes(WorldState world, string seed)
        {
            var routes = new List<Route>();
            var chosen = new HashSet<string>(StringComparer.Ordinal);
            var byId = world.Settlements.ToDictionary(s => s.Id, s => s);

            // 1) 每个政权内先连通（政权内各聚落最小生成树；海岛不参与陆路 MST）
            foreach (var polity in world.Polities.OrderBy(p => p.Id))
            {
                var ids = world.Settlements.Where(s => s.PolityId == polity.Id)
                    .OrderBy(s => s.Id).Select(s => s.Id).ToList();
                var landIds = ids.Where(id => byId[id].Terrain != TerrainCode.Island).ToList();
                AddMstWithin(routes, chosen, landIds, byId);
                var islandIds = ids.Where(id => byId[id].Terrain == TerrainCode.Island).ToList();
                if (islandIds.Count > 1) AddMstWithin(routes, chosen, islandIds, byId);
                // 陆地与海岛之间各加最便宜一条海路
                foreach (int isl in islandIds)
                {
                    if (chosen.Count == 0) { }
                    AddCheapestLink(routes, chosen, landIds.Count > 0 ? landIds : new List<int> { isl }, new List<int> { isl }, byId);
                }
            }

            // 3) 同一文化圈内若有多个政权：逐个政权接入"文化圈已连通集合"，保证文化圈整体连通（>2 个政权也连）
            foreach (var culture in world.Cultures.OrderBy(c => c.Id))
            {
                var polityIds = world.Polities.Where(p => p.StateCultureId == culture.Id)
                    .OrderBy(p => p.Id).Select(p => p.Id).ToList();
                if (polityIds.Count <= 1) continue;
                var joined = world.Settlements.Where(s => s.PolityId == polityIds[0]).Select(s => s.Id).ToList();
                for (int pi = 1; pi < polityIds.Count; pi++)
                {
                    var setB = world.Settlements.Where(s => s.PolityId == polityIds[pi]).Select(s => s.Id).ToList();
                    AddCheapestLink(routes, chosen, joined, setB, byId);
                    joined.AddRange(setB);
                }
            }

            // 4) 文化圈之间用最小生成树连接
            var cultureIds = world.Cultures.OrderBy(c => c.Id).Select(c => c.Id).ToList();
            if (cultureIds.Count > 1)
            {
                var interEdges = new List<EdgeCandidate>();
                foreach (var a in world.Settlements.OrderBy(s => s.Id))
                {
                    foreach (var b in world.Settlements.OrderBy(s => s.Id))
                    {
                        if (a.Id >= b.Id) continue;
                        if (a.CultureId == b.CultureId) continue;
                        // v1.13：文化圈间边也禁止穿过海岛格直连
                        if (world.Terrain != null && IslandBetween(world.Terrain, a, b)) continue;
                        interEdges.Add(MakeEdge(world, a, b));
                    }
                }
                interEdges = interEdges.OrderBy(e => e.Cost).ThenBy(e => e.A).ThenBy(e => e.B).ToList();
                var cultureDsu = new DisjointSet(cultureIds.Count + 1);
                var cultureIndex = new Dictionary<int, int>();
                for (int i = 0; i < cultureIds.Count; i++) cultureIndex[cultureIds[i]] = i + 1;
                int joined = 0;
                foreach (var edge in interEdges)
                {
                    int ca = cultureIndex[byId[edge.A].CultureId];
                    int cb = cultureIndex[byId[edge.B].CultureId];
                    if (cultureDsu.Union(ca, cb))
                    {
                        AddRoute(routes, edge, false);
                        chosen.Add(EdgeKey(edge.A, edge.B));
                        joined++;
                        if (joined == cultureIds.Count - 1) break;
                    }
                }
            }

            // 5) 补 2–4 条捷径（全局最便宜的非树边）
            var all = new List<EdgeCandidate>();
            foreach (var a in world.Settlements.OrderBy(s => s.Id))
            {
                foreach (var b in world.Settlements.OrderBy(s => s.Id))
                {
                    if (a.Id >= b.Id) continue;
                    if (world.Terrain != null && IslandBetween(world.Terrain, a, b)) continue;
                    all.Add(MakeEdge(world, a, b));
                }
            }
            all = all.OrderBy(e => e.Cost).ThenBy(e => e.A).ThenBy(e => e.B).ToList();
            var extraRng = new RandStream(seed, Stage, "route_extra");
            int extra = _gen.ExtraRouteMin + extraRng.NextInt(_gen.ExtraRouteMax - _gen.ExtraRouteMin + 1);
            foreach (var edge in all)
            {
                if (extra <= 0) break;
                if (chosen.Contains(EdgeKey(edge.A, edge.B))) continue;
                // v1.13：捷径也不允许穿过海岛格直连
                if (world.Terrain != null && IslandBetween(world.Terrain, byId[edge.A], byId[edge.B])) continue;
                AddRoute(routes, edge, true);
                chosen.Add(EdgeKey(edge.A, edge.B));
                extra--;
            }
            // v1.13 兜底：若全球网络仍不连通（极端拓扑/海岛阻挡），按最便宜的非穿岛边补到连通
            {
                var allIds2 = world.Settlements.OrderBy(s => s.Id).Select(s => s.Id).ToList();
                var dsuAll = new DisjointSet(allIds2.Max() + 1);
                foreach (var r in routes) dsuAll.Union(r.FromSettlementId, r.ToSettlementId);
                var cand2 = new List<EdgeCandidate>();
                foreach (var a in world.Settlements.OrderBy(s => s.Id))
                    foreach (var b in world.Settlements.OrderBy(s => s.Id))
                    {
                        if (a.Id >= b.Id) continue;
                        if (chosen.Contains(EdgeKey(a.Id, b.Id))) continue;
                        if (world.Terrain != null && IslandBetween(world.Terrain, a, b)) continue;
                        cand2.Add(MakeEdge(world, a, b));
                    }
                cand2 = cand2.OrderBy(e => e.Cost).ThenBy(e => e.A).ThenBy(e => e.B).ToList();
                foreach (var e in cand2)
                {
                    if (dsuAll.Union(e.A, e.B))
                    {
                        AddRoute(routes, e, false);
                        chosen.Add(EdgeKey(e.A, e.B));
                    }
                }
                // 仍不连通：去掉"穿岛"过滤再补（宁可让公路穿岛，也不能让网络断开）
                if (!IsGraphConnected(world, routes))
                {
                    foreach (var a in world.Settlements.OrderBy(x => x.Id))
                        foreach (var b in world.Settlements.OrderBy(x => x.Id))
                        {
                            if (a.Id >= b.Id) continue;
                            if (dsuAll.Union(a.Id, b.Id))
                            {
                                var e = MakeEdge(world, a, b);
                                if (chosen.Contains(EdgeKey(e.A, e.B))) continue;
                                AddRoute(routes, e, false);
                                chosen.Add(EdgeKey(e.A, e.B));
                            }
                        }
                }
            }
            return routes;
        }

        private static bool IsGraphConnected(WorldState world, List<Route> routes)
        {
            if (world.Settlements.Count == 0) return true;
            var set = new HashSet<int>(world.Settlements.Select(s => s.Id));
            var seen = new HashSet<int> { world.Settlements[0].Id };
            var q = new Queue<int>(); q.Enqueue(world.Settlements[0].Id);
            var adj = new Dictionary<int, List<int>>();
            foreach (int id in set) adj[id] = new List<int>();
            foreach (var r in routes)
            {
                if (!set.Contains(r.FromSettlementId) || !set.Contains(r.ToSettlementId)) continue;
                adj[r.FromSettlementId].Add(r.ToSettlementId);
                adj[r.ToSettlementId].Add(r.FromSettlementId);
            }
            while (q.Count > 0)
            {
                int u = q.Dequeue();
                foreach (int v in adj[u]) if (seen.Add(v)) q.Enqueue(v);
            }
            return seen.Count == set.Count;
        }

        private EdgeCandidate MakeEdge(WorldState world, Settlement a, Settlement b)
        {
            var rt = _config.RouteFor(a.Terrain, b.Terrain);
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            return new EdgeCandidate
            {
                A = Math.Min(a.Id, b.Id),
                B = Math.Max(a.Id, b.Id),
                RouteType = rt,
                Cost = dist / Math.Max(0.05, rt.Passability)
            };
        }

        private void AddMstWithin(List<Route> routes, HashSet<string> chosen, List<int> ids,
            Dictionary<int, Settlement> byId)
        {
            if (ids.Count <= 1) return;
            var edges = new List<EdgeCandidate>();
            for (int i = 0; i < ids.Count; i++)
                for (int j = i + 1; j < ids.Count; j++)
                    edges.Add(MakeEdge(null, byId[ids[i]], byId[ids[j]]));
            edges = edges.OrderBy(e => e.Cost).ThenBy(e => e.A).ThenBy(e => e.B).ToList();
            int maxId = ids.Max();
            var dsu = new DisjointSet(maxId);
            int need = ids.Count - 1;
            foreach (var edge in edges)
            {
                if (dsu.Union(edge.A, edge.B))
                {
                    AddRoute(routes, edge, false);
                    chosen.Add(EdgeKey(edge.A, edge.B));
                    if (--need == 0) break;
                }
            }
        }

        private void AddCheapestLink(List<Route> routes, HashSet<string> chosen,
            List<int> setA, List<int> setB, Dictionary<int, Settlement> byId)
        {
            EdgeCandidate best = null;
            foreach (var a in setA.OrderBy(x => x))
            {
                foreach (var b in setB.OrderBy(x => x))
                {
                    if (a == b) continue;
                    var e = MakeEdge(null, byId[a], byId[b]);
                    if (chosen.Contains(EdgeKey(e.A, e.B))) continue;
                    if (best == null || e.Cost < best.Cost - 1e-9 ||
                        (Math.Abs(e.Cost - best.Cost) <= 1e-9 &&
                         (e.A < best.A || (e.A == best.A && e.B < best.B))))
                        best = e;
                }
            }
            if (best != null)
            {
                AddRoute(routes, best, false);
                chosen.Add(EdgeKey(best.A, best.B));
            }
        }

        /// <summary>v1.12：更新每个聚落的 LinguisticIntegration / Tension（初值）。</summary>
        private void UpdateSettlementIntegrations(WorldState world)
        {
            foreach (var s in world.Settlements)
            {
                // 初始：与政权官方标准源的有效互通度 /100（词库生成后按实际词形算，不再硬编码 1.0）
                double integration = 1.0;
                if (s.PolityId > 0)
                {
                    var owner = world.Polities.FirstOrDefault(p => p.Id == s.PolityId);
                    var standard = owner == null ? null : world.Settlements.FirstOrDefault(x => x.Id == owner.OfficialStandardSettlementId);
                    if (standard != null && standard.Id != s.Id)
                    {
                        int form = IntelligibilityService.FormIntelligibility(world, standard.Id, s.Id);
                        integration = Math.Max(0.0, Math.Min(1.0, form / 100.0));
                        bool connected = world.Routes.Any(r => (r.FromSettlementId == s.Id && r.ToSettlementId == standard.Id)
                            || (r.ToSettlementId == s.Id && r.FromSettlementId == standard.Id));
                        if (!connected) integration = Math.Min(integration, 0.5);
                    }
                }
                s.LinguisticIntegration = integration;
                s.Tension = 0.35 * (s.LanguageIdentity / 100.0)
                            + 0.30 * (1.0 - s.PoliticalLoyalty / 100.0)
                            + 0.10 * (1.0 - integration)
                            + 0.10 * (s.MixedCulture ? 0.5 : 0.0)
                            + 0.15 * (1.0 - integration);
            }
        }

        /// <summary>两点连线中间若穿过海岛格（海域中的陆地），则不允许直连（必须走跨海航线）。</summary>
        private static bool IslandBetween(TerrainWorld tw, Settlement a, Settlement b)
        {
            if (tw == null || tw.GridWidth <= 0) return false;
            int steps = 24;
            for (int i = 1; i < steps; i++)
            {
                double t = i / (double)steps;
                int x = (int)Math.Round(a.X + (b.X - a.X) * t);
                int y = (int)Math.Round(a.Y + (b.Y - a.Y) * t);
                int cx = x / Math.Max(1, tw.CellSize), cy = y / Math.Max(1, tw.CellSize);
                if (tw.CellAt(cx, cy) == TerrainCode.Island.ToString()) return true;
            }
            return false;
        }

        private static void AddRoute(List<Route> routes, EdgeCandidate edge, bool shortcut)
        {
            int from = Math.Min(edge.A, edge.B);
            int to = Math.Max(edge.A, edge.B);
            routes.Add(new Route
            {
                Id = routes.Count + 1,
                FromSettlementId = from,
                ToSettlementId = to,
                RouteType = edge.RouteType.Code,
                RouteTypeName = edge.RouteType.Name,
                Passability = edge.RouteType.Passability,
                IsWater = edge.RouteType.IsWater,
                InfraBonus = 0.0,
                Tension = 0.0,
                IsShortcut = shortcut
            });
        }
        /// <summary>
        /// 通用聚类——"最近邻分量 + 贪心合并"，用于政权划分。
        ///   1) 在给定集合内（ids 限定范围，如"本政权内"）求每个聚落的最近邻 near(v)，并查集合并 → NN 图连通分量；
        ///   2) 贪心合并"边界最近"的两个分量（合并后大小 ≤ maxSize），直到组数 = targetGroups；
        ///   3) 若合并被容量挡住导致组数不足 targetGroups → 拆最大的块（最远点对两侧生长）；
        ///   4) 若组数过多（容量不允许合并）→ 保持多组（交调用方修）。
        /// </summary>
        /// <summary>
        /// v1.17：并集（compA ∪ compB）在全局最近聚落定义的 Voronoi 上是否连通（不被别国聚落隔开）。
        ///   globalNearByCell：50×50 格，每格 = 最近聚落的 Id（全局）。
        /// </summary>
        private static bool VoronoiConnected(List<int> block, int[] globalNearByCell)
        {
            var set = new HashSet<int>(block);
            const int N = 50;
            int start = -1;
            for (int j = 0; j < N * N; j++) if (set.Contains(globalNearByCell[j])) { start = j; break; }
            if (start < 0) return true;
            var seen = new bool[N * N];
            var q = new Queue<int>(); q.Enqueue(start); seen[start] = true;
            int cnt = 0;
            while (q.Count > 0)
            {
                int cur = q.Dequeue(); cnt++;
                int cx = cur % N, cy = cur / N;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + (d == 0 ? 1 : d == 1 ? -1 : 0), ny = cy + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (nx < 0 || ny < 0 || nx >= N || ny >= N) continue;
                    int ni = ny * N + nx;
                    if (seen[ni] || !set.Contains(globalNearByCell[ni])) continue;
                    seen[ni] = true; q.Enqueue(ni);
                }
            }
            int total = 0;
            for (int j = 0; j < N * N; j++) if (set.Contains(globalNearByCell[j])) total++;
            return cnt == total;
        }

        private static bool VoronoiConnected(List<int> compA, List<int> compB, int[] globalNearByCell)
        {
            const int N = 50;
            var set = new HashSet<int>(compA);
            set.UnionWith(compB);
            int start = -1;
            for (int j = 0; j < N * N; j++) if (set.Contains(globalNearByCell[j])) { start = j; break; }
            if (start < 0) return true;
            var seen = new bool[N * N];
            var q = new Queue<int>(); q.Enqueue(start); seen[start] = true;
            int cnt = 0;
            while (q.Count > 0)
            {
                int cur = q.Dequeue(); cnt++;
                int cx = cur % N, cy = cur / N;
                for (int d = 0; d < 4; d++)
                {
                    int nx = cx + (d == 0 ? 1 : d == 1 ? -1 : 0), ny = cy + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (nx < 0 || ny < 0 || nx >= N || ny >= N) continue;
                    int ni = ny * N + nx;
                    if (seen[ni] || !set.Contains(globalNearByCell[ni])) continue;
                    seen[ni] = true; q.Enqueue(ni);
                }
            }
            int total = 0;
            for (int j = 0; j < N * N; j++) if (set.Contains(globalNearByCell[j])) total++;
            return cnt == total;
        }

        /// <summary>v1.17：按世界所有聚落算 50×50 格的"最近聚落 Id"表（与前端地图 Voronoi 一致）。</summary>
        private static int[] BuildGlobalNearByCell(WorldState world)
        {
            const int N = 50, CELL = 20;
            var all = world.Settlements.Where(s => s.Status == SettlementStatus.Active).ToList();
            if (all.Count == 0) return null;
            var near = new int[N * N];
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    double gx = x * CELL + CELL / 2.0, gy = y * CELL + CELL / 2.0;
                    double bd = double.MaxValue; int b = -1;
                    foreach (var s in all) { double dx = gx - s.X, dy = gy - s.Y, d = dx * dx + dy * dy; if (d < bd) { bd = d; b = s.Id; } }
                    near[y * N + x] = b;
                }
            return near;
        }

        /// <summary>按地理距离对聚落集合求最小生成树（Prim），返回边 (a,b)。用于划分连通块与连通切分。</summary>
        private static List<Tuple<int, int>> GeoMstEdges(Dictionary<int, Settlement> byId, List<int> ids)
        {
            var edges = new List<Tuple<int, int>>();
            if (ids == null || ids.Count <= 1) return edges;
            var inTree = new HashSet<int> { ids[0] };
            while (inTree.Count < ids.Count)
            {
                int ba = -1, bb = -1; double bd = double.MaxValue;
                foreach (int a in inTree.OrderBy(x => x))
                {
                    foreach (int b in ids.OrderBy(x => x))
                    {
                        if (inTree.Contains(b)) continue;
                        double dx = byId[a].X - byId[b].X, dy = byId[a].Y - byId[b].Y;
                        double d = dx * dx + dy * dy;
                        if (d < bd - 1e-9 || (Math.Abs(d - bd) <= 1e-9 && (ba < 0 || a < ba || (a == ba && b < bb))))
                        { bd = d; ba = a; bb = b; }
                    }
                }
                if (bb < 0) break;
                inTree.Add(bb);
                edges.Add(Tuple.Create(Math.Min(ba, bb), Math.Max(ba, bb)));
            }
            return edges;
        }

        /// <summary>把按通路连通的聚落组沿生成树边切成两个连通子块（尽量接近均分、子块 ≤ maxSize 且 ≥1）。</summary>
        private static Tuple<List<int>, List<int>> SplitConnectedByEdge(Dictionary<int, Settlement> byId, List<int> group, int maxSize)
        {
            if (group.Count < 2) return null;
            var mst = GeoMstEdges(byId, group);
            if (mst.Count == 0) return null;
            var adj = new Dictionary<int, List<int>>();
            foreach (int id in group) adj[id] = new List<int>();
            foreach (var e in mst) { adj[e.Item1].Add(e.Item2); adj[e.Item2].Add(e.Item1); }
            // 枚举树边作为切分：去掉该边后两个连通块（树必连通且无环）
            int bestA = -1, bestB = -1; double bestScore = double.MaxValue;
            foreach (var e in mst)
            {
                var part = new HashSet<int> { e.Item1 };
                var stack = new Stack<int>(); stack.Push(e.Item1);
                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    foreach (int nb in adj[cur])
                    {
                        if (cur == e.Item1 && nb == e.Item2) continue;
                        if (cur == e.Item2 && nb == e.Item1) continue;
                        if (part.Add(nb)) stack.Push(nb);
                    }
                }
                int sz = part.Count, other = group.Count - sz;
                if (sz > maxSize || other > maxSize) continue;
                bool bothTwo = sz >= 2 && other >= 2;
                double score = Math.Abs(sz - group.Count / 2.0) - (bothTwo ? 100.0 : 0.0);
                if (score < bestScore) { bestScore = score; bestA = e.Item1; bestB = e.Item2; }
            }
            if (bestA < 0) return null;
            var partA = new HashSet<int> { bestA };
            var st = new Stack<int>(); st.Push(bestA);
            bool removed = false;
            while (st.Count > 0)
            {
                int cur = st.Pop();
                foreach (int nb in adj[cur])
                {
                    if (!removed && ((cur == bestA && nb == bestB) || (cur == bestB && nb == bestA)))
                    {
                        removed = true;
                        continue;
                    }
                    if (partA.Add(nb)) st.Push(nb);
                }
            }
            // 以上 removed 逻辑在遍历到该边后置位会误删后续边；改为严格按边判断
            partA = new HashSet<int> { bestA };
            st.Clear(); st.Push(bestA);
            while (st.Count > 0)
            {
                int cur = st.Pop();
                foreach (int nb in adj[cur])
                {
                    if ((cur == bestA && nb == bestB) || (cur == bestB && nb == bestA)) continue;
                    if (partA.Add(nb)) st.Push(nb);
                }
            }
            var listA = group.Where(partA.Contains).OrderBy(x => x).ToList();
            var listB = group.Where(x => !partA.Contains(x)).OrderBy(x => x).ToList();
            if (listA.Count == 0 || listB.Count == 0) return null;
            return Tuple.Create(listA, listB);
        }

        private List<List<int>> ClusterByNearestGreedy(Dictionary<int, Settlement> byId, List<int> ids, int targetGroups, int maxSize,
            int[] globalNearByCell = null, WorldState world = null)
        {
            var ordered = ids.OrderBy(x => x).ToList();
            int n = ordered.Count;
            if (n == 0) return new List<List<int>>();
            if (n == 1 || targetGroups <= 1) return new List<List<int>> { ordered };
            int k = Math.Min(Math.Max(1, targetGroups), n);
            // 1) 最近邻（限定在 ids 内）
            var near = new Dictionary<int, int>(n);
            foreach (int v in ordered)
            {
                int best = -1; double bd = double.MaxValue;
                foreach (int u in ordered)
                {
                    if (u == v) continue;
                    double d = GeoDistance(byId[v], byId[u]);
                    if (d < bd - 1e-9 || (Math.Abs(d - bd) <= 1e-9 && (best < 0 || u < best))) { bd = d; best = u; }
                }
                near[v] = best;
            }
            // 2) 并查集：v 与最近邻合并 → NN 图无向连通分量
            var parent = new Dictionary<int, int>(n);
            foreach (int v in ordered) parent[v] = v;
            Func<int, int> find = null;
            find = x => parent[x] == x ? x : (parent[x] = find(parent[x]));
            foreach (int v in ordered)
            {
                int u = near[v];
                if (u < 0) continue;
                int ra = find(v), rb = find(u);
                if (ra != rb) parent[rb] = ra;
            }
            var compsMap = new Dictionary<int, List<int>>();
            foreach (int v in ordered)
            {
                int r = find(v);
                if (!compsMap.ContainsKey(r)) compsMap[r] = new List<int>();
                compsMap[r].Add(v);
            }
            var comps = compsMap.Values.OrderBy(c => c.Min()).ToList();
            // 3) 贪心合并（边界最近，合并后 ≤ maxSize）直到 k 组
            //    v1.17：若给了全局最近聚落表（按 50×50 格），合并前额外要求"并集的 Voronoi 色块连通"
            //           （不会被别国聚落隔开）→ 防止并出"被隔成两块"的政权/省。
            while (comps.Count > k)
            {
                int ba = -1, bb = -1; double bd = double.MaxValue;
                for (int a = 0; a < comps.Count; a++)
                    for (int b = a + 1; b < comps.Count; b++)
                    {
                        if (comps[a].Count + comps[b].Count > maxSize) continue;
                        double d = MinPairGeo(comps[a], comps[b], byId);
                        if (d < bd - 1e-9 || (Math.Abs(d - bd) <= 1e-9 && (ba < 0 || a < ba)))
                        {
                            if (globalNearByCell != null && !VoronoiConnected(comps[a], comps[b], globalNearByCell)) continue;
                            bd = d; ba = a; bb = b;
                        }
                    }
                if (ba < 0) break;
                comps[ba].AddRange(comps[bb]); comps.RemoveAt(bb);
            }
            // 4) 组数不足：拆最大的块（最远点对两侧生长）
            while (comps.Count < k)
            {
                int bi = 0;
                for (int i = 0; i < comps.Count; i++) if (comps[i].Count > comps[bi].Count) bi = i;
                if (comps[bi].Count <= 1) break;
                var c = comps[bi];
                int pA = c[0], pB = c[0]; double dia = -1;
                foreach (int u in c) foreach (int v in c) { double d = GeoDistance(byId[u], byId[v]); if (d > dia) { dia = d; pA = u; pB = v; } }
                if (pA == pB) break;
                var cA = new List<int> { pA }; var cB = new List<int> { pB };
                foreach (int v in c.Where(x => x != pA && x != pB).OrderBy(x => Math.Min(GeoDistance(byId[x], byId[pA]), GeoDistance(byId[x], byId[pB]))).ToList())
                {
                    bool toA = GeoDistance(byId[v], byId[pA]) <= GeoDistance(byId[v], byId[pB]);
                    if (toA && cA.Count >= maxSize) toA = false;
                    if (!toA && cB.Count >= maxSize) toA = true;
                    if (toA) cA.Add(v); else cB.Add(v);
                }
                // 若 Voronoi 或生成树边切分都难以保持两子块连通，仍接受按最远点两侧的均衡切分：
                // 政权内部通路会在 BuildRoutes 中按政权 MST 生成，因此聚落群在通路上必然连通。
                comps[bi] = cA; comps.Add(cB);
            }
            foreach (var g in comps) g.Sort();
            return comps;
        }

        /// <summary>
        /// v1.16：政权初始划分——复用 ClusterByNearestGreedy：组数 k≈n/5、每组 4–6。
        /// </summary>
        private List<List<int>> BuildPolityGroupsByNearest(WorldState world, Dictionary<int, Settlement> byId,
            List<int> allIds, string seed, int minSize, int maxSize)
        {
            var ordered = allIds.OrderBy(x => x).ToList();
            int n = ordered.Count;
            // 4.3：P = clamp(ceil(N/3), 3, 10)，且受每政权 2–5 聚落约束
            int target = Math.Min(10, Math.Max(3, (int)Math.Ceiling(n / 3.0)));
            int kMin = Math.Max(1, (int)Math.Ceiling(n / (double)maxSize));
            int kMax = Math.Max(1, n / minSize);
            int k = Math.Min(kMax, Math.Max(kMin, target));
            if (k < 3) k = Math.Min(3, Math.Max(1, n));
            var res = ClusterByNearestGreedy(byId, ordered, k, maxSize, BuildGlobalNearByCell(world), world);
            return res;
        }


        /// <summary>
        /// v1.15：按"含海岛政权"规则修正政权规模：含海岛政权最少 3 个，不含海岛政权最少 minLand（4），最多 maxSize。
        ///   1) 超上限（>maxSize）：把离本组质心最远的点挪给最近且未满的组；
        ///   2) 含海岛组 2 个 → 从最近组向它挪 1 个（不破坏来源组下限）；挪不动就并入最近组；
        ///   3) 不含海岛组 3 个 → 先尝试从最近的、数量 ≥5 的组挪 1 个进来；不行就并入最近的、合并后 ≤maxSize 的组；
        ///      再不行（总量过小、怎么都不够 4）就允许它维持 3（"含海岛政权允许 3"的放宽）。
        ///   说明：本函数只保证"尽量"满足；真正硬的约束是世界生成后 WorldInvariants 的校验。
        /// </summary>
        private List<List<int>> FixPolitySizesByIslandRule(List<List<int>> groups, Dictionary<int, Settlement> byId, int minLand, int minIsland, int maxSize)
        {
            Action normalize = () => { groups.RemoveAll(g => g.Count == 0); groups.Sort(delegate (List<int> x, List<int> y) { return x.Min().CompareTo(y.Min()); }); };
            normalize();
            Func<List<int>, bool> hasIsland = g => g.Any(id => byId[id].Terrain == TerrainCode.Island);
            double Cost(int x, List<int> g)
            {
                if (g.Count == 0) return double.MaxValue;
                double cx = g.Average(z => (double)byId[z].X), cy = g.Average(z => (double)byId[z].Y);
                return Math.Abs(byId[x].X - cx) + Math.Abs(byId[x].Y - cy);
            }
            // 1) >maxSize 先处理
            for (int guard = 0; guard < 200; guard++)
            {
                int oi = -1;
                for (int i = 0; i < groups.Count; i++) if (groups[i].Count > maxSize) { oi = i; break; }
                if (oi < 0) break;
                int far = groups[oi].OrderByDescending(x => Cost(x, groups[oi])).ThenBy(x => x).First();
                int bj = -1; double bd = double.MaxValue;
                for (int j = 0; j < groups.Count; j++)
                {
                    if (j == oi || groups[j].Count >= maxSize) continue;
                    double d = GeoNearestTo(groups[j], far, byId);
                    if (d < bd) { bd = d; bj = j; }
                }
                if (bj < 0) break;
                groups[oi].Remove(far); groups[bj].Add(far);
            }
            // 2) 含海岛组 < minIsland（即 2 个）：从最近的、>min 的组拿 1 个
            for (int guard = 0; guard < 100; guard++)
            {
                int si = -1;
                for (int i = 0; i < groups.Count; i++)
                    if (hasIsland(groups[i]) && groups[i].Count < minIsland) { si = i; break; }
                if (si < 0) break;
                int bi = -1; double bd = double.MaxValue;
                for (int i = 0; i < groups.Count; i++)
                {
                    if (i == si) continue;
                    int low = hasIsland(groups[i]) ? minIsland : minLand;
                    if (groups[i].Count - 1 < Math.Max(low, 2)) continue;
                    double d = MinPairGeo(groups[si], groups[i], byId);
                    if (d < bd) { bd = d; bi = i; }
                }
                if (bi < 0)
                {
                    // 没有可挪的组（总或结构上凑不出）——允许放宽：把最近的 3 聚落组并入最近组
                    for (int i = 0; i < groups.Count; i++)
                    {
                        if (i == si) continue;
                        double d = MinPairGeo(groups[si], groups[i], byId);
                        if (d < bd) { bd = d; bi = i; }
                    }
                    if (bi < 0) break;
                    groups[bi].AddRange(groups[si]); groups.RemoveAt(si);
                    goto rebalance;
                }
                int take = groups[bi].OrderBy(x => GeoNearestTo(groups[si], x, byId)).ThenBy(x => x).First();
                groups[bi].Remove(take); groups[si].Add(take);
            }
            // 3) 不含海岛组 < minLand（即 3 个）：从最近的数量 > min 的组拿 1 个；若没有组能"不降到下限"地给，合并到最近组
            for (int guard = 0; guard < 100; guard++)
            {
                int si = -1;
                for (int i = 0; i < groups.Count; i++)
                    if (!hasIsland(groups[i]) && groups[i].Count < minLand) { si = i; break; }
                if (si < 0) break;
                int bi = -1; double bd = double.MaxValue;
                for (int i = 0; i < groups.Count; i++)
                {
                    if (i == si) continue;
                    bool hi = hasIsland(groups[i]);
                    int low = hi ? Math.Max(minIsland, 2) : minLand;
                    if (groups[i].Count - 1 < low) continue;
                    double d = MinPairGeo(groups[si], groups[i], byId);
                    if (d < bd) { bd = d; bi = i; }
                }
                if (bi >= 0)
                {
                    int take = groups[bi].OrderBy(x => GeoNearestTo(groups[si], x, byId)).ThenBy(x => x).First();
                    groups[bi].Remove(take); groups[si].Add(take);
                    continue;
                }
                // 合并：把 si 并入最近的、合并后 ≤maxSize 的组；若都放不下，并入最近组（交给这里第 1 步/均衡再分配）
                int mj = -1; double md = double.MaxValue;
                for (int i = 0; i < groups.Count; i++)
                {
                    if (i == si) continue;
                    if (groups[i].Count + groups[si].Count > maxSize) continue;
                    double d = MinPairGeo(groups[si], groups[i], byId);
                    if (d < md) { md = d; mj = i; }
                }
                if (mj < 0)
                {
                    for (int i = 0; i < groups.Count; i++)
                    {
                        if (i == si) continue;
                        double d = MinPairGeo(groups[si], groups[i], byId);
                        if (d < md) { md = d; mj = i; }
                    }
                }
                if (mj < 0) break;
                groups[mj].AddRange(groups[si]); groups.RemoveAt(si);
                goto rebalance;
            }
            // 3b) 放宽：若"不含海岛组 < minLand"仍存在（总聚落数太少，无法凑出 4），把它并进最近的组
            //     （合并若超 maxSize 会被 rebalance 的再分配拆走多余点，但合并后组内聚落不会变少）
            for (int guard = 0; guard < 50; guard++)
            {
                int si = -1;
                for (int i = 0; i < groups.Count; i++)
                    if (!hasIsland(groups[i]) && groups[i].Count < minLand) { si = i; break; }
                if (si < 0) break;
                int mj = -1; double md = double.MaxValue;
                for (int i = 0; i < groups.Count; i++)
                {
                    if (i == si) continue;
                    if (groups[i].Count + groups[si].Count > maxSize) continue;
                    double d = MinPairGeo(groups[si], groups[i], byId);
                    if (d < md) { md = d; mj = i; }
                }
                if (mj < 0)
                {
                    // 放不下的兜底：并入最近的 4–6 组，超过 maxSize 的超过部分由 rebalance 再分配
                    for (int i = 0; i < groups.Count; i++)
                    {
                        if (i == si) continue;
                        double d = MinPairGeo(groups[si], groups[i], byId);
                        if (d < md) { md = d; mj = i; }
                    }
                }
                if (mj < 0) break; // 真的没法合并（只有一个组）
                groups[mj].AddRange(groups[si]); groups.RemoveAt(si);
            }
        rebalance:
            normalize();
            // 超上限（合并可能造成）再分配一次
            for (int guard = 0; guard < 200; guard++)
            {
                int oi = -1;
                for (int i = 0; i < groups.Count; i++) if (groups[i].Count > maxSize) { oi = i; break; }
                if (oi < 0) break;
                int far = groups[oi].OrderByDescending(x => Cost(x, groups[oi])).ThenBy(x => x).First();
                int bj = -1; double bd = double.MaxValue;
                for (int j = 0; j < groups.Count; j++)
                {
                    if (j == oi || groups[j].Count >= maxSize) continue;
                    double d = GeoNearestTo(groups[j], far, byId);
                    if (d < bd) { bd = d; bj = j; }
                }
                if (bj < 0) break;
                groups[oi].Remove(far); groups[bj].Add(far);
            }
            normalize();
            return groups;
        }

        private List<List<int>> FixPolityGlobal(WorldState world, List<List<int>> groups, Dictionary<int, Settlement> byId)
        {
            Func<List<int>, bool> hasIsland = g => g.Any(id => byId[id].Terrain == TerrainCode.Island);
            int MinFor(List<int> g) => 2;
            Action normalize = () => { groups.RemoveAll(g => g.Count == 0); groups.Sort((x, y) => x.Min().CompareTo(y.Min())); };
            normalize();
            for (int iter = 0; iter < 200; iter++)
            {
                bool changed = false;
                // 小 → 拿或并
                int si = -1;
                for (int i = 0; i < groups.Count; i++) if (groups[i].Count < MinFor(groups[i])) { si = i; break; }
                if (si >= 0)
                {
                    int bi = -1; double bd = double.MaxValue;
                    for (int i = 0; i < groups.Count; i++)
                    {
                        if (i == si) continue;
                        if (groups[i].Count - 1 < MinFor(groups[i])) continue;
                        double d = MinPairGeo(groups[si], groups[i], byId);
                        if (d < bd) { bd = d; bi = i; }
                    }
                    if (bi >= 0)
                    {
                        int take = groups[bi].OrderBy(x => GeoNearestTo(groups[si], x, byId)).ThenBy(x => x).First();
                        groups[bi].Remove(take); groups[si].Add(take); changed = true;
                    }
                    else
                    {
                        int mj = -1; double md = double.MaxValue;
                        for (int i = 0; i < groups.Count; i++)
                        {
                            if (i == si || groups[i].Count + groups[si].Count > 5) continue;
                            double d = MinPairGeo(groups[si], groups[i], byId);
                            if (d < md) { md = d; mj = i; }
                        }
                        if (mj >= 0) { groups[mj].AddRange(groups[si]); groups.RemoveAt(si); changed = true; }
                        else if (groups.Count > 3)
                        {
                            // 宁可合并超上限也不留不足
                            for (int i = 0; i < groups.Count; i++)
                            {
                                if (i == si) continue;
                                double d = MinPairGeo(groups[si], groups[i], byId);
                                if (d < md) { md = d; mj = i; }
                            }
                            if (mj >= 0) { groups[mj].AddRange(groups[si]); groups.RemoveAt(si); changed = true; }
                        }
                    }
                }
                else
                {
                    // 大 >5 → 挪出
                    int oi = -1;
                    for (int i = 0; i < groups.Count; i++) if (groups[i].Count > 5) { oi = i; break; }
                    if (oi >= 0)
                    {
                        double cx = groups[oi].Average(x => (double)byId[x].X), cy = groups[oi].Average(x => (double)byId[x].Y);
                        int far = groups[oi].OrderByDescending(x => Math.Abs(byId[x].X - cx) + Math.Abs(byId[x].Y - cy)).ThenBy(x => x).First();
                        int bj = -1; double bd = double.MaxValue;
                        for (int j = 0; j < groups.Count; j++)
                        {
                            if (j == oi || groups[j].Count >= 5) continue;
                            double d = GeoNearestTo(groups[j], far, byId);
                            if (d < bd) { bd = d; bj = j; }
                        }
                        if (bj >= 0) { groups[oi].Remove(far); groups[bj].Add(far); changed = true; }
                    }
                    else
                    {
                        // 政权数 <3 → 拆最大组
                        if (groups.Count < 3 && groups.Count > 0)
                        {
                            int bi = 0;
                            for (int i = 0; i < groups.Count; i++) if (groups[i].Count > groups[bi].Count) bi = i;
                            if (groups[bi].Count >= 4)
                            {
                                var c = groups[bi];
                                double spanX = c.Max(x => byId[x].X) - c.Min(x => byId[x].X);
                                double spanY = c.Max(x => byId[x].Y) - c.Min(x => byId[x].Y);
                                var ordered = spanX >= spanY ? c.OrderBy(x => byId[x].X).ThenBy(x => byId[x].Y).ToList() : c.OrderBy(x => byId[x].Y).ThenBy(x => byId[x].X).ToList();
                                int half = ordered.Count / 2;
                                groups[bi] = ordered.Take(half).ToList();
                                groups.Add(ordered.Skip(half).ToList());
                                changed = true;
                            }
                        }
                    }
                }
                if (!changed) break;
            }
            normalize();
            return groups;
        }
        private static string ToChineseOrdinal(int n)
        {
            string[] names = { "一", "二", "三", "四", "五", "六", "七", "八", "九", "十" };
            return (n >= 1 && n <= names.Length) ? names[n - 1] : n.ToString();
        }

        /// <summary>
        /// 4.3：把 P 个初始政权按地理相邻关系合并为 C 个连续文化组，返回 政权下标 → 文化圈 ID（1..C）。
        /// 相邻 = 全局聚落最小生成树中存在连接两政权聚落的边；只在相邻政权块之间合并，保证文化组地理连续。
        /// </summary>
        private List<int> MergePolitiesIntoCultures(WorldState world, List<List<int>> groups, Dictionary<int, Settlement> byId, int cTarget)
        {
            int P = groups.Count;
            var clusters = new List<List<int>>();
            for (int i = 0; i < P; i++) clusters.Add(new List<int> { i });
            var groupOf = new Dictionary<int, int>();
            for (int i = 0; i < P; i++) foreach (int id in groups[i]) groupOf[id] = i;
            var adj = new bool[P, P];
            var allIds = groups.SelectMany(g => g).OrderBy(x => x).ToList();
            foreach (var e in GeoMstEdges(byId, allIds))
            {
                int ga = groupOf[e.Item1], gb = groupOf[e.Item2];
                if (ga != gb) adj[ga, gb] = adj[gb, ga] = true;
            }
            bool ClusterAdjacent(List<int> x, List<int> y)
            {
                foreach (int i in x) foreach (int j in y) if (adj[i, j]) return true;
                return false;
            }
            double ClusterDist(List<int> x, List<int> y)
            {
                double best = double.MaxValue;
                foreach (int i in x) foreach (int j in y)
                        best = Math.Min(best, MinPairGeo(groups[i], groups[j], byId));
                return best;
            }
            while (clusters.Count > cTarget)
            {
                int ba = -1, bb = -1; double bd = double.MaxValue;
                for (int a = 0; a < clusters.Count; a++)
                    for (int b = a + 1; b < clusters.Count; b++)
                    {
                        if (!ClusterAdjacent(clusters[a], clusters[b])) continue;
                        double d = ClusterDist(clusters[a], clusters[b]);
                        if (d < bd - 1e-9 || (Math.Abs(d - bd) <= 1e-9 && (ba < 0 || a < ba || (a == ba && b < bb))))
                        { bd = d; ba = a; bb = b; }
                    }
                if (ba < 0)
                {
                    for (int a = 0; a < clusters.Count; a++)
                        for (int b = a + 1; b < clusters.Count; b++)
                        {
                            double d = ClusterDist(clusters[a], clusters[b]);
                            if (d < bd - 1e-9 || (Math.Abs(d - bd) <= 1e-9 && (ba < 0 || a < ba || (a == ba && b < bb))))
                            { bd = d; ba = a; bb = b; }
                        }
                }
                if (ba < 0) break;
                clusters[ba].AddRange(clusters[bb]);
                clusters.RemoveAt(bb);
            }
            clusters = clusters.OrderBy(c => c.Min(i => groups[i].Min())).ToList();
            var result = new int[P];
            for (int c = 0; c < clusters.Count; c++)
                foreach (int pi in clusters[c]) result[pi] = c + 1;
            return result.ToList();
        }

        private void BuildPolitiesAndCultures(WorldState world, string seed)
        {
            // ============ v1.12 4.3：先划政权，再划文化圈 ============
            //   1) 初始聚落 N（12–24）；初始政权数 P = clamp(ceil(N/3), 3, 10)，按地理最近聚类划成 P 个连续政权，每政权 2–5 聚落；
            //   2) 文化圈数 C = 3–4（按种子选，不再绑定 P）；把 P 个政权按地理相邻关系合并为 C 个连续文化组，每组一个文化圈；
            //   3) 每个初始政权只属 1 个文化圈，同一文化圈可有多个相邻政权。
            var byId = world.Settlements.ToDictionary(x => x.Id, x => x);
            var allIds = world.Settlements.OrderBy(x => x.Id).Select(x => x.Id).ToList();
            int n = allIds.Count;

            // v1.12：初始每政权 2–5 个聚落；按“最近邻生长”划分（见 BuildPolityGroupsByNearest）。
            var polityGroups = BuildPolityGroupsByNearest(world, byId, allIds, seed, 2, 5);
            // 规模修正：每政权 2–5（海岛政权同为 2–5）。
            polityGroups = FixPolitySizesByIslandRule(polityGroups, byId, 2, 2, 5);
            polityGroups = FixPolityGlobal(world, polityGroups, byId);
            // 兜底：若仍剩单聚落政权未处理，并入最近政权（不超 5），仍不行就保留（外接断言会报）
            for (int guard = 0; guard < 200; guard++)
            {
                int si = -1;
                for (int i = 0; i < polityGroups.Count; i++) if (polityGroups[i].Count < 2) { si = i; break; }
                if (si < 0) break;
                var only = polityGroups[si];
                double bd = double.MaxValue; int bj = -1;
                for (int j = 0; j < polityGroups.Count; j++)
                {
                    if (j == si) continue;
                    if (polityGroups[j].Count >= 5) continue;
                    double d = MinPairGeo(only, polityGroups[j], byId);
                    if (d < bd) { bd = d; bj = j; }
                }
                if (bj < 0) break;
                polityGroups[bj].AddRange(only); polityGroups.RemoveAt(si);
            }

            // 文化圈 3–4 个（按种子选）；把 P 个相邻政权合并为 C 个连续文化组（4.3）
            int cTarget = (int)(LinguaTide.Engine.Random.HashRng.HashKey(seed + "|culture_count") % 2UL) == 0 ? 3 : 4;
            cTarget = Math.Min(cTarget, polityGroups.Count);
            var cultureOfPolity = MergePolitiesIntoCultures(world, polityGroups, byId, cTarget);
            var cultureNames = _balance.Culture.Names;
            int P = polityGroups.Count;
            int nextPolityId = 1;
            for (int gi = 0; gi < P; gi++)
            {
                var ids = polityGroups[gi].OrderBy(x => x).ToList();
                int cultureId = cultureOfPolity[gi];
                if (world.Cultures.All(c => c.Id != cultureId))
                {
                    var culture = new CultureCircle
                    {
                        Id = cultureId,
                        Name = cultureNames[(cultureId - 1) % cultureNames.Count] + (cultureId > cultureNames.Count ? "其二" : ""),
                        Color = _balance.Culture.Colors[(cultureId - 1) % _balance.Culture.Colors.Count],
                        Status = CultureStatus.Active
                    };
                    world.Cultures.Add(culture);
                }
                world.NextCultureId = Math.Max(world.NextCultureId, cultureId + 1);
                var capital = ids.Select(id => byId[id])
                    .OrderByDescending(s => s.Population).ThenBy(s => s.Id).First();
                int idxInCulture = world.Polities.Count(p => p.StateCultureId == cultureId);
                string cultureName = world.Cultures.First(c => c.Id == cultureId).Name;
                string polityName = idxInCulture == 0
                    ? cultureName + "国"
                    : cultureName + "第" + ToChineseOrdinal(idxInCulture + 1) + "国";
                var polity = new Polity
                {
                    Id = nextPolityId++,
                    Name = polityName,
                    StateCultureId = cultureId,
                    CulturalPolicy = CulturalPolicy.Neutral,
                    CapitalSettlementId = capital.Id,
                    OfficialStandardSettlementId = capital.Id,
                    Legitimacy = _initial.Legitimacy,
                    WarExhaustion = _initial.WarExhaustion,
                    Status = PolityStatus.Active
                };
                world.Polities.Add(polity);
                foreach (int sid in ids)
                {
                    var st = byId[sid];
                    st.PolityId = polity.Id;
                    st.CultureId = cultureId;
                }
            }
            world.Cultures = world.Cultures.OrderBy(c => c.Id).ToList();
            world.NextPolityId = nextPolityId;

            // v1.12：政治层级为 政权 → 聚落 两级；初始 AutonomyLevel=1（普通聚落），首都=0（直属）。
            var capitalIds = new HashSet<int>(world.Polities.Select(p => p.CapitalSettlementId));
            foreach (var st in world.Settlements)
            {
                st.AutonomyLevel = capitalIds.Contains(st.Id) ? 0 : 1;
                st.AutonomyBufferUntilYear = 0;
                st.LinguisticIntegration = 1.0;
                st.Tension = 0.0;
                st.LowLinguisticYears = 0;
                st.OccupiedByPolityId = null;
                st.OccupiedSinceYear = null;
                st.IndependenceYears = 0;
            }

            // 6) 文化特征：按人口加权地形占比，加权无放回抽 2 个
            foreach (var culture in world.Cultures)
            {
                AssignCultureTraits(world, culture, seed);
            }

            // P7 初始文化亲和度：本文化 100，其余文化 0，总和 100。
            foreach (var settlement in world.Settlements)
            {
                var affinities = new Dictionary<int, double>();
                foreach (var culture in world.Cultures)
                    affinities[culture.Id] = culture.Id == settlement.CultureId ? 100.0 : 0.0;
                settlement.CulturalAffinities = affinities;
            }
        }

        private void AssignCultureTraits(WorldState world, CultureCircle culture, string seed)
        {
            var members = world.Settlements.Where(s => s.CultureId == culture.Id).ToList();
            double totalPop = Math.Max(1.0, members.Sum(s => (double)s.Population));
            var shares = new Dictionary<TerrainCode, double>();
            foreach (var t in _config.TerrainOrder)
                shares[t] = members.Where(s => s.Terrain == t).Sum(s => (double)s.Population) / totalPop;

            var weights = new List<double>();
            foreach (var trait in _config.Traits)
            {
                double w = 1.0;
                foreach (var t in _config.TerrainOrder)
                {
                    double affinity;
                    if (trait.TerrainAffinity.TryGetValue(t, out affinity))
                        w += shares[t] * affinity;
                }
                weights.Add(Math.Max(0.0001, w));
            }

            var rng = new RandStream(seed, Stage, "traits:" + culture.Id);
            int first = WeightedPick(weights, rng.Next());
            weights[first] = 0.0;
            int second = WeightedPick(weights, rng.Next());
            if (second == first) second = (first + 1) % weights.Count;

            culture.Trait1 = _config.Traits[first].Code;
            culture.Trait2 = _config.Traits[second].Code;
        }

        private static int WeightedPick(List<double> weights, double u)
        {
            double total = weights.Sum();
            if (total <= 0) return 0;
            double target = u * total;
            double acc = 0.0;
            for (int i = 0; i < weights.Count; i++)
            {
                acc += weights[i];
                if (target < acc && weights[i] > 0) return i;
            }
            for (int i = weights.Count - 1; i >= 0; i--)
                if (weights[i] > 0) return i;
            return 0;
        }





        private double GeoNearestTo(List<int> group, int vertex, Dictionary<int, Settlement> byId)
        {
            double best = double.MaxValue;
            foreach (int u in group)
            {
                if (u == vertex) continue;
                double d = GeoDistance(byId[u], byId[vertex]);
                if (d < best) best = d;
            }
            return best;
        }





        private double MinPairGeo(List<int> a, List<int> b, Dictionary<int, Settlement> byId)
        {
            double best = double.MaxValue;
            foreach (int x in a)
                foreach (int y in b)
                {
                    double d = GeoDistance(byId[x], byId[y]);
                    if (d < best) best = d;
                }
            return best;
        }


        private double GeoDistance(Settlement a, Settlement b) =>
            Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

        private double GeoNearest(List<int> group, int vertex, Dictionary<int, Settlement> byId)
        {
            Settlement v = byId[vertex];
            double best = double.MaxValue;
            foreach (int u in group)
            {
                if (u == vertex) continue;
                double d = GeoDistance(byId[u], v);
                if (d < best) best = d;
            }
            return best;
        }





        /// <summary>
        /// v1.12：初始词库按"语言分层演化"生成（不是全图同形，也不是无意义改字母）。
        /// 同源的 20 个核心词，走三层不同的历史路径（目标：政权内≈85、圈内≈60、跨文化≈40）：
        ///   ① 文化圈音变：元音系统平移 + 约 20% 核心词辅音平移（同圈所有聚落一致）
        ///   ② 政权方言：约 65% 核心词再移一次元音（同政权共享）
        ///   ③ 聚落口音：非首都再改约 30% 核心词的一个辅音（各自不同）
        /// </summary>
        private void InitializeMeaningsAndLexicon(WorldState world)
        {
            foreach (var m in _config.Meanings.OrderBy(x => x.Id))
            {
                world.Meanings.Add(new WorldMeaning
                {
                    Id = m.Id,
                    Code = m.Code,
                    Name = m.Name,
                    ProtoTokens = new List<string>(m.Tokens)
                });
            }

            var protoList = world.Meanings.OrderBy(x => x.Id).ToList();
            string[] vowels = { "a", "e", "i", "o", "u" };
            string[] consonants = { "p", "b", "t", "d", "k", "g", "f", "s", "h", "m", "n", "l", "sh" };

            // 每个文化圈一套"元音系统平移"(cv) + 一套"辅音系统平移"(cc)；
            // 同文化圈共享这两层 → 圈内同源。圈间平移量互不相同 → 跨文化明显不同。
            var cultures = world.Cultures.OrderBy(c => c.Id).ToList();
            var cVowel = new Dictionary<int, int>();
            var cCons = new Dictionary<int, int>();
            for (int ci = 0; ci < cultures.Count; ci++)
            {
                // 元音 5 个：圈序 1..5 取不同移位；>5 时回绕
                cVowel[cultures[ci].Id] = 1 + (ci % (vowels.Length - 1));      // 1..4
                cCons[cultures[ci].Id] = 1 + ((ci * 2) % (consonants.Length - 1));
            }
            // 每个政权一套"方言移位"：只作用于本政权的一部分核心词（同政权共享）
            //   → 圈内不同政权间 ≈60、同政权内 ≈85
            //   dsel: 哪些词参与（约 55%，按政权+词确定性）；dshift: 元音移位量（按政权，2..4）
            foreach (var st in world.Settlements.OrderBy(x => x.Id))
            {
                var polity = world.Polities.FirstOrDefault(p => p.Id == st.PolityId);
                bool isCapital = polity != null && polity.CapitalSettlementId == st.Id;
                int cv = cVowel.ContainsKey(st.CultureId) ? cVowel[st.CultureId] : 0;
                int cc = cCons.ContainsKey(st.CultureId) ? cCons[st.CultureId] : 0;
                int polityId = polity != null ? polity.Id : 0;
                for (int idx = 0; idx < protoList.Count; idx++)
                {
                    var m = protoList[idx];
                    var tokens = new List<string>(m.ProtoTokens);

                    // ① 文化圈音变（圈内全部聚落一致）：元音统一平移 cv
                    for (int i = 0; i < tokens.Count; i++)
                    {
                        int vi = Array.IndexOf(vowels, tokens[i]);
                        if (vi >= 0) tokens[i] = vowels[(vi + cv) % vowels.Length];
                    }
                    // ② 文化圈的辅音音变：只作用于约 30% 词（避免跨文化掉到个位数），按圈+词确定性选取
                    var crng = new RandStream(world.Seed, "WORLD_GEN", "culture-cons:" + st.CultureId + ":" + m.Id);
                    if (crng.Next() < 0.20)
                    {
                        for (int i = 0; i < tokens.Count; i++)
                        {
                            int ci2 = Array.IndexOf(consonants, tokens[i]);
                            if (ci2 < 0) continue;
                            tokens[i] = consonants[(ci2 + cc) % consonants.Length];
                            break;
                        }
                    }
                    // ③ 政权方言：同政权共享，只改约 50% 核心词（元音再移一次）
                    //    → 圈内不同政权间 ≈60；同政权 ≈85（首都/非首都同方言）
                    var prng = new RandStream(world.Seed, "WORLD_GEN", "polity-dialect:" + polityId + ":" + m.Id);
                    if (prng.Next() < 0.65)
                    {
                        int shift = 1 + prng.NextInt(vowels.Length - 1);
                        for (int i = tokens.Count - 1; i >= 0; i--)
                        {
                            int vi3 = Array.IndexOf(vowels, tokens[i]);
                            if (vi3 < 0) continue;
                            tokens[i] = vowels[(vi3 + shift) % vowels.Length];
                            break;
                        }
                    }
                    // ④ 聚落口音：非首都，再改约 30% 核心词的一个辅音（各自不同；同政权内多数聚落共享 → 政权内 ≈85）
                    if (!isCapital)
                    {
                        var srng = new RandStream(world.Seed, "WORLD_GEN", "settle-accent:" + st.Id + ":" + m.Id);
                        if (srng.Next() < 0.30)
                        {
                            int shift2 = 1 + srng.NextInt(consonants.Length - 1);
                            for (int i = 0; i < tokens.Count; i++)
                            {
                                int ci3 = Array.IndexOf(consonants, tokens[i]);
                                if (ci3 < 0) continue;
                                tokens[i] = consonants[(ci3 + shift2) % consonants.Length];
                                break;
                            }
                        }
                    }
                    world.Lexicon.Add(new LexiconEntry
                    {
                        SettlementId = st.Id,
                        MeaningId = m.Id,
                        FormTokens = tokens,
                        CurrentForm = string.Concat(tokens),
                        UpdatedYear = 0,
                        UpdatedCause = "PROTO"
                    });
                }
            }
        }

        private static void Shuffle(string seed, string code, List<int> items)
        {
            for (int i = items.Count - 1; i > 0; i--)
            {
                var rng = new RandStream(seed, Stage, code + ":" + i);
                int j = rng.NextInt(i + 1);
                int tmp = items[i];
                items[i] = items[j];
                items[j] = tmp;
            }
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        private static double Distance(Settlement a, Settlement b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static double DistanceSquared(Point a, Point b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }

        private static string EdgeKey(int a, int b)
        {
            return (a < b ? a + ":" + b : b + ":" + a);
        }

        private sealed class Point
        {
            public int X { get; set; }
            public int Y { get; set; }
        }

        private sealed class EdgeCandidate
        {
            public int A { get; set; }
            public int B { get; set; }
            public RouteTypeDef RouteType { get; set; }
            public double Cost { get; set; }
        }

        private sealed class WeightedEdge
        {
            public int Other { get; set; }
            public double Cost { get; set; }
        }

        private sealed class DisjointSet
        {
            private readonly int[] _parent;
            private readonly int[] _rank;

            public DisjointSet(int count)
            {
                _parent = new int[count + 1];
                _rank = new int[count + 1];
                for (int i = 0; i <= count; i++) _parent[i] = i;
            }

            public int Find(int x)
            {
                while (_parent[x] != x)
                {
                    _parent[x] = _parent[_parent[x]];
                    x = _parent[x];
                }
                return x;
            }

            public bool Union(int a, int b)
            {
                int ra = Find(a);
                int rb = Find(b);
                if (ra == rb) return false;
                if (_rank[ra] < _rank[rb]) { int t = ra; ra = rb; rb = t; }
                _parent[rb] = ra;
                if (_rank[ra] == _rank[rb]) _rank[ra]++;
                return true;
            }
        }
    }
}
