using System;
using System.Collections.Generic;
using LinguaTide.Engine.Model;

namespace LinguaTide.Engine.Configuration
{
    /// <summary>
    /// v1.9 统一时间轴：时代、概念解锁与承载力抬升共用同一组锚点。
    /// 0–60 口传、60 文字、150 印刷、240 广播；承载力 K 的分段线性趋势在 60/150/240 三个锚点
    /// 依次到 1.10/1.20/1.30，240 年后（增长时限）保持 1.30 进入饱和期；300 年为主验收终局。
    /// </summary>
    public static class Timeline
    {
        public const int ScriptYear = 60;
        public const int PrintYear = 150;
        public const int BroadcastYear = 240;
        public const int CapacityGrowthEndYear = 240;
        public const int PrimaryValidationYear = 300;

        /// <summary>按世界年份返回时代（与概念解锁年份一致）。</summary>
        public static Era EraAt(int year)
        {
            if (year >= BroadcastYear) return Era.Broadcast;
            if (year >= PrintYear) return Era.Print;
            if (year >= ScriptYear) return Era.Script;
            return Era.Oral;
        }

        /// <summary>承载力趋势乘数（百分比整数便于精确断言）：1.00 起线性升到 1.30，240 年后恒定。</summary>
        public static double CapacityTrend(int year)
        {
            if (year <= 0) return 1.0;
            if (year <= ScriptYear) return 1.0 + 0.10 * year / ScriptYear;
            if (year <= PrintYear) return 1.10 + 0.10 * (year - ScriptYear) / (double)(PrintYear - ScriptYear);
            if (year <= BroadcastYear) return 1.20 + 0.10 * (year - PrintYear) / (double)(BroadcastYear - PrintYear);
            return 1.30;
        }
    }
}
