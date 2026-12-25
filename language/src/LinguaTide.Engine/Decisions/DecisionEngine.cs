using System;
using LinguaTide.Engine.Configuration;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Decisions
{
    /// <summary>统一决策入口：正式默认 Sampled；Argmax 仅由测试/校准宿主注入。</summary>
    public sealed class DecisionEngine
    {
        private readonly DecisionConf _conf;
        private readonly IDecisionPolicy _policy;
        private readonly DecisionLogger _logger;

        public DecisionEngine(GameConfig config, IDecisionPolicy policy = null)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            _conf = config.Balance.Decision ?? throw new InvalidOperationException("balance.decision 缺失");
            _policy = policy ?? new SampledDecisionPolicy();
            _logger = new DecisionLogger(_conf);
        }

        public DecisionEngine(DecisionConf config, IDecisionPolicy policy = null)
        {
            _conf = config ?? throw new ArgumentNullException(nameof(config));
            _policy = policy ?? new SampledDecisionPolicy();
            _logger = new DecisionLogger(_conf);
        }

        public IDecisionPolicy Policy { get { return _policy; } }
        public string PolicyMode { get { return _policy is ArgmaxDecisionPolicy ? "ARGMAX_TEST" : "SAMPLED"; } }

        public DecisionOutcome Decide(WorldState world, DecisionRequest request)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            if (request == null) throw new ArgumentNullException(nameof(request));
            // 阈值 <=0 视为未指定，落到配置默认值；每个窗口只掷一次骰。
            if (request.Threshold <= 0) request.Threshold = _conf.DefaultThreshold;
            DecisionOutcome outcome = _policy.Decide(world.Seed, request, _conf);
            _logger.Write(world, request, outcome, request.Threshold);
            return outcome;
        }
    }
}
