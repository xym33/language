using System.Collections.Generic;
using System.Linq;
using LinguaTide.Engine.Decisions;
using LinguaTide.Engine.Model;
using Xunit;

namespace LinguaTide.Engine.Tests
{
    public class DecisionTests
    {
        private static readonly SimulationEngine Engine = new SimulationEngine();

        private static DecisionRequest Request(params DecisionCandidate[] candidates)
        {
            return new DecisionRequest
            {
                StageCode = "TEST",
                DecisionCode = "WINDOW",
                Year = 10,
                ActorId = 7,
                Threshold = 0.05,
                Candidates = candidates.ToList()
            };
        }

        private static DecisionCandidate Candidate(string key, double score, DecisionClass cls = DecisionClass.Open,
            bool legal = true)
        {
            return new DecisionCandidate
            {
                CandidateKey = key,
                ActionCode = "TEST",
                TargetId = 0,
                Score = score,
                Class = cls,
                Legal = legal
            };
        }

        [Fact]
        public void Sampled_IsDeterministic_AndLogsOneWindow()
        {
            var world = Engine.NewWorld("decision-det");
            var request = Request(Candidate("A", 0.8), Candidate("B", 0.7), Candidate("C", 0.5));
            var engine = new DecisionEngine(Engine.Config);
            int before = world.AIDecisionLogs.Count;
            DecisionOutcome first = engine.Decide(world, request);
            DecisionOutcome second = engine.Decide(world, request);
            Assert.Equal(first.Chosen.CandidateKey, second.Chosen.CandidateKey);
            Assert.Equal(world.AIDecisionLogs.Count, before + 2);
            Assert.All(world.AIDecisionLogs, l => Assert.Equal("SAMPLED", l.PolicyMode));
            Assert.Equal(world.AIDecisionLogs[0].Id + 1, world.AIDecisionLogs[1].Id);
        }

        [Fact]
        public void Sampling_FiltersIllegalAndThreshold_AndLogsEmptyWindow()
        {
            var world = Engine.NewWorld("decision-filter");
            var engine = new DecisionEngine(Engine.Config);
            DecisionOutcome onlyLow = engine.Decide(world, Request(
                Candidate("low", 0.04), Candidate("illegal", 0.99, DecisionClass.High, false)));
            Assert.Null(onlyLow.Chosen);
            Assert.Equal("NONE_ABOVE_THRESHOLD", onlyLow.Reason);
            DecisionOutcome empty = engine.Decide(world, Request());
            Assert.Null(empty.Chosen);
            Assert.Equal("NO_LEGAL_CANDIDATES", empty.Reason);
            Assert.NotNull(world.AIDecisionLogs.Last().CandidatesJson);
            Assert.NotNull(world.AIDecisionLogs.Last().PoolJson);
        }

        [Fact]
        public void Open_PoolRespectsKAndNearOptimalRatio()
        {
            var world = Engine.NewWorld("decision-open");
            var request = Request(
                Candidate("A", 1.0), Candidate("B", 0.90), Candidate("C", 0.80), Candidate("D", 0.40));
            var engine = new DecisionEngine(Engine.Config);
            DecisionOutcome outcome = engine.Decide(world, request);
            Assert.Equal(3, outcome.Pool.Count);
            Assert.Equal(new[] { "A", "B", "C" }, outcome.Pool.Select(p => p.CandidateKey));
            Assert.Equal(new[] { 1.0, 0.5, 0.25 }, outcome.Pool.Select(p => p.Weight));
            Assert.True(outcome.NearOptimalRatio >= 0.5);
        }

        [Fact]
        public void High_OnlySamplesSecondWithinTenPercent_AndArgmaxTakesFirst()
        {
            var request = Request(Candidate("A", 1.0, DecisionClass.High),
                Candidate("B", 0.95, DecisionClass.High));
            var sampled = new SampledDecisionPolicy();
            var argmax = new ArgmaxDecisionPolicy();
            bool sawA = false, sawB = false;
            for (int i = 0; i < 200; i++)
            {
                DecisionOutcome outcome = sampled.Decide("decision-high-" + i, request,
                    Engine.Config.Balance.Decision);
                if (outcome.Chosen.CandidateKey == "A") sawA = true;
                if (outcome.Chosen.CandidateKey == "B") sawB = true;
                Assert.Equal("SAMPLED", outcome.PolicyMode);
                Assert.True(outcome.Chosen.Score >= 0.90 * outcome.BestScore.Value);
            }
            Assert.True(sawA && sawB, "HIGH 档在差距 ≤10% 时应同时可能抽中前两名");
            DecisionOutcome argmaxOutcome = argmax.Decide("decision-high-0", request,
                Engine.Config.Balance.Decision);
            Assert.Equal("A", argmaxOutcome.Chosen.CandidateKey);
            Assert.Equal("ARGMAX_TEST", argmaxOutcome.PolicyMode);
            Assert.Equal("ARGMAX", argmaxOutcome.Reason);
        }

        [Fact]
        public void TiedTopCandidates_TakeStricterClass()
        {
            var world = Engine.NewWorld("decision-tie");
            var request = Request(Candidate("A", 0.8, DecisionClass.Open),
                Candidate("B", 0.8, DecisionClass.Mid));
            var engine = new DecisionEngine(Engine.Config);
            DecisionOutcome outcome = engine.Decide(world, request);
            Assert.Equal(DecisionClass.Mid, outcome.Class);
            Assert.True(outcome.Pool.Count <= 2);
        }
    }
}
