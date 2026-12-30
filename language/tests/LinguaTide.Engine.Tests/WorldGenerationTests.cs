using System;
using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Generation;
using LinguaTide.Engine.Model;
using Newtonsoft.Json;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class WorldGenerationTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static string Canonical(WorldState world)
        {
            return JsonConvert.SerializeObject(world, Formatting.None);
        }

        [Fact]
        public void Config_LoadsExpectedStaticData()
        {
            var cfg = Engine.Config;
            Assert.Equal(6, cfg.Terrains.Count);
            Assert.Equal(20, cfg.Meanings.Count);
            Assert.Equal(4, cfg.Traits.Count);
            Assert.Equal(12, cfg.Balance.WorldGen.MinSettlements);
            Assert.Equal(24, cfg.Balance.WorldGen.MaxSettlements);
            Assert.NotNull(cfg.RouteFor(TerrainCode.Plain, TerrainCode.Plain));
            Assert.Equal(0.85, cfg.RouteFor(TerrainCode.Plain, TerrainCode.Plain).Passability, 9);
            Assert.Equal(0.15, cfg.RouteFor(TerrainCode.Coast, TerrainCode.Island).Passability, 9);
            Assert.Equal(0.30, cfg.RouteFor(TerrainCode.Island, TerrainCode.Island).Passability, 9);
        }

        [Fact]
        public void SameSeed_ProducesIdenticalWorld()
        {
            var a = Engine.NewWorld("same-seed-001");
            var b = Engine.NewWorld("same-seed-001");
            Assert.Equal(Canonical(a), Canonical(b));
            Assert.Equal(a.Seed, b.Seed);
            Assert.Equal(a.WorldlineId, b.WorldlineId);
            Assert.Equal(a.Settlements.Count, b.Settlements.Count);
        }

        [Fact]
        public void DifferentSeed_ProducesDifferentWorld()
        {
            var a = Engine.NewWorld("seed-A");
            var b = Engine.NewWorld("seed-B");
            Assert.NotEqual(Canonical(a), Canonical(b));
        }

        [Fact]
        public void GeneratedWorld_SatisfiesInvariants()
        {
            for (int i = 0; i < 25; i++)
            {
                var world = Engine.NewWorld("sample-" + i);
                var errors = WorldInvariants.Validate(world, Engine.Config);
                Assert.True(errors.Count == 0, string.Join("; ", errors));
            }
        }

        [Fact]
        public void HundredSeeds_SatisfyDistributionAndStructure()
        {
            const int seedCount = 100;
            int totalPlain = 0, totalIsland = 0;
            var nValues = new List<int>();

            for (int i = 0; i < seedCount; i++)
            {
                var world = Engine.NewWorld("dist-" + i);
                var errors = WorldInvariants.Validate(world, Engine.Config);
                Assert.True(errors.Count == 0, "seed dist-" + i + ": " + string.Join("; ", errors));

                int n = world.Settlements.Count;
                nValues.Add(n);
                Assert.InRange(n, 12, 24);
                // v1.12 4.3：文化圈 3–4；政权数 P = clamp(ceil(N/3), 3, 10)
                Assert.InRange(world.Cultures.Count, 3, 4);
                int expectP = System.Math.Min(10, System.Math.Max(3, (int)System.Math.Ceiling(n / 3.0)));
                Assert.Equal(expectP, world.Polities.Count);
                Assert.True(world.Routes.Count >= n - 1);
                Assert.True(world.Settlements.Count(s => s.Terrain == TerrainCode.Island) >= 1);

                foreach (var t in Engine.Config.TerrainOrder)
                {
                    int c = world.Settlements.Count(s => s.Terrain == t);
                    Assert.InRange(c, Engine.Config.Terrain(t).MinCount, Engine.Config.Terrain(t).MaxCount);
                }

                foreach (var p in world.Polities)
                {
                    var members = world.Settlements.Where(s => s.PolityId == p.Id).ToList();
                    // v1.12：初始每政权 2–5 个聚落
                    Assert.InRange(members.Count, 2, 5);
                    Assert.Single(members.Select(s => s.CultureId).Distinct());
                    Assert.Equal(p.StateCultureId, members[0].CultureId);
                }
                foreach (var c in world.Cultures)
                {
                    int pc = world.Polities.Count(p => p.StateCultureId == c.Id);
                    Assert.True(pc >= 1);
                    Assert.NotEqual(c.Trait1, c.Trait2);
                    Assert.Contains(world.Settlements, s => s.CultureId == c.Id);
                }
                var capitalIds = new System.Collections.Generic.HashSet<int>(world.Polities.Select(p => p.CapitalSettlementId));
                foreach (var st in world.Settlements)
                {
                    Assert.Equal(capitalIds.Contains(st.Id) ? 0 : 1, st.AutonomyLevel);
                    Assert.Equal(0, st.AutonomyBufferUntilYear);
                    Assert.False(st.IsBlockaded);
                    Assert.Null(st.OccupiedByPolityId);
                }

                Assert.Equal(20, world.Meanings.Count);
                Assert.Equal(n * 20, world.Lexicon.Count);
                foreach (var s in world.Settlements)
                {
                    Assert.Equal(20, world.Lexicon.Count(l => l.SettlementId == s.Id));
                    Assert.Equal(60.0, s.LanguageIdentity);
                    Assert.Equal(60.0, s.PoliticalLoyalty);
                    Assert.Equal(0.5, s.Prestige, 9);
                    Assert.False(s.MixedCulture);
                }

                totalPlain += world.Settlements.Count(s => s.Terrain == TerrainCode.Plain);
                totalIsland += world.Settlements.Count(s => s.Terrain == TerrainCode.Island);
            }

            Assert.True(totalPlain > totalIsland * 2,
                "100 个种子下平原聚落数应明显多于海岛: " + totalPlain + " vs " + totalIsland);
            Assert.True(nValues.Average() >= 14 && nValues.Average() <= 21);
        }

        [Fact]
        public void InitialValues_And_Lexicon_AreConsistent()
        {
            var world = Engine.NewWorld("consistency");
            var cfg = Engine.Config;
            foreach (var s in world.Settlements)
            {
                Assert.Equal(cfg.Balance.Initial.PoliticalLoyalty, s.PoliticalLoyalty);
                Assert.Equal(cfg.Balance.Initial.LanguageIdentity, s.LanguageIdentity);
                Assert.Equal(cfg.Balance.Initial.Prestige, s.Prestige, 9);
                Assert.Equal(SettlementStatus.Active, s.Status);
            }
            foreach (var p in world.Polities)
            {
                Assert.Equal(cfg.Balance.Initial.Legitimacy, p.Legitimacy);
                Assert.Equal(cfg.Balance.Initial.WarExhaustion, p.WarExhaustion);
                Assert.Equal(p.CapitalSettlementId, p.OfficialStandardSettlementId);
                Assert.Equal(CulturalPolicy.Neutral, p.CulturalPolicy);
            }
            // v1.12：初始词库按三层互通度（政权内≈85、圈内≈60、跨文化≈40）生成，不再等于祖语词形
            // （祖语只作为来源保留在 Meanings.ProtoTokens）；这里只检查来源/年份标记与词形合法性。
            var protoTokens = cfg.Meanings.ToDictionary(m => m.Id, m => new HashSet<string>(m.Tokens));
            foreach (var l in world.Lexicon)
            {
                Assert.Equal("PROTO", l.UpdatedCause);
                Assert.Equal(0, l.UpdatedYear);
                Assert.False(string.IsNullOrEmpty(l.CurrentForm));
                Assert.True(l.FormTokens.Contains("a") || l.FormTokens.Contains("e") || l.FormTokens.Contains("i")
                    || l.FormTokens.Contains("o") || l.FormTokens.Contains("u"));
            }
        }

        [Fact]
        public void GeneratedSettlements_RespectMinimumSpacing_And_AllGroupingsAreConnected()
        {
            for (int i = 0; i < 20; i++)
            {
                var world = Engine.NewWorld("connect-" + i);
                int minDist = Engine.Config.Balance.WorldGen.MinSettlementSpacing;
                var pts = world.Settlements;
                for (int a = 0; a < pts.Count; a++)
                for (int b = a + 1; b < pts.Count; b++)
                {
                    double dx = pts[a].X - pts[b].X;
                    double dy = pts[a].Y - pts[b].Y;
                    Assert.True(dx * dx + dy * dy >= minDist * minDist,
                        "seed connect-" + i + " 聚落间距不足");
                }
                Assert.True(IsConnectedSubset(world, world.Settlements.Select(s => s.Id)));
                foreach (var pol in world.Polities)
                    Assert.True(IsConnectedSubset(world, world.Settlements.Where(s => s.PolityId == pol.Id).Select(s => s.Id)));
                foreach (var c in world.Cultures)
                    Assert.True(IsConnectedSubset(world, world.Settlements.Where(s => s.CultureId == c.Id).Select(s => s.Id)));
            }
        }

        [Fact]
        public void CultureTraits_AreDrawnByTerrainWeightedRule_NotAlwaysTypical()
        {
            // 海岸主导的文化更容易抽到重商/包容；丘陵主导的文化更容易带 martial；不应 100% 定死。
            // v1.13：聚落地形由位置决定后，海岸/丘陵主导的文化变少，因此用 300 个种子并放宽占比阈值。
            int coastGood = 0, coastTotal = 0, hillMartial = 0, hillTotal = 0;
            for (int i = 0; i < 300; i++)
            {
                var world = Engine.NewWorld("traits-" + i);
                foreach (var culture in world.Cultures)
                {
                    var members = world.Settlements.Where(s => s.CultureId == culture.Id).ToList();
                    double totalPop = members.Sum(s => (double)s.Population);
                    if (totalPop <= 0) continue;
                    double coastShare = members.Where(s => s.Terrain == TerrainCode.Coast).Sum(s => (double)s.Population) / totalPop;
                    double hillsShare = members.Where(s => s.Terrain == TerrainCode.Hills).Sum(s => (double)s.Population) / totalPop;
                    bool hasMerc = culture.Trait1 == CultureTraitCode.Mercantile || culture.Trait2 == CultureTraitCode.Mercantile;
                    bool hasInclusive = culture.Trait1 == CultureTraitCode.Inclusive || culture.Trait2 == CultureTraitCode.Inclusive;
                    bool hasMartial = culture.Trait1 == CultureTraitCode.Martial || culture.Trait2 == CultureTraitCode.Martial;
                    if (coastShare >= 0.30) { coastTotal++; if (hasMerc || hasInclusive) coastGood++; }
                    if (hillsShare >= 0.20) { hillTotal++; if (hasMartial) hillMartial++; }
                }
            }
            Assert.True(coastTotal > 0 && hillTotal > 0, "应有海岸/丘陵主导的文化样本");
            Assert.True(coastGood > coastTotal * 0.7, "海岸主导文化应大概率带重商或包容: " + coastGood + "/" + coastTotal);
            Assert.True(hillMartial > hillTotal * 0.4, "丘陵占比较高的文化应较常带 martial: " + hillMartial + "/" + hillTotal);
            Assert.True(coastGood < coastTotal || hillMartial < hillTotal, "特征不应由地形 100% 决定");
        }

        private static bool IsConnectedSubset(WorldState world, IEnumerable<int> ids)
        {
            var set = new HashSet<int>(ids);
            if (set.Count <= 1) return true;
            var adj = set.ToDictionary(id => id, id => new List<int>());
            foreach (var r in world.Routes)
            {
                if (set.Contains(r.FromSettlementId) && set.Contains(r.ToSettlementId))
                {
                    adj[r.FromSettlementId].Add(r.ToSettlementId);
                    adj[r.ToSettlementId].Add(r.FromSettlementId);
                }
            }
            var seen = new HashSet<int>();
            var q = new Queue<int>();
            int start = set.Min();
            seen.Add(start);
            q.Enqueue(start);
            while (q.Count > 0)
            {
                int u = q.Dequeue();
                foreach (var v in adj[u])
                    if (seen.Add(v)) q.Enqueue(v);
            }
            return seen.Count == set.Count;
        }
    }
}
