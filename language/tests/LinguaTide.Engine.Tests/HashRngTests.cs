using System.Collections.Generic;
using LinguaTide.Engine.Random;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class HashRngTests
    {
        [Fact]
        public void SameKey_ReturnsSameValue()
        {
            double a = HashRng.Uniform01("seed-1", 0, "WORLD_GEN", "count", 0, 0);
            double b = HashRng.Uniform01("seed-1", 0, "WORLD_GEN", "count", 0, 0);
            Assert.Equal(a, b);
        }

        [Fact]
        public void DifferentParts_ChangeValue()
        {
            double baseValue = HashRng.Uniform01("seed-1", 0, "WORLD_GEN", "count", 0, 0);
            Assert.NotEqual(baseValue, HashRng.Uniform01("seed-2", 0, "WORLD_GEN", "count", 0, 0));
            Assert.NotEqual(baseValue, HashRng.Uniform01("seed-1", 1, "WORLD_GEN", "count", 0, 0));
            Assert.NotEqual(baseValue, HashRng.Uniform01("seed-1", 0, "DIPLOMACY", "count", 0, 0));
            Assert.NotEqual(baseValue, HashRng.Uniform01("seed-1", 0, "WORLD_GEN", "other", 0, 0));
            Assert.NotEqual(baseValue, HashRng.Uniform01("seed-1", 0, "WORLD_GEN", "count", 1, 0));
            Assert.NotEqual(baseValue, HashRng.Uniform01("seed-1", 0, "WORLD_GEN", "count", 0, 1));
        }

        [Fact]
        public void Uniform_IsInRange_AndHasReasonableVariation()
        {
            var values = new HashSet<double>();
            for (int i = 0; i < 500; i++)
            {
                double u = HashRng.Uniform01("seed-range", 0, "TEST", "draw", 0, i);
                Assert.InRange(u, 0.0, 0.9999999999999999);
                values.Add(u);
            }
            Assert.True(values.Count > 490, "同一流中的 500 次抽取应几乎不重复");
        }

        [Fact]
        public void RandStream_IsDeterministicAndIndexed()
        {
            var a = new RandStream("seed-stream", "TEST", "code");
            var b = new RandStream("seed-stream", "TEST", "code");
            for (int i = 0; i < 10; i++) Assert.Equal(a.Next(), b.Next());
            Assert.Equal(HashRng.Uniform01("seed-stream", 0, "TEST", "code", 0, 0),
                new RandStream("seed-stream", "TEST", "code").Next());
        }
    }
}
