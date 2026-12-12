using System;
using System.Collections.Generic;

namespace PPDPlacement
{
    /// <summary>取り出したノーツの属性（なければ各語彙の大きさ = 「なし」）</summary>
    public struct Retrieved
    {
        public int Length;          // 一致した文脈の長さ（0 = なし）
        public int Kind, Hold, X, Y, Angle;

        public static Retrieved None => new Retrieved
        {
            Length = 0,
            Kind = Vocab.NKind,
            Hold = Vocab.NHold,
            X = Vocab.NX,
            Y = Vocab.NY,
            Angle = Vocab.NAngle,
        };
    }

    /// <summary>
    /// 直近のノーツの並び（種類、x、y、タイミング）と、次のノーツのタイミングと同時押しの番号が同じだった
    /// 最後の場面で、次に置かれたノーツを覚えておく。
    /// 長い文脈（最大 RetrieveK 個）から順に探し、最初に見つかったものを返す。
    /// </summary>
    public sealed class NGramRetriever
    {
        readonly struct Key : IEquatable<Key>
        {
            readonly long e0, e1, e2, e3;
            readonly int k, dtq, idx;

            public Key(int k, long e0, long e1, long e2, long e3, int dtq, int idx)
            {
                this.k = k;
                this.e0 = e0;
                this.e1 = e1;
                this.e2 = e2;
                this.e3 = e3;
                this.dtq = dtq;
                this.idx = idx;
            }

            public bool Equals(Key o) => k == o.k && e0 == o.e0 && e1 == o.e1 && e2 == o.e2 && e3 == o.e3 && dtq == o.dtq && idx == o.idx;

            public override bool Equals(object obj) => obj is Key o && Equals(o);

            public override int GetHashCode() => HashCode.Combine(k, e0, e1, e2, e3, dtq, idx);
        }

        readonly int maxK;
        readonly Dictionary<Key, (int kind, int hold, int x, int y, int angle)> table = [];
        readonly List<long> hist = [];

        public NGramRetriever(int maxK = Vocab.RetrieveK)
        {
            if (maxK < 1 || maxK > 4) throw new ArgumentOutOfRangeException(nameof(maxK));
            this.maxK = maxK;
        }

        // 履歴の 1 要素（種類、x、y、タイミング）を 1 つの整数にする
        static long Entry(int kind, int x, int y, int dtq) => (uint)kind | ((long)x << 8) | ((long)y << 16) | ((long)(dtq + 2) << 24);

        Key MakeKey(int k, int dtq, int idx)
        {
            int n = hist.Count;
            long e0 = hist[n - k];
            long e1 = k > 1 ? hist[n - k + 1] : 0;
            long e2 = k > 2 ? hist[n - k + 2] : 0;
            long e3 = k > 3 ? hist[n - k + 3] : 0;
            return new Key(k, e0, e1, e2, e3, dtq, idx);
        }

        public Retrieved Query(int dtq, int idx)
        {
            for (int k = Math.Min(maxK, hist.Count); k >= 1; k--)
            {
                if (table.TryGetValue(MakeKey(k, dtq, idx), out var a))
                {
                    return new Retrieved { Length = k, Kind = a.kind, Hold = a.hold, X = a.x, Y = a.y, Angle = a.angle };
                }
            }
            return Retrieved.None;
        }

        /// <summary>決まったノーツを登録する（Query の後に呼ぶ）</summary>
        public void Add(int dtq, int idx, int kind, int hold, int x, int y, int angle)
        {
            for (int k = Math.Min(maxK, hist.Count); k >= 1; k--)
            {
                table[MakeKey(k, dtq, idx)] = (kind, hold, x, y, angle);
            }
            hist.Add(Entry(kind, x, y, dtq));
        }
    }
}
