namespace LinguaTide.Engine.Model
{
    /// <summary>每个被评估决策窗口一条；空窗口也必须留下记录。</summary>
    public sealed class AIDecisionLog
    {
        public int Id { get; set; }
        public int Year { get; set; }
        public string StageCode { get; set; }
        public string DecisionCode { get; set; }
        public int ActorId { get; set; }
        public string PolicyMode { get; set; }
        public string Class { get; set; }
        public double Threshold { get; set; }
        public string CandidatesJson { get; set; }
        public string PoolJson { get; set; }
        public string RandKey { get; set; }
        public double? RandValue { get; set; }
        public string ChosenKey { get; set; }
        public double? ChosenScore { get; set; }
        public double? BestScore { get; set; }
        public double? NearOptimalRatio { get; set; }
        public bool ConflictVoided { get; set; }
        public string Reason { get; set; }
    }
}
