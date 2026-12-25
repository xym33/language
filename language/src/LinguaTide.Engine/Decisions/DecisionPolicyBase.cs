using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Decisions
{
    public abstract class DecisionPolicyBase : IDecisionPolicy
    {
        protected abstract bool UseRandom { get; }
        protected abstract string PolicyMode { get; }
        protected abstract string DrawReason { get; }

        public DecisionOutcome Decide(string worldlineSeed, DecisionRequest request, DecisionConf config)
        {
            if (string.IsNullOrWhiteSpace(worldlineSeed))
                throw new ArgumentException("必须提供世界线种子", nameof(worldlineSeed));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (config == null) throw new ArgumentNullException(nameof(config));
            double threshold = request.Threshold > 0 ? request.Threshold : config.DefaultThreshold;
            var candidates = (request.Candidates ?? new List<DecisionCandidate>())
                .Where(c => c != null).ToList();
            var legal = candidates.Where(c => c.Legal)
                .OrderByDescending(c => c.Score)
                .ThenBy(c => c.CandidateKey, StringComparer.Ordinal).ToList();
            var outcome = new DecisionOutcome
            {
                PolicyMode = PolicyMode,
                RandKey = RandKey(worldlineSeed, request)
            };
            if (legal.Count == 0)
            {
                outcome.Reason = "NO_LEGAL_CANDIDATES";
                return outcome;
            }

            DecisionClass topClass = StrictestTopClass(legal);
            outcome.Class = topClass;
            outcome.BestScore = legal[0].Score;
            var above = legal.Where(c => c.Score >= threshold).ToList();
            if (above.Count == 0)
            {
                outcome.Reason = "NONE_ABOVE_THRESHOLD";
                return outcome;
            }

            // 档位以最高分候选为准；同分且档位不同取更严格档位。
            DecisionClass windowClass = StrictestTopClass(above);
            outcome.Class = windowClass;
            outcome.BestScore = above[0].Score;
            List<DecisionCandidate> pool;
            if (windowClass == DecisionClass.High)
            {
                pool = above.Take(2).ToList();
                if (pool.Count > 1 && pool[1].Score < config.HighSecondQ * above[0].Score)
                    pool = above.Take(1).ToList();
            }
            else if (windowClass == DecisionClass.Mid)
            {
                pool = above.Take(config.MidK)
                    .Where(c => c.Score >= config.MidQ * above[0].Score).ToList();
            }
            else
            {
                pool = above.Take(config.OpenK)
                    .Where(c => c.Score >= config.OpenQ * above[0].Score).ToList();
            }
            if (pool.Count == 0) pool.Add(above[0]);

            bool allEqual = pool.All(c => Math.Abs(c.Score - pool[0].Score) < 1e-12);
            var weights = new List<double>();
            for (int i = 0; i < pool.Count; i++)
            {
                if (allEqual) weights.Add(1.0);
                else if (windowClass == DecisionClass.Mid)
                    weights.Add(config.MidWeights[Math.Min(i, config.MidWeights.Count - 1)]);
                else if (windowClass == DecisionClass.High)
                    weights.Add(config.HighWeights[Math.Min(i, config.HighWeights.Count - 1)]);
                else
                    weights.Add(config.OpenWeights[Math.Min(i, config.OpenWeights.Count - 1)]);
            }
            for (int i = 0; i < pool.Count; i++)
            {
                outcome.Pool.Add(new DecisionPoolEntry
                {
                    Rank = i + 1,
                    CandidateKey = pool[i].CandidateKey,
                    Score = pool[i].Score,
                    Weight = weights[i]
                });
            }

            DecisionCandidate chosen;
            if (pool.Count == 1)
            {
                chosen = pool[0];
                outcome.Reason = "SINGLE";
            }
            else if (!UseRandom)
            {
                chosen = pool[0];
                outcome.Reason = DrawReason;
            }
            else
            {
                double u = Random.HashRng.Uniform01(worldlineSeed, request.Year,
                    request.StageCode, request.DecisionCode, request.ActorId, request.DrawIndex);
                outcome.RandValue = u;
                double total = weights.Sum();
                double cursor = u * total;
                chosen = pool[pool.Count - 1];
                for (int i = 0; i < pool.Count; i++)
                {
                    if (cursor < weights[i]) { chosen = pool[i]; break; }
                    cursor -= weights[i];
                }
                outcome.Reason = DrawReason;
            }
            outcome.Chosen = chosen;
            outcome.NearOptimalRatio = outcome.BestScore.HasValue && outcome.BestScore.Value > 0
                ? (double?)(chosen.Score / outcome.BestScore.Value) : null;
            return outcome;
        }

        private static DecisionClass StrictestTopClass(List<DecisionCandidate> sorted)
        {
            DecisionClass strictest = sorted[0].Class;
            for (int i = 1; i < sorted.Count; i++)
            {
                if (Math.Abs(sorted[i].Score - sorted[0].Score) > 1e-12) break;
                if (sorted[i].Class > strictest) strictest = sorted[i].Class;
            }
            return strictest;
        }

        private static string RandKey(string seed, DecisionRequest request)
        {
            return string.Concat(seed, "|",
                request.Year.ToString(CultureInfo.InvariantCulture), "|",
                request.StageCode ?? string.Empty, "|",
                request.DecisionCode ?? string.Empty, "|",
                request.ActorId.ToString(CultureInfo.InvariantCulture), "|",
                request.DrawIndex.ToString(CultureInfo.InvariantCulture));
        }
    }
}
