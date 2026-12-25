using System;
using System.Globalization;
using System.Text;

namespace LinguaTide.Engine.Random
{
    /// <summary>
    /// 全部模拟随机数的唯一来源：由世界线种子、年份、阶段、决策码、行动者与抽取序号哈希派生。
    /// 不使用 System.Random / DateTime / Guid / string.GetHashCode，保证同种子可复现且不依赖运行环境。
    /// </summary>
    public static class HashRng
    {
        public static double Uniform01(string worldlineSeed, int year, string stageCode,
            string decisionCode, int actorId, int drawIndex)
        {
            if (worldlineSeed == null) throw new ArgumentNullException(nameof(worldlineSeed));
            var key = string.Concat(
                worldlineSeed, "|",
                year.ToString(CultureInfo.InvariantCulture), "|",
                stageCode ?? string.Empty, "|",
                decisionCode ?? string.Empty, "|",
                actorId.ToString(CultureInfo.InvariantCulture), "|",
                drawIndex.ToString(CultureInfo.InvariantCulture));
            ulong h = Fnv1a64(key);
            h = Mix(h);
            // 取高 53 位映射到 [0,1)；不包含 1。
            return (h >> 11) * (1.0 / 9007199254740992.0);
        }

        public static ulong HashKey(string text)
        {
            return Mix(Fnv1a64(text ?? string.Empty));
        }

        private static ulong Fnv1a64(string text)
        {
            const ulong offset = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offset;
            var bytes = Encoding.UTF8.GetBytes(text);
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash = unchecked(hash * prime);
            }
            return hash;
        }

        private static ulong Mix(ulong z)
        {
            unchecked
            {
                z = (z ^ (z >> 33)) * 0xff51afd7ed558ccdUL;
                z = (z ^ (z >> 33)) * 0xc4ceb9fe1a85ec53UL;
                return z ^ (z >> 33);
            }
        }
    }

    /// <summary>
    /// 一个按顺序取数的随机流：同一 code/actor 的每次 Next 递增 drawIndex。
    /// 不同决策码彼此独立，不会因调用顺序变化而相互影响。
    /// </summary>
    public sealed class RandStream
    {
        private readonly string _seed;
        private readonly int _year;
        private readonly string _stage;
        private readonly string _code;
        private readonly int _actorId;
        private readonly int _startIndex;
        private int _index;

        public RandStream(string seed, string stage, string code, int actorId = 0, int year = 0, int startIndex = 0)
        {
            _seed = seed ?? throw new ArgumentNullException(nameof(seed));
            _stage = stage ?? string.Empty;
            _code = code ?? string.Empty;
            _actorId = actorId;
            _year = year;
            _startIndex = startIndex;
            _index = startIndex;
        }

        public int DrawCount { get { return _index - _startIndex; } }

        public double Next()
        {
            return HashRng.Uniform01(_seed, _year, _stage, _code, _actorId, _index++);
        }

        public int NextInt(int maxExclusive)
        {
            if (maxExclusive <= 0) throw new ArgumentOutOfRangeException(nameof(maxExclusive));
            int value = (int)Math.Floor(Next() * maxExclusive);
            if (value >= maxExclusive) value = maxExclusive - 1;
            return value;
        }

        public double Range(double minInclusive, double maxExclusive)
        {
            return minInclusive + (maxExclusive - minInclusive) * Next();
        }

        public int RangeInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive) return minInclusive;
            return minInclusive + NextInt(maxExclusive - minInclusive);
        }
    }
}
