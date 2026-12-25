using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Language;
using LinguaTide.Engine.Model;
using LinguaTide.Engine.Politics;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    /// <summary>v1.10：首都承载力加成，以及人口压力外流相关配置参数。</summary>
    public class V20Tests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        [Fact]
        public void Capital_HasTwentyPercentHigherCapacity_ThanOrdinarySettlement()
        {
            WorldState world = null;
            Settlement capital = null;
            Settlement ordinary = null;
            for (int i = 1; i <= 80 && capital == null; i++)
            {
                var w = Engine.NewWorld("v20-capital-" + i);
                Polity p = w.Polities.OrderBy(x => x.Id).First();
                capital = w.Settlements.FirstOrDefault(x => x.Id == p.CapitalSettlementId
                    && x.Status == SettlementStatus.Active);
                ordinary = w.Settlements.FirstOrDefault(x => x.Status == SettlementStatus.Active
                    && !w.Polities.Any(pl => pl.CapitalSettlementId == x.Id && pl.Status == PolityStatus.Active));
                if (capital == null || ordinary == null) { capital = null; ordinary = null; continue; }
                world = w;
            }
            Assert.NotNull(world);
            Assert.NotNull(capital);
            Assert.NotNull(ordinary);
            foreach (var s in new[] { capital, ordinary }) s.Terrain = TerrainCode.Plain;
            foreach (var r in world.Routes.Where(r => r.FromSettlementId == capital.Id || r.ToSettlementId == capital.Id
                || r.FromSettlementId == ordinary.Id || r.ToSettlementId == ordinary.Id))
                r.InfraBonus = 0;
            foreach (var rel in world.PolityRelations) rel.TradeAgreement = false;

            var population = new PopulationService(Engine.Config, new LanguageEngine(Engine.Config));
            double kc = population.ComputeKEff(world, capital, 300);
            double ko = population.ComputeKEff(world, ordinary, 300);
            Assert.Equal(1.20, kc / ko, 6);
        }

        [Fact]
        public void PressureOutflow_AndSpecialReception_ConfigDefaults()
        {
            var p = Engine.Config.Balance.Politics;
            Assert.Equal(0.80, p.PressureMigrationStart, 9);
            Assert.Equal(1.10, p.PressureMigrationFullAt, 9);
            Assert.Equal(0.0, p.PressureMigrationBaseRate, 9);
            Assert.Equal(0.03, p.PressureMigrationMaxRate, 9);
            Assert.Equal(2.5, p.GrowthRateMultiplier, 9);
            Assert.Equal(1.20, p.CapitalCapacityBonus, 9);
            Assert.Equal(1.00, p.CapitalReceptionCap, 9);
            Assert.Equal(0.95, p.DefaultReceptionCap, 9);
        }
    }
}
