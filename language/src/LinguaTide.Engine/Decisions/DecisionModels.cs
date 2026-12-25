using System.Collections.Generic;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Decisions
{
    public sealed class DecisionCandidate
    {
        public string CandidateKey { get; set; }
        public string ActionCode { get; set; }
        public int TargetId { get; set; }
        public int? SecondaryId { get; set; }
        public double Score { get; set; }
        public DecisionClass Class { get; set; } = DecisionClass.Open;
        public bool Legal { get; set; } = true;
        public string FilterReason { get; set; }
    }

    public sealed class DecisionRequest
    {
        public string StageCode { get; set; }
        public string DecisionCode { get; set; }
        public int Year { get; set; }
        public int ActorId { get; set; }
        public int DrawIndex { get; set; }
        public double Threshold { get; set; }
        public List<DecisionCandidate> Candidates { get; set; } = new List<DecisionCandidate>();
    }

    public sealed class DecisionPoolEntry
    {
        public int Rank { get; set; }
        public string CandidateKey { get; set; }
        public double Score { get; set; }
        public double Weight { get; set; }
    }

    public sealed class DecisionOutcome
    {
        public string PolicyMode { get; set; }
        public DecisionClass? Class { get; set; }
        public List<DecisionPoolEntry> Pool { get; set; } = new List<DecisionPoolEntry>();
        public DecisionCandidate Chosen { get; set; }
        public string RandKey { get; set; }
        public double? RandValue { get; set; }
        public string Reason { get; set; }
        public double? BestScore { get; set; }
        public double? NearOptimalRatio { get; set; }
    }
}
