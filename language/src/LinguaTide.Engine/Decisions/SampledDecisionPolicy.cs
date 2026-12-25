namespace LinguaTide.Engine.Decisions
{
    /// <summary>正式玩法唯一使用的概率抽样策略。</summary>
    public sealed class SampledDecisionPolicy : DecisionPolicyBase
    {
        protected override bool UseRandom { get { return true; } }
        protected override string PolicyMode { get { return "SAMPLED"; } }
        protected override string DrawReason { get { return "SAMPLED"; } }
    }
}
