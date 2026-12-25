namespace LinguaTide.Engine.Decisions
{
    /// <summary>
    /// 仅测试/校准宿主使用的确定性替身：候选、阈值、得分与正式策略完全相同，只取排序第 1。
    /// 不写入世界对象，也不提供玩家/UI/存档开关。
    /// </summary>
    public sealed class ArgmaxDecisionPolicy : DecisionPolicyBase
    {
        protected override bool UseRandom { get { return false; } }
        protected override string PolicyMode { get { return "ARGMAX_TEST"; } }
        protected override string DrawReason { get { return "ARGMAX"; } }
    }
}
