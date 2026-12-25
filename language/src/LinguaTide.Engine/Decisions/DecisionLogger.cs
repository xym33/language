using System;
using System.Globalization;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;
using Newtonsoft.Json;

namespace LinguaTide.Engine.Decisions
{
    /// <summary>把每次决策的候选、抽样池、随机键与结果写成可复核日志。</summary>
    public sealed class DecisionLogger
    {
        private readonly DecisionConf _conf;

        public DecisionLogger(DecisionConf config)
        {
            _conf = config ?? throw new ArgumentNullException(nameof(config));
        }

        public AIDecisionLog Write(WorldState world, DecisionRequest request, DecisionOutcome outcome,
            double threshold)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            var log = new AIDecisionLog
            {
                Id = world.NextDecisionLogId++,
                Year = request.Year,
                StageCode = request.StageCode,
                DecisionCode = request.DecisionCode,
                ActorId = request.ActorId,
                PolicyMode = outcome.PolicyMode,
                Class = outcome.Class.HasValue ? outcome.Class.Value.ToString().ToUpperInvariant() : null,
                Threshold = threshold,
                CandidatesJson = JsonConvert.SerializeObject(request.Candidates ?? new System.Collections.Generic.List<DecisionCandidate>(),
                    Formatting.None),
                PoolJson = JsonConvert.SerializeObject(outcome.Pool, Formatting.None),
                RandKey = outcome.RandKey,
                RandValue = outcome.RandValue,
                ChosenKey = outcome.Chosen != null ? outcome.Chosen.CandidateKey : null,
                ChosenScore = outcome.Chosen != null ? (double?)outcome.Chosen.Score : null,
                BestScore = outcome.BestScore,
                NearOptimalRatio = outcome.NearOptimalRatio,
                ConflictVoided = false,
                Reason = outcome.Reason
            };
            world.AIDecisionLogs.Add(log);
            return log;
        }
    }
}
