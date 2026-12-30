using System.Collections.Generic;

namespace LinguaTide.Engine.Model
{
    public sealed class NewWorldOptions
    {
        public string Seed { get; set; }
        public string WorldlineId { get; set; }
        public WorldChallengeCode Challenge { get; set; } = WorldChallengeCode.Free;
        /// <summary>P5 起启用检查年 AI 学派生成与 5 年主窗口；A0/P4 默认关闭。</summary>
        public bool EnableAiSchools { get; set; }
        /// <summary>P6 起启用政治层；A0/P4/P5 旧路径默认关闭。</summary>
        public bool EnablePolitics { get; set; }
        /// <summary>为空时生成纯语言基线世界（A0），不创建玩家学派。</summary>
        public DoctrineCode? PlayerDoctrine { get; set; }
        public int? StartSettlementId { get; set; }
        public string PlayerSchoolName { get; set; }
    }

    public sealed class PlayerCommand
    {
        public PlayerCommandType Type { get; set; }
        public int SettlementId { get; set; }
        public int HouseId { get; set; }
        public int PartnerHouseId { get; set; }
        public int ActionId { get; set; }
        public HouseType HouseType { get; set; }
        public SchoolActionType ActionType { get; set; }
        public int PolityId { get; set; }
        public int OfferId { get; set; }
        public int TargetSchoolId { get; set; }
        public bool Accept { get; set; }
        public SuppressionResponse Response { get; set; }
        /// <summary>v1.13：处理待办事件时选中的选项码（如 Comply / GoUnderground / Martyr / Exile / Accept / Decline）。</summary>
        public string OptionCode { get; set; }
        /// <summary>v1.13：待办事件 Id（ResolvePending 用）；0 表示第一条未处理。</summary>
        public int DecisionId { get; set; }
        /// <summary>v1.13：学派竞争（RivalChallenge）的对手学派。</summary>
        public int RivalSchoolId { get; set; }
        /// <summary>v1.13：一次性实施行为（发展/专属/争夺）的动作码，如 rally / tongwen_promote / seize_canon。</summary>
        public string ActCode { get; set; }
        public List<CanonChangeRequest> CanonChanges { get; set; } = new List<CanonChangeRequest>();
    }

    public sealed class CanonChangeRequest
    {
        public int MeaningId { get; set; }
        /// <summary>可选：直接采用某个 WordCandidate 的既有词形。</summary>
        public int? CandidateId { get; set; }
        /// <summary>可选：采用某个聚落当前词库中该词的既有词形。</summary>
        public int? SourceSettlementId { get; set; }
        /// <summary>可选：必须能在世界现有词库或候选中找到的既有词形。</summary>
        public string Form { get; set; }
    }

    public sealed class PlayerCommandResult
    {
        public bool Success { get; set; }
        public string Code { get; set; }
        public string Message { get; set; }
        public int? EntityId { get; set; }

        public static PlayerCommandResult Ok(string code, string message, int? entityId = null)
        {
            return new PlayerCommandResult { Success = true, Code = code, Message = message, EntityId = entityId };
        }

        public static PlayerCommandResult Fail(string code, string message)
        {
            return new PlayerCommandResult { Success = false, Code = code, Message = message };
        }
    }
}
