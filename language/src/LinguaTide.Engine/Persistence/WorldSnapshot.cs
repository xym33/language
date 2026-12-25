using System;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Persistence
{
    /// <summary>
    /// 某一时刻的完整世界状态快照。SnapshotId、父节点和创建时间属于持久化元数据，
    /// 引擎推进只读写 <see cref="State"/>；快照一旦落盘不再修改。
    /// </summary>
    public sealed class WorldSnapshot
    {
        public string SchemaVersion { get; set; } = "1.5";
        public string SnapshotId { get; set; }
        public string WorldId { get; set; }
        public string WorldlineId { get; set; }
        public string ParentSnapshotId { get; set; }
        public string ParentWorldlineId { get; set; }
        public int Year { get; set; }
        public string Reason { get; set; }
        public DateTime? CreatedAtUtc { get; set; }
        public string StateHash { get; set; }
        public WorldState State { get; set; }
    }

    public sealed class WorldlineRecord
    {
        public string WorldlineId { get; set; }
        public string WorldId { get; set; }
        public string Seed { get; set; }
        public string ParentWorldlineId { get; set; }
        public string ParentSnapshotId { get; set; }
        public int StartYear { get; set; }
        public string Reason { get; set; }
        public int LineageDepth { get; set; }
        public string InitialSnapshotId { get; set; }
        public string LatestSnapshotId { get; set; }
        public DateTime CreatedAtUtc { get; set; }
    }

    public sealed class WorldRecord
    {
        public string WorldId { get; set; }
        public string ActiveWorldlineId { get; set; }
        public string InitialWorldlineId { get; set; }
        public DateTime CreatedAtUtc { get; set; }
    }

    /// <summary>读档后返回的新世界线运行上下文。</summary>
    public sealed class WorldlineLoadResult
    {
        public WorldState State { get; set; }
        public WorldSnapshot Snapshot { get; set; }
        public WorldlineRecord Worldline { get; set; }
        public WorldRecord World { get; set; }
    }

    /// <summary>开局菜单“载入存档”使用的存档摘要，不包含完整快照。</summary>
    public sealed class SavedWorldSummary
    {
        public string WorldId { get; set; }
        public string Name { get; set; }
        public string Seed { get; set; }
        public int Year { get; set; }
        public string Era { get; set; }
        public int SnapshotCount { get; set; }
        public DateTime? LastSavedAtUtc { get; set; }
    }
}
