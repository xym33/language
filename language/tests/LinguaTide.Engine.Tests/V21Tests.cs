using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Schools;
using LinguaTide.Engine.Time;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    /// <summary>v1.11：时代轴对齐（60/150/240）、A0 不运行人口/聚落步骤、结业年 300。</summary>
    public class V21Tests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        [Fact]
        public void EraCapacity_FollowsSixtyOneFiftyTwoForty()
        {
            var world = Engine.NewWorld("v21-era-cap");
            var schools = new SchoolService(Engine.Config);
            int[] expected = { 3, 4, 5, 6 };
            int[] years = { 0, 59, 60, 149, 150, 239, 240, 300 };
            int[] caps = { 3, 3, 4, 4, 5, 5, 6, 6 };
            for (int i = 0; i < years.Length; i++)
            {
                world.Year = years[i];
                Assert.Equal(caps[i], schools.EraCapacity(world));
            }
            Assert.Equal(expected, Engine.Config.Balance.School.CapacityEraCaps.ToArray());
        }

        [Fact]
        public void A0Pipeline_DoesNotRunPopulationOrSettlementStep()
        {
            var world = Engine.NewWorld("v21-a0-pure");
            var pipeline = new TickPipeline(Engine.Config);
            var initialPop = world.Settlements.ToDictionary(s => s.Id, s => s.Population);
            int initialCount = world.Settlements.Count;
            for (int i = 0; i < 30; i++) pipeline.AdvanceYear(world);

            Assert.False(world.PoliticsEnabled);
            Assert.Equal(initialCount, world.Settlements.Count);
            Assert.All(world.Settlements.Where(s => initialPop.ContainsKey(s.Id)),
                s => Assert.Equal(initialPop[s.Id], s.Population));
            Assert.DoesNotContain(world.FormHistory, h => h.Cause == "MIGRATION" || h.Cause == "REFUGEE");
        }

        [Fact]
        public void PoliticsPipeline_RunsPopulationStep()
        {
            var world = Engine.NewWorld("v21-b0-pop");
            world.PoliticsEnabled = true;
            var pipeline = new TickPipeline(Engine.Config);
            var initialPop = world.Settlements.ToDictionary(s => s.Id, s => s.Population);
            for (int i = 0; i < 30; i++) pipeline.AdvanceYear(world);

            Assert.True(world.Settlements.Where(s => initialPop.ContainsKey(s.Id))
                .Any(s => s.Population != initialPop[s.Id]), "启用政治层的世界应执行人口步骤");
        }
    }

    /// <summary>v1.12：新建聚落选址必须在所属政权范围内，且与所有聚落保持间距。</summary>
    public class V22Tests
    {
        [Fact]
        public void FoundedSettlement_StaysWithinOwnPolityAndMinSpacing()
        {
            var engine = new SimulationEngine();
            var pop = new LinguaTide.Engine.Politics.PopulationService(engine.Config,
                new LinguaTide.Engine.Language.LanguageEngine(engine.Config));
            var world = engine.NewWorld("v22-found-spot");
            world.PoliticsEnabled = true;
            for (int y = 1; y <= 200; y++) pop.RunYear(world, y);

            var founded = world.Settlements.Where(s => s.Status == SettlementStatus.Active && s.FoundedYear > 0).ToList();
            Assert.NotEmpty(founded);
            double minSpacing = engine.Config.Balance.WorldGen.MinSettlementSpacing;
            foreach (var s in founded)
            {
                foreach (var o in world.Settlements.Where(x => x.Status == SettlementStatus.Active && x.Id != s.Id))
                {
                    double d = System.Math.Sqrt(System.Math.Pow(s.X - o.X, 2) + System.Math.Pow(s.Y - o.Y, 2));
                    Assert.True(d >= minSpacing - 1e-6, s.Name + " 与 " + o.Name + " 距离过近: " + d.ToString("F1"));
                }
                // v1.12c：新城只要在所属政权范围内即可（不要求与母城同聚落）；最近聚落须属本政权
                Settlement mother = world.Settlements.FirstOrDefault(x => x.Id == s.ParentSettlementId);
                Assert.NotNull(mother);
                Assert.Equal(mother.PolityId, s.PolityId);
                var nearest = world.Settlements.Where(x => x.Status == SettlementStatus.Active && x.Id != s.Id)
                    .OrderBy(x => System.Math.Pow(x.X - s.X, 2) + System.Math.Pow(x.Y - s.Y, 2)).First();
                Assert.Equal(s.PolityId, nearest.PolityId);
            }
        }
    }
}

