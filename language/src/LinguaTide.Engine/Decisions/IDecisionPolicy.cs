using LinguaTide.Engine.Configuration;

namespace LinguaTide.Engine.Decisions
{
    public interface IDecisionPolicy
    {
        DecisionOutcome Decide(string worldlineSeed, DecisionRequest request, DecisionConf config);
    }
}
