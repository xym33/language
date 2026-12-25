using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Random;

namespace LinguaTide.Engine.Politics
{
    /// <summary>
    /// v1.6 §4.5 人口系统：承载力与 Logistic 增长、超载外流、拥挤损耗、三类灾害、
    /// 战役伤亡转人口、难民、迁移对文化（人口加权混合 + CultureLeadYears）与语言（按比例词形通道）的影响，
    /// 以及 §4.4 的聚落新建/废弃。全部随机由世界线种子派生；人口恒 ≥ 0。
    /// </summary>
    public sealed class PopulationService
    {
        private readonly GameConfig _config;
        private readonly LanguageEngine _language;

        public PopulationService(GameConfig config, LanguageEngine language = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _language = language ?? new LanguageEngine(config);
        }

        // ---------- 4.5.1 地形参数 ----------

        public static double KBase(TerrainCode t)
        {
            switch (t)
            {
                case TerrainCode.Plain: return 270;
                case TerrainCode.Valley: return 230;
                case TerrainCode.Coast: return 250;
                case TerrainCode.Hills: return 150;
                case TerrainCode.Wetland: return 110;
                case TerrainCode.Island: return 85;
                default: return 150;
            }
        }

        public static double GrowthRate(TerrainCode t)
        {
            switch (t)
            {
                case TerrainCode.Plain: return 0.008;
                case TerrainCode.Valley: return 0.007;
                case TerrainCode.Coast: return 0.008;
                case TerrainCode.Hills: return 0.005;
                case TerrainCode.Wetland: return 0.004;
                case TerrainCode.Island: return 0.005;
                default: return 0.005;
            }
        }

        public static double EraK(Era era)
        {
            switch (era)
            {
                case Era.Script: return 1.10;
                case Era.Print: return 1.20;
                case Era.Broadcast: return 1.30;
                default: return 1.00;
            }
        }

        public double ComputeKEff(WorldState world, Settlement s, int year)
        {
            double kBase = KBase(s.Terrain);
            // v1.9：承载力趋势按世界年份分段线性抬升（60/150/240 → 1.10/1.20/1.30），240 年后封顶进入饱和期。
            double eraK = Timeline.CapacityTrend(year);
            double tradeK = 1.0;
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == s.PolityId
                && p.Status == PolityStatus.Active);
            // v1.10：特殊位置承载力更高——首都 ×1.20。
            var pconf = _config.Balance.Politics;
            double specialK = 1.0;
            bool isCapital = polity != null && PoliticsYearService.EffectiveCapitalId(world, polity) == s.Id;
            // v1.12：只有首都承载加成。
            if (isCapital) specialK = pconf.CapitalCapacityBonus;
            if (polity != null && world.PolityRelations.Any(r => r.TradeAgreement
                && (r.PolityAId == polity.Id || r.PolityBId == polity.Id)))
                tradeK = 1.08;
            double maxInfra = 0;
            foreach (var route in world.Routes.OrderBy(r => r.Id))
            {
                if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= year) continue;
                if (route.FromSettlementId != s.Id && route.ToSettlementId != s.Id) continue;
                if (route.InfraBonus > maxInfra) maxInfra = route.InfraBonus;
            }
            double infraK = 1.0 + 0.40 * Math.Min(0.25, maxInfra);
            if (infraK > 1.10) infraK = 1.10;
            double k = kBase * eraK * specialK * tradeK * infraK;
            double cap = 2.0 * kBase;
            return Math.Min(k, cap);
        }

        // ---------- 年度入口（tick 第 11 步） ----------

        public void RunYear(WorldState world, int year)
        {
            if (world == null) return;
            foreach (var s in world.Settlements.Where(x => x.Status == SettlementStatus.Active)
                .OrderBy(x => x.Id).ToList())
                ApplyGrowth(world, s, year);

            ApplyOverspill(world, year);
            ApplyCrowdingLoss(world, year);
            ApplyDisasters(world, year);
            TryFoundSettlements(world, year);
            CheckAbandonment(world, year);
            ApplyMigrationsAndWords(world, year);
        }

        private void ApplyGrowth(WorldState world, Settlement s, int year)
        {
            double k = ComputeKEff(world, s, year);
            if (k <= 0) return;
            double u = s.Population / k;
            double rEff = GrowthRate(s.Terrain) * _config.Balance.Politics.GrowthRateMultiplier;
            Polity polity = world.Polities.FirstOrDefault(p => p.Id == s.PolityId
                && p.Status == PolityStatus.Active);
            bool occupied = s.OccupiedByPolityId.HasValue && s.OccupiedByPolityId.Value != s.PolityId;
            if (polity != null)
            {
                if (polity.IsAtWar || occupied) rEff *= 0.5;
                if (PoliticsYearService.EffectiveCapitalId(world, polity) == s.Id) rEff *= 1.15;
                if (polity.LastWarEndYear.HasValue && year - polity.LastWarEndYear.Value <= 5)
                    rEff *= 1.3;
            }
            if (s.IsBlockaded)
            {
                // 4.5.5：封锁聚落增长为 0 且每年 −0.8%
                ApplyPermilleDelta(s, -s.Population * 0.008);
                return;
            }
            if (u >= 1.0) return; // 交给外流、拥挤损耗与灾害
            double dg = s.Population * rEff * (1.0 - u);
            ApplyPermilleDelta(s, dg);
        }

        private static void ApplyPermilleDelta(Settlement s, double dg)
        {
            long milli = (long)Math.Round(dg * 1000.0, MidpointRounding.AwayFromZero);
            long total = s.PopRemainderPermille + milli;
            long add = (long)Math.Floor(total / 1000.0);
            s.PopRemainderPermille = (int)(total - add * 1000);
            s.Population = Math.Max(0, s.Population + (int)add);
        }

        // ---------- 4.5.2 超载外流（两遍扫描） ----------

        private sealed class OverspillPlan
        {
            public int SourceId;
            public int Out;
            public List<KeyValuePair<int, int>> Targets = new List<KeyValuePair<int, int>>();
        }

        private void ApplyOverspill(WorldState world, int year)
        {
            var pconf = _config.Balance.Politics;
            var byId = world.Settlements.ToDictionary(x => x.Id, x => x);
            var active = world.Settlements.Where(x => x.Status == SettlementStatus.Active)
                .OrderBy(x => x.Id).ToList();
            var plans = new List<OverspillPlan>();

            // 第一遍：只读快照，计算每个来源的外流意愿与分配。
            foreach (var s in active)
            {
                if (s.IsBlockaded) continue;
                double k = ComputeKEff(world, s, year);
                if (k <= 0) continue;
                double u = s.Population / k;
                // 人口压力外流（v1.10：阈值默认 0.80，1.10 封顶 3%/年；可由 BalanceConfig.politics 校准）。
                var pol = _config.Balance.Politics;
                double uStart = pol.PressureMigrationStart;
                if (u <= uStart) continue;
                double uSpan = Math.Max(1e-6, pol.PressureMigrationFullAt - uStart);
                double m = Math.Max(0, Math.Min(pol.PressureMigrationMaxRate,
                    pol.PressureMigrationBaseRate
                    + (pol.PressureMigrationMaxRate - pol.PressureMigrationBaseRate) * (u - uStart) / uSpan));
                // v1.10：超过阈值后至少外流 1 人/年（避免 pop×m<1 时取整为 0，外流长期被抹平）。
                int desire = Math.Max(1, (int)Math.Floor(s.Population * m));
                if (desire <= 0) continue;

                Polity owner = world.Polities.FirstOrDefault(p => p.Id == s.PolityId
                    && p.Status == PolityStatus.Active);
                var cands = new List<Tuple<int, double, int>>(); // targetId, weight, accept
                foreach (var route in world.Routes.OrderBy(r => r.Id))
                {
                    if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= year) continue;
                    int otherId = route.FromSettlementId == s.Id ? route.ToSettlementId
                        : route.ToSettlementId == s.Id ? route.FromSettlementId : 0;
                    if (otherId == 0) continue;
                    Settlement d;
                    if (!byId.TryGetValue(otherId, out d) || d.Status != SettlementStatus.Active) continue;
                    if (d.IsBlockaded) continue;
                    if (owner != null && d.PolityId != owner.Id && IsAtWar(world, owner.Id, d.PolityId)) continue;
                    if (d.OccupiedByPolityId.HasValue && d.OccupiedByPolityId.Value != d.PolityId)
                        continue;
                    double kd = ComputeKEff(world, d, year);
                    // v1.10：特殊位置接收上限更高——首都 1.00K、其他 0.95K。
                    Polity dOwner = world.Polities.FirstOrDefault(p => p.Id == d.PolityId
                        && p.Status == PolityStatus.Active);
                    bool dCapital = dOwner != null && PoliticsYearService.EffectiveCapitalId(world, dOwner) == d.Id;
                    double receptionCap = dCapital ? pconf.CapitalReceptionCap
                        : pconf.DefaultReceptionCap;
                    double accept = receptionCap * kd - d.Population;
                    if (accept <= 0) continue;
                    double t = Math.Max(0, Math.Min(1.0, route.Passability + route.InfraBonus));
                    double weight = t * accept;
                    if (weight <= 0) continue;
                    cands.Add(Tuple.Create(d.Id, weight, (int)Math.Floor(accept)));
                }
                if (cands.Count == 0) continue;

                bool samePolity = owner != null && cands.Any(c => byId[c.Item1].PolityId == owner.Id);
                if (samePolity)
                    cands = cands.Where(c => byId[c.Item1].PolityId == owner.Id).ToList();
                else if (owner != null)
                {
                    cands = cands.Where(c =>
                    {
                        PolityRelation rel = world.PolityRelations.FirstOrDefault(r =>
                            Math.Min(r.PolityAId, r.PolityBId) == Math.Min(owner.Id, byId[c.Item1].PolityId)
                            && Math.Max(r.PolityAId, r.PolityBId) == Math.Max(owner.Id, byId[c.Item1].PolityId));
                        return rel != null && rel.Value >= 0;
                    }).ToList();
                    if (cands.Count == 0) continue;
                }
                if (cands.Count == 0) continue;

                double totalW = cands.Sum(c => c.Item2);
                int remain = desire;
                var shares = new List<int>();
                foreach (var c in cands)
                {
                    int share = (int)Math.Floor(desire * (c.Item2 / totalW));
                    share = Math.Min(share, c.Item3);
                    shares.Add(share);
                    remain -= share;
                }
                // 余数给：先补有权重但尚未到 accept 上限者，按权重降序（同权重按 Id）
                while (remain > 0)
                {
                    int bestIdx = -1;
                    double bestW = -1;
                    for (int i = 0; i < cands.Count; i++)
                    {
                        if (shares[i] >= cands[i].Item3) continue;
                        if (cands[i].Item2 > bestW + 1e-12
                            || (Math.Abs(cands[i].Item2 - bestW) <= 1e-12
                                && (bestIdx < 0 || cands[i].Item1 < cands[bestIdx].Item1)))
                        {
                            bestW = cands[i].Item2;
                            bestIdx = i;
                        }
                    }
                    if (bestIdx < 0) break;
                    shares[bestIdx]++;
                    remain--;
                }
                int outTotal = shares.Sum();
                if (outTotal <= 0) continue;
                var plan = new OverspillPlan { SourceId = s.Id, Out = outTotal };
                for (int i = 0; i < cands.Count; i++)
                {
                    if (shares[i] > 0)
                        plan.Targets.Add(new KeyValuePair<int, int>(cands[i].Item1, shares[i]));
                }
                plans.Add(plan);
            }

            // 第二遍：统一应用。
            foreach (var plan in plans)
            {
                Settlement src = byId[plan.SourceId];
                src.Population = Math.Max(0, src.Population - plan.Out);
                foreach (var kv in plan.Targets)
                {
                    Settlement dst = byId[kv.Key];
                    dst.Population += kv.Value;
                    world.PendingMigrations.Add(new MigrationPending
                    {
                        FromSettlementId = src.Id,
                        ToSettlementId = dst.Id,
                        Amount = kv.Value,
                        Kind = "OVERSPILL"
                    });
                }
                if (plan.Out >= 5)
                {
                    int topTarget = plan.Targets.OrderByDescending(t => t.Value).ThenBy(t => t.Key)
                        .First().Key;
                    world.Events.Add(new WorldEvent
                    {
                        Id = world.NextEventId++,
                        Year = year,
                        EventType = "MIGRATION",
                        Title = src.Name + " 外流 " + plan.Out + " 人",
                        Description = "主要目的地 #" + topTarget,
                        SettlementId = src.Id
                    });
                }
            }
        }

        // ---------- 4.5.3 拥挤损耗 ----------

        private void ApplyCrowdingLoss(WorldState world, int year)
        {
            foreach (var s in world.Settlements.Where(x => x.Status == SettlementStatus.Active)
                .OrderBy(x => x.Id).ToList())
            {
                double k = ComputeKEff(world, s, year);
                if (s.Population <= k) continue;
                double loss = 0.02 * (s.Population - k);
                ApplyPermilleDelta(s, -loss);
            }
        }

        // ---------- 4.5.4 灾害 ----------

        private void ApplyDisasters(WorldState world, int year)
        {
            var triggered = new List<Tuple<int, string, double, double>>(); // sid, type, lossMin, lossMax
            foreach (var s in world.Settlements.Where(x => x.Status == SettlementStatus.Active)
                .OrderBy(x => x.Id).ToList())
            {
                double k = Math.Max(1, ComputeKEff(world, s, year));
                double u = s.Population / k;
                if (s.Population >= 70
                    && (!s.LastPlagueYear.HasValue || year - s.LastPlagueYear.Value >= 30))
                {
                    double p = 0.0015 * Math.Max(0.5, u);
                    if (HashRng.Uniform01(world.Seed, year, "POP_DISASTER", "PLAGUE:" + s.Id, s.Id, 0) < p)
                        triggered.Add(Tuple.Create(s.Id, "PLAGUE", 0.08, 0.15));
                }
                if (!s.LastFamineYear.HasValue || year - s.LastFamineYear.Value >= 15)
                {
                    double p = 0.0035;
                    Polity polity = world.Polities.FirstOrDefault(x => x.Id == s.PolityId);
                    if ((polity != null && polity.IsAtWar)) p *= 1.5;
                    if (s.OccupiedByPolityId.HasValue) p *= 1.5;
                    if (s.Terrain == TerrainCode.Hills || s.Terrain == TerrainCode.Wetland
                        || s.Terrain == TerrainCode.Island) p *= 1.3;
                    if (polity != null && world.PolityRelations.Any(r => r.TradeAgreement
                        && (r.PolityAId == polity.Id || r.PolityBId == polity.Id))) p *= 0.8;
                    if (HashRng.Uniform01(world.Seed, year, "POP_DISASTER", "FAMINE:" + s.Id, s.Id, 0) < p)
                        triggered.Add(Tuple.Create(s.Id, "FAMINE", 0.04, 0.10));
                }
                if ((s.Terrain == TerrainCode.Valley || s.Terrain == TerrainCode.Coast
                        || s.Terrain == TerrainCode.Island)
                    && (!s.LastFloodYear.HasValue || year - s.LastFloodYear.Value >= 15))
                {
                    if (HashRng.Uniform01(world.Seed, year, "POP_DISASTER", "FLOOD:" + s.Id, s.Id, 0) < 0.0020)
                        triggered.Add(Tuple.Create(s.Id, "FLOOD", 0.02, 0.06));
                }
            }
            // 全图每年至多 2 起：按（聚落 Id 升序，类型顺序）取前 2。
            var chosen = triggered.OrderBy(t => t.Item1)
                .ThenBy(t => t.Item2 == "PLAGUE" ? 0 : t.Item2 == "FAMINE" ? 1 : 2)
                .Take(2).ToList();
            var byId = world.Settlements.ToDictionary(x => x.Id, x => x);
            foreach (var ev in chosen)
            {
                Settlement s = byId[ev.Item1];
                double sev = ev.Item3 + (ev.Item4 - ev.Item3)
                    * HashRng.Uniform01(world.Seed, year, "POP_DISASTER", "SEV:" + ev.Item2 + ":" + s.Id, s.Id, 0);
                long loss = (long)Math.Round(s.Population * sev, MidpointRounding.AwayFromZero);
                s.Population = (int)Math.Max(0, s.Population - loss);
                if (ev.Item2 == "PLAGUE") s.LastPlagueYear = year;
                else if (ev.Item2 == "FAMINE") s.LastFamineYear = year;
                else s.LastFloodYear = year;
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = ev.Item2,
                    Title = s.Name + " 遭遇" + (ev.Item2 == "PLAGUE" ? "瘟疫" : ev.Item2 == "FAMINE" ? "饥荒" : "水患"),
                    Description = "人口损失约 " + sev.ToString("P0"),
                    SettlementId = s.Id
                });
            }
        }

        // ---------- 4.4 聚落新建 ----------

        private void TryFoundSettlements(WorldState world, int year)
        {
            var gen = _config.Balance.WorldGen;
            int mapSize = gen != null && gen.MapSize > 0 ? gen.MapSize : 1000;
            foreach (var polity in world.Polities.Where(p => p.Status == PolityStatus.Active)
                .OrderBy(p => p.Id).ToList())
            {
                if (polity.IsAtWar) continue;
                if (polity.LastFoundSettlementYear.HasValue
                    && year - polity.LastFoundSettlementYear.Value < 20) continue;
                var members = world.Settlements.Where(s => s.PolityId == polity.Id
                    && s.Status == SettlementStatus.Active).OrderBy(s => s.Id).ToList();
                if (members.Count == 0) continue;

                Settlement bestMother = null;
                TerrainCode chosenTerrain = TerrainCode.Plain;
                double bestTerrainFactor = 0;
                foreach (var m in members)
                {
                    double kEff = ComputeKEff(world, m, year);
                    double threshold = Math.Max(80, 0.45 * kEff);
                    if (m.Population < threshold) continue;
                    bool hasRoute = world.Routes.Any(r =>
                        !(r.DisabledUntilYear.HasValue && r.DisabledUntilYear.Value >= year)
                        && ((r.FromSettlementId == m.Id && IsActiveNeighbor(world, r.ToSettlementId))
                            || (r.ToSettlementId == m.Id && IsActiveNeighbor(world, r.FromSettlementId)))
                        && Math.Max(0, Math.Min(1.0, r.Passability + r.InfraBonus)) >= 0.5);
                    if (!hasRoute) continue;
                    TerrainCode terrain;
                    double factor;
                    if (!PickFoundTerrain(world, m.Terrain, out terrain, out factor)) continue;
                    if (bestMother == null || m.Population > bestMother.Population
                        || (m.Population == bestMother.Population && m.Id < bestMother.Id))
                    {
                        bestMother = m;
                        chosenTerrain = terrain;
                        bestTerrainFactor = factor;
                    }
                }
                if (bestMother == null) continue;
                double prob = 0.02 * bestTerrainFactor * (HasTrait(world, polity, CultureTraitCode.Builder) ? 1.2 : 1.0);
                if (HashRng.Uniform01(world.Seed, year, "POP_FOUND", "p:" + polity.Id, polity.Id, 0) >= prob)
                    continue;

                FoundSettlement(world, polity, bestMother, chosenTerrain, year, mapSize);
                polity.LastFoundSettlementYear = year;
            }
        }

        private static bool IsActiveNeighbor(WorldState world, int settlementId)
        {
            Settlement s = world.Settlements.FirstOrDefault(x => x.Id == settlementId);
            return s != null && s.Status == SettlementStatus.Active;
        }

        private bool PickFoundTerrain(WorldState world, TerrainCode motherTerrain,
            out TerrainCode terrain, out double factor)
        {
            terrain = motherTerrain;
            factor = TerrainFoundFactor(motherTerrain);
            if (TerrainCount(world, motherTerrain) < TerrainCap(motherTerrain)) return true;
            TerrainCode best = TerrainCode.Plain;
            double bestFactor = -1;
            foreach (var tv in _config.Terrains.OrderBy(t => (int)t.Key))
            {
                TerrainDef def = tv.Value;
                if (TerrainCount(world, def.Code) >= TerrainCap(def.Code)) continue;
                double f = TerrainFoundFactor(def.Code);
                if (f > bestFactor + 1e-12)
                {
                    bestFactor = f;
                    best = def.Code;
                }
            }
            if (bestFactor < 0) return false;
            terrain = best;
            factor = bestFactor;
            return true;
        }

        private static double TerrainFoundFactor(TerrainCode t)
        {
            switch (t)
            {
                case TerrainCode.Plain: return 1.5;
                case TerrainCode.Valley: return 1.2;
                case TerrainCode.Coast: return 1.2;
                case TerrainCode.Hills: return 1.0;
                case TerrainCode.Wetland: return 0.7;
                case TerrainCode.Island: return 0.4;
                default: return 1.0;
            }
        }

        private int TerrainCount(WorldState world, TerrainCode t)
        {
            return world.Settlements.Count(s => s.Terrain == t && s.Status != SettlementStatus.Abandoned
                && s.Status != SettlementStatus.Ruins);
        }

        private int TerrainCap(TerrainCode t)
        {
            TerrainDef def = _config.Terrain(t);
            return def != null && def.MaxCount > 0 ? def.MaxCount : 3;
        }

        private static bool HasTrait(WorldState world, Polity polity, CultureTraitCode trait)
        {
            CultureCircle c = world.Cultures.FirstOrDefault(x => x.Id == polity.StateCultureId);
            return c != null && (c.Trait1 == trait || c.Trait2 == trait);
        }

        private sealed class Point2
        {
            public int X;
            public int Y;
        }

        /// <summary>v1.12：在所属政权范围内为新城选址：优先在母城附近 30–120 内，距所有活跃聚落 ≥ 25，且距本政权任一聚落 ≤ 160（视作本方领土）。</summary>
        private Point2 FindFoundSpot(WorldState world, Settlement mother, int mapSize, int salt)
        {
            var active = world.Settlements.Where(s => s.Status == SettlementStatus.Active).ToList();
            var own = active.Where(s => s.PolityId == mother.PolityId).ToList();
            // v1.12b：最小间距与初始生成一致（WorldGen.minSettlementSpacing，55）；
            // 新城须落在本方领土（距本政权任一聚落 ≤ 160），不得落在别国 Voronoi 领土内，避免产生飞地。
            int spacing = _config.Balance.WorldGen != null ? _config.Balance.WorldGen.MinSettlementSpacing : 55;
            double minSep2 = spacing * spacing;
            for (int attempt = 0; attempt < 600; attempt++)
            {
                string key = "found_spot|" + mother.Id + "|" + salt + "|" + attempt;
                int range = Math.Max(120, spacing * 3);
                int span = 2 * range + 1;
                int dx = (int)((HashRng.HashKey(key + "x") % (ulong)span)) - range;
                int dy = (int)((HashRng.HashKey(key + "y") % (ulong)span)) - range;
                if (dx * dx + dy * dy < (spacing / 2) * (spacing / 2)) continue;
                int x = mother.X + dx;
                int y = mother.Y + dy;
                if (x < 20 || x > mapSize - 20 || y < 20 || y > mapSize - 20) continue;
                bool tooClose = false;
                foreach (var s in active)
                {
                    long ddx = x - s.X, ddy = y - s.Y;
                    if (ddx * ddx + ddy * ddy < minSep2) { tooClose = true; break; }
                }
                if (tooClose) continue;
                // v1.12c：只要在所属政权范围内即可（不要求与母城同省）；最近聚落须为本政权聚落。
                Settlement nearestOwn = NearestActive(world, x, y, mother.PolityId);
                if (nearestOwn == null || nearestOwn.PolityId != mother.PolityId) continue;
                Settlement nearestAny = NearestActive(world, x, y, 0);
                if (nearestAny != null && nearestAny.PolityId != mother.PolityId) continue;
                return new Point2 { X = x, Y = y };
            }
            return null;
        }

        private static long Dist2(int x, int y, Settlement s)
        {
            long dx = x - s.X, dy = y - s.Y;
            return dx * dx + dy * dy;
        }

        private static Settlement NearestActive(WorldState world, int x, int y, int polityId)
        {
            Settlement best = null;
            long bestD = long.MaxValue;
            foreach (var s in world.Settlements.Where(s => s.Status == SettlementStatus.Active))
            {
                if (polityId != 0 && s.PolityId != polityId) continue;
                long d = Dist2(x, y, s);
                if (d < bestD || (d == bestD && best != null && s.Id < best.Id)) { bestD = d; best = s; }
            }
            return best;
        }

        private void FoundSettlement(WorldState world, Polity polity, Settlement mother,
            TerrainCode terrain, int year, int mapSize)
        {
            int newId = world.NextSettlementId++;
            int move = Math.Max(25, (int)Math.Floor(mother.Population * 0.25));
            move = Math.Min(move, mother.Population - 1);
            if (move < 25) return;
            // v1.12：新建聚落只能在所属政权范围内选址，且与其他聚落保持间距（原实现随机偏移 ±60 可能落到他国领土或贴住邻城）。
            Point2 spot = FindFoundSpot(world, mother, mapSize, newId);
            if (spot == null) return;
            TerrainCode foundedTerrain = terrain;
            Settlement near = NearestActive(world, spot.X, spot.Y, 0);
            if (near != null) foundedTerrain = near.Terrain;
            mother.Population -= move;

            // v1.13 领土连续：新聚落接到"所属政权现有聚落中与它最近的一个"（不一定是母城），
            // 这样新聚落始终紧贴本国已有领土，不会因母城与他国飞地夹住而脱离。
            Settlement ownNearest = NearestActive(world, spot.X, spot.Y, mother.PolityId) ?? mother;
            RouteTypeDef rt = _config.RouteFor(ownNearest.Terrain, foundedTerrain);
            var child = new Settlement
            {
                Id = newId,
                Name = MakeName(world, foundedTerrain, newId),
                Terrain = foundedTerrain,
                CultureId = mother.CultureId,
                PolityId = mother.PolityId,
                Population = move,
                X = spot.X,
                Y = spot.Y,
                LanguageIdentity = mother.LanguageIdentity,
                PoliticalLoyalty = Math.Min(60, mother.PoliticalLoyalty - 5),
                Prestige = 0.5,
                MixedCulture = false,
                Status = SettlementStatus.Active,
                FoundedYear = year,
                ParentSettlementId = mother.Id,
                CulturalAffinities = mother.CulturalAffinities != null
                    ? new Dictionary<int, double>(mother.CulturalAffinities)
                    : new Dictionary<int, double>()
            };
            child.MixedCulture = child.CulturalAffinities.Values.Count(v => v >= 35) > 1;
            world.Settlements.Add(child);

            // 词库与规则集合继承（例外不复制；规则激活状态重置，按新聚落种子独立扩散）
            var motherLex = world.Lexicon.Where(e => e.SettlementId == mother.Id).OrderBy(e => e.MeaningId).ToList();
            foreach (var e in motherLex)
            {
                world.Lexicon.Add(new LexiconEntry
                {
                    SettlementId = newId,
                    MeaningId = e.MeaningId,
                    CurrentForm = e.CurrentForm,
                    FormTokens = new List<string>(e.FormTokens),
                    UpdatedYear = year,
                    UpdatedCause = "INHERIT",
                    FormationType = e.FormationType,
                    ComponentsJson = e.ComponentsJson,
                    Gloss = e.Gloss
                });
                world.FormHistory.Add(new FormHistoryEntry
                {
                    Id = world.NextHistoryId++,
                    SettlementId = newId,
                    MeaningId = e.MeaningId,
                    Year = year,
                    Cause = "INHERIT",
                    SourceSettlementId = mother.Id,
                    OldTokens = new List<string>(),
                    NewTokens = new List<string>(e.FormTokens),
                    OldForm = null,
                    NewForm = e.CurrentForm,
                    Detail = "继承自 " + mother.Name
                });
            }
            foreach (var ruleState in mother.Rules.OrderBy(r => r.AcquireOrder).ToList())
            {
                SoundRuleDef ruleDef = _config.SoundRules.FirstOrDefault(r => r.Id == ruleState.RuleId);
                if (ruleDef == null) continue;
                var eligible = new List<int>();
                foreach (var e in motherLex)
                {
                    List<string> toks;
                    if (SoundRuleEvaluator.TryApply(ruleDef, e.FormTokens,
                        _config.Balance.Language.MinTokens, _config.Balance.Language.WordMaxTokens, out toks)
                        && !eligible.Contains(e.MeaningId))
                        eligible.Add(e.MeaningId);
                }
                child.Rules.Add(new SettlementRuleState
                {
                    RuleId = ruleState.RuleId,
                    AcquiredYear = year,
                    AcquireOrder = ruleState.AcquireOrder,
                    Origin = ruleState.Origin,
                    SourceSettlementId = ruleState.SourceSettlementId,
                    EligibleAtAcquire = eligible.Count,
                    MaxChanged = Math.Max(1, (int)Math.Round(eligible.Count * 0.85, MidpointRounding.AwayFromZero)),
                    AppliedCount = 0,
                    EligibleMeaningIds = eligible,
                    AppliedMeaningIds = new List<int>(),
                    ExceptionMeaningIds = new List<int>(),
                    State = RuleState.Active
                });
            }

            world.Routes.Add(new Route
            {
                Id = world.NextRouteId++,
                FromSettlementId = Math.Min(ownNearest.Id, newId),
                ToSettlementId = Math.Max(ownNearest.Id, newId),
                RouteType = rt != null ? rt.Code : RouteTypeCode.PlainRoad,
                RouteTypeName = rt != null ? rt.Name : "道路",
                Passability = rt != null ? rt.Passability : 0.8,
                IsWater = rt != null && rt.IsWater,
                InfraBonus = 0.0
            });
            world.Events.Add(new WorldEvent
            {
                Id = world.NextEventId++,
                Year = year,
                EventType = "SETTLEMENT_FOUNDED",
                Title = mother.Name + " 分出 " + child.Name,
                Description = "迁出 " + move + " 人；继承母聚落词库与规则集合",
                PolityId = polity.Id,
                SettlementId = newId
            });
        }

        private string MakeName(WorldState world, TerrainCode terrain, int id)
        {
            var prefixes = _config.Balance.SettlementPrefixes;
            TerrainDef def = _config.Terrain(terrain);
            string prefix = prefixes != null && prefixes.Count > 0 ? prefixes[(id - 1) % prefixes.Count] : "新";
            string suffix = def != null && def.NameSuffixes != null && def.NameSuffixes.Count > 0
                ? def.NameSuffixes[id % def.NameSuffixes.Count]
                : "庄";
            string name = prefix + suffix;
            if (world.Settlements.Any(s => s.Name == name)) name = name + "·" + id;
            return name;
        }

        // ---------- 4.4 废弃 ----------

        private void CheckAbandonment(WorldState world, int year)
        {
            var byId = world.Settlements.ToDictionary(x => x.Id, x => x);
            foreach (var s in world.Settlements.Where(x => x.Status == SettlementStatus.Active)
                .OrderBy(x => x.Id).ToList())
            {
                if (s.Population < 15) s.LowPopYears++;
                else s.LowPopYears = 0;
                if (s.LowPopYears < 5) continue;

                // 余民按相邻通路 T 权重分流
                var cands = new List<Tuple<int, double>>();
                foreach (var route in world.Routes.OrderBy(r => r.Id))
                {
                    if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= year) continue;
                    int otherId = route.FromSettlementId == s.Id ? route.ToSettlementId
                        : route.ToSettlementId == s.Id ? route.FromSettlementId : 0;
                    if (otherId == 0) continue;
                    Settlement d;
                    if (!byId.TryGetValue(otherId, out d) || d.Status != SettlementStatus.Active) continue;
                    if (d.IsBlockaded) continue;
                    double t = Math.Max(0.01, Math.Min(1.0, route.Passability + route.InfraBonus));
                    if (d.PolityId != s.PolityId) t *= 0.5;
                    cands.Add(Tuple.Create(d.Id, t));
                }
                int total = s.Population;
                s.Population = 0;
                if (cands.Count > 0 && total > 0)
                {
                    double sumW = cands.Sum(c => c.Item2);
                    int remain = total;
                    foreach (var c in cands.OrderBy(c => c.Item1))
                    {
                        int share = (int)Math.Floor(total * (c.Item2 / sumW));
                        share = Math.Min(share, remain);
                        Settlement d = byId[c.Item1];
                        d.Population += share;
                        remain -= share;
                        if (share > 0)
                        {
                            world.PendingMigrations.Add(new MigrationPending
                            {
                                FromSettlementId = s.Id,
                                ToSettlementId = d.Id,
                                Amount = share,
                                Kind = "ABANDON_REFUGEE"
                            });
                        }
                    }
                    if (remain > 0)
                    {
                        var top = cands.OrderByDescending(c => c.Item2).ThenBy(c => c.Item1).First();
                        Settlement d = byId[top.Item1];
                        d.Population += remain;
                        world.PendingMigrations.Add(new MigrationPending
                        {
                            FromSettlementId = s.Id,
                            ToSettlementId = d.Id,
                            Amount = remain,
                            Kind = "ABANDON_REFUGEE"
                        });
                    }
                }
                s.Status = SettlementStatus.Abandoned;
                s.AbandonedYear = year;
                foreach (var route in world.Routes)
                {
                    if (route.FromSettlementId == s.Id || route.ToSettlementId == s.Id)
                        route.DisabledUntilYear = 9999;
                }
                foreach (var house in world.Houses.Where(h => h.SettlementId == s.Id))
                    house.State = HouseState.Destroyed;
                world.Events.Add(new WorldEvent
                {
                    Id = world.NextEventId++,
                    Year = year,
                    EventType = "SETTLEMENT_ABANDONED",
                    Title = s.Name + " 废弃",
                    Description = "余民分流，地形位释放",
                    SettlementId = s.Id
                });
            }
        }

        // ---------- 4.5.6 / 4.5.7 迁移对文化与语言 ----------

        private void ApplyMigrationsAndWords(WorldState world, int year)
        {
            if (world.PendingMigrations.Count == 0) return;
            var pending = world.PendingMigrations.OrderBy(m => m.ToSettlementId)
                .ThenBy(m => m.FromSettlementId).ThenBy(m => m.Kind).ToList();
            var byId = world.Settlements.ToDictionary(x => x.Id, x => x);

            // 4.5.6 迁入地文化亲和度按人口加权混合（汇总当年全部迁入后一次性应用）
            foreach (var group in pending.GroupBy(m => m.ToSettlementId).OrderBy(g => g.Key))
            {
                Settlement dst;
                if (!byId.TryGetValue(group.Key, out dst) || dst.Status != SettlementStatus.Active) continue;
                int inflow = 0;
                var inflowAff = new Dictionary<int, double>();
                foreach (var m in group)
                {
                    Settlement src;
                    if (!byId.TryGetValue(m.FromSettlementId, out src)) continue;
                    if (src.CulturalAffinities == null) continue;
                    inflow += m.Amount;
                    foreach (var kv in src.CulturalAffinities)
                    {
                        if (kv.Value <= 0) continue;
                        double cur;
                        inflowAff.TryGetValue(kv.Key, out cur);
                        inflowAff[kv.Key] = cur + m.Amount * (kv.Value / 100.0);
                    }
                }
                if (dst.CulturalAffinities == null) dst.CulturalAffinities = new Dictionary<int, double>();
                if (inflow > 0)
                {
                    int basePop = Math.Max(0, dst.Population - inflow);
                    var raw = new Dictionary<int, double>();
                    var keys = new HashSet<int>(dst.CulturalAffinities.Keys);
                    foreach (var k in inflowAff.Keys) keys.Add(k);
                    foreach (var cid in keys)
                    {
                        double a;
                        dst.CulturalAffinities.TryGetValue(cid, out a);
                        double add;
                        inflowAff.TryGetValue(cid, out add);
                        double val = basePop * a + add * 100.0;
                        raw[cid] = val / Math.Max(1, dst.Population);
                    }
                    SetAffinitiesNormalized(dst, raw);
                    dst.MixedCulture = dst.CulturalAffinities.Values.Count(v => v >= 35) > 1;
                }
            }

            // 4.5.7 迁移词形（v1.10 累计必触发；v1.11 先按 (S→D) 汇总当年全部迁入再判定一次，
            // 严格保证“每对每年至多 1 词”，避免同对外流与难民两条 pending 同年触发两次）。
            var grouped = pending
                .Where(m => m.Amount > 0)
                .GroupBy(m => m.FromSettlementId + ">" + m.ToSettlementId)
                .Select(g => new
                {
                    FromId = g.First().FromSettlementId,
                    ToId = g.First().ToSettlementId,
                    Amount = g.Sum(m => m.Amount),
                    Cause = g.Any(m => m.Kind == "OVERSPILL")
                            && !g.Any(m => m.Kind == "REFUGEE" || m.Kind == "ABANDON_REFUGEE")
                        ? "MIGRATION"
                        : g.Any(m => m.Kind == "REFUGEE") ? "REFUGEE" : "ABANDON_REFUGEE"
                })
                .OrderBy(x => x.ToId).ThenBy(x => x.FromId).ToList();
            foreach (var g in grouped)
            {
                Settlement dst, src;
                if (!byId.TryGetValue(g.ToId, out dst) || !byId.TryGetValue(g.FromId, out src))
                    continue;
                if (dst.Status != SettlementStatus.Active || src.Status != SettlementStatus.Active) continue;
                string key = g.FromId + ">" + g.ToId;
                int acc;
                world.MigrationWordAccrual.TryGetValue(key, out acc);
                acc += g.Amount;
                int threshold = Math.Max(5, (int)Math.Ceiling(0.08 * Math.Max(1, dst.Population)));
                if (acc < threshold)
                {
                    world.MigrationWordAccrual[key] = acc;
                    continue;
                }
                if (_language.ApplyMigrationForms(world, year, g.FromId, g.ToId, g.Cause))
                    world.MigrationWordAccrual[key] = acc - threshold;
                else
                    world.MigrationWordAccrual[key] = 0;
            }
            world.PendingMigrations.Clear();
        }

        private static void SetAffinitiesNormalized(Settlement dst, Dictionary<int, double> raw)
        {
            double total = raw.Values.Sum(v => Math.Max(0, v));
            if (total <= 0) return;
            var scaled = raw.ToDictionary(kv => kv.Key, kv => Math.Max(0, kv.Value) / total * 100.0);
            // 三位小数 + 最大余数法补足到 100
            var rounded = new Dictionary<int, double>();
            double sum = 0;
            foreach (var kv in scaled.OrderBy(k => k.Key))
            {
                double r = Math.Round(kv.Value, 3, MidpointRounding.AwayFromZero);
                rounded[kv.Key] = r;
                sum += r;
            }
            double diff = Math.Round(100.0 - sum, 3);
            if (Math.Abs(diff) >= 0.001)
            {
                int target = scaled.OrderByDescending(kv => kv.Value - Math.Floor(kv.Value * 1000) / 1000.0)
                    .ThenBy(kv => kv.Key).First().Key;
                rounded[target] = Math.Round(rounded[target] + diff, 3);
            }
            dst.CulturalAffinities = rounded;
        }

        // ---------- 4.5.5 战役伤亡 / 难民（由 PoliticsYearService 在战争结算中调用） ----------

        public static void ApplyCasualties(WorldState world, IEnumerable<int> polityIds, int casualties)
        {
            if (casualties <= 0) return;
            var ids = new HashSet<int>(polityIds);
            var pool = world.Settlements.Where(s => s.Status == SettlementStatus.Active
                && ids.Contains(s.PolityId)).OrderBy(s => s.Id).ToList();
            // 被占领省不计（与兵源口径一致）
            pool = pool.Where(s => !s.OccupiedByPolityId.HasValue || s.OccupiedByPolityId.Value == s.PolityId).ToList();
            int totalPop = pool.Sum(s => s.Population);
            if (totalPop <= 0) return;
            int remain = Math.Min(casualties, totalPop);
            var shares = new List<int>();
            foreach (var s in pool)
            {
                int share = (int)Math.Floor(casualties * (s.Population / (double)totalPop));
                share = Math.Min(share, s.Population);
                shares.Add(share);
                remain -= share;
            }
            int idx = 0;
            while (remain > 0)
            {
                var s = pool[idx % pool.Count];
                if (s.Population - shares[idx % pool.Count] > 0)
                {
                    shares[idx % pool.Count]++;
                    remain--;
                }
                idx++;
                if (idx > pool.Count * (casualties + 2)) break;
            }
            for (int i = 0; i < pool.Count; i++)
            {
                if (shares[i] > 0) pool[i].Population = Math.Max(0, pool[i].Population - shares[i]);
            }
        }

        /// <summary>v1.12 7.5.3-8：单个前线聚落 2% 人口迁往同政权、T 最高邻聚落（无同政权候选时给关系 ≥0 邻邦）。</summary>
        public static void MoveRefugeeFromSettlement(WorldState world, int year, Settlement s)
        {
            if (s == null || s.Status != SettlementStatus.Active) return;
            var byId = world.Settlements.ToDictionary(x => x.Id, x => x);
            int move = (int)Math.Floor(s.Population * 0.02);
            if (move <= 0) return;
            var cands = new List<Tuple<int, double, bool>>();
            foreach (var route in world.Routes.OrderBy(r => r.Id))
            {
                if (route.DisabledUntilYear.HasValue && route.DisabledUntilYear.Value >= year) continue;
                int otherId = route.FromSettlementId == s.Id ? route.ToSettlementId
                    : route.ToSettlementId == s.Id ? route.FromSettlementId : 0;
                if (otherId == 0) continue;
                Settlement d;
                if (!byId.TryGetValue(otherId, out d) || d.Status != SettlementStatus.Active) continue;
                if (d.IsBlockaded) continue;
                Polity dp = world.Polities.FirstOrDefault(p => p.Id == d.PolityId && p.Status == PolityStatus.Active);
                if (dp == null) continue;
                if (d.PolityId != s.PolityId)
                {
                    if (IsAtWar(world, s.PolityId, d.PolityId)) continue;
                    PolityRelation rel = world.PolityRelations.FirstOrDefault(r =>
                        Math.Min(r.PolityAId, r.PolityBId) == Math.Min(s.PolityId, d.PolityId)
                        && Math.Max(r.PolityAId, r.PolityBId) == Math.Max(s.PolityId, d.PolityId));
                    if (rel == null || rel.Value < 0) continue;
                }
                double t = Math.Max(0, Math.Min(1.0, route.Passability + route.InfraBonus));
                cands.Add(Tuple.Create(d.Id, t, d.PolityId == s.PolityId));
            }
            if (cands.Count == 0) return;
            bool hasSame = cands.Any(c => c.Item3);
            var pool = hasSame ? cands.Where(c => c.Item3).ToList() : cands;
            var best = pool.OrderByDescending(c => c.Item2).ThenBy(c => c.Item1).First();
            Settlement dest = byId[best.Item1];
            s.Population = Math.Max(0, s.Population - move);
            dest.Population += move;
            world.PendingMigrations.Add(new MigrationPending
            {
                FromSettlementId = s.Id,
                ToSettlementId = dest.Id,
                Amount = move,
                Kind = "REFUGEE"
            });
        }

        private static bool IsAtWar(WorldState world, int a, int b)
        {
            return world.Wars.Any(w => w.State == WarState.Active
                && world.WarParticipants.Any(p => p.WarId == w.Id && p.Active && p.PolityId == a)
                && world.WarParticipants.Any(p => p.WarId == w.Id && p.Active && p.PolityId == b));
        }
    }
}
