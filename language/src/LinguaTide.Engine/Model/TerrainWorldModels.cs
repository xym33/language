using System.Collections.Generic;

namespace LinguaTide.Engine.Model
{
    /// <summary>
    /// 世界地形疆域：单元格索引 → 地形名（6 种地形之一，或 "Wild" 无人区）。
    /// 全部地形范围合起来就是世界疆域；无人区存在但不属于任何政权。
    /// </summary>
    public sealed class TerrainWorld
    {
        public int GridWidth { get; set; }
        public int GridHeight { get; set; }
        public int CellSize { get; set; }
        public int MapSize { get; set; }
        /// <summary>长度 = GridWidth × GridHeight，行优先（y × GridWidth + x）。</summary>
        public List<string> Cells { get; set; } = new List<string>();
        /// <summary>每种地形（含 "Wild"）的格子数，便于校验与显示。</summary>
        public Dictionary<string, int> CellCounts { get; set; } = new Dictionary<string, int>();

        public string CellAt(int x, int y)
        {
            if (x < 0 || y < 0 || x >= GridWidth || y >= GridHeight) return TerrainWorldCodes.Wild;
            int idx = y * GridWidth + x;
            return idx >= 0 && idx < Cells.Count ? Cells[idx] : TerrainWorldCodes.Wild;
        }
    }

    public static class TerrainWorldCodes
    {
        /// <summary>无人区：有地形（荒野）但不属于任何政权与冲突范围。</summary>
        public const string Wild = "Wild";
    }
}
