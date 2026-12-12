using System;
using System.Collections.Generic;
using System.Linq;

namespace PPDEditor.Command.PPDSheet
{
    /// <summary>
    /// 複数のマークを、それぞれ同じ行の中で指定した時間に動かします（小節に合わせるなど）。
    /// </summary>
    class ForceToNearBarCommand : Command
    {
        readonly Dictionary<Mark, float[]> lastTimes;
        readonly Dictionary<Mark, float[]> times;
        readonly SortedList<float, Mark>[] data;

        /// <param name="times">マークと、動かす先の [時間] か [時間, 終わりの時間]（ホールド）。</param>
        public ForceToNearBarCommand(SortedList<float, Mark>[] data, Dictionary<Mark, float[]> times)
        {
            this.data = data;
            this.times = Resolve(data, times);
            lastTimes = [];
            foreach (var mark in this.times.Keys)
            {
                if (mark is ExMark exmk)
                {
                    lastTimes[exmk] = [exmk.Time, exmk.EndTime];
                }
                else
                {
                    lastTimes[mark] = [mark.Time];
                }
            }
        }

        /// <summary>
        /// 動かすマークの数です（ほかのマークとぶつかって動かせないものは含まない）。
        /// </summary>
        public int Count
        {
            get { return times.Count; }
        }

        public override void Execute()
        {
            Change(times);
        }

        public override void Undo()
        {
            Change(lastTimes);
        }

        /// <summary>
        /// 動かす先がほかのマークとぶつかるマークを除きます。
        /// 以前は、ぶつかったマークを譜面から消していた（2 つのマークが同じ小節に寄るときなど）。
        /// 同じ時間に寄るマークが複数あるときは、その時間にいちばん近いマークだけを動かし、ほかは動かさない。
        /// </summary>
        private static Dictionary<Mark, float[]> Resolve(SortedList<float, Mark>[] data, Dictionary<Mark, float[]> times)
        {
            // 譜面にないマーク（ほかの操作で消したものなど）は動かさない
            var accepted = times.Where(p => data[(int)p.Key.Type].TryGetValue(p.Key.Time, out var found) && found == p.Key)
                .ToDictionary(p => p.Key, p => p.Value);
            bool changed;
            do
            {
                changed = false;
                // 動かさないことにしたマークは元の時間に残るので、ほかのマークがそこに来られなくなる。変わらなくなるまで繰り返す
                var moving = accepted.Where(p => p.Value[0] != p.Key.Time).Select(p => p.Key).ToHashSet();
                foreach (var group in moving.GroupBy(m => ((int)m.Type, accepted[m][0])).ToArray())
                {
                    var (type, target) = group.Key;
                    var occupied = data[type].TryGetValue(target, out var occupant) && !moving.Contains(occupant);
                    var winner = occupied ? null : group.OrderBy(m => Math.Abs(m.Time - target)).ThenBy(m => m.Time).First();
                    foreach (var mark in group)
                    {
                        if (mark != winner)
                        {
                            accepted.Remove(mark);
                            changed = true;
                        }
                    }
                }
            }
            while (changed);
            return accepted;
        }

        private void Change(Dictionary<Mark, float[]> values)
        {
            // 先に全部を外してから入れる（動かす先が、まだ動かしていないマークの時間のことがある）
            foreach (var mark in values.Keys)
            {
                data[(int)mark.Type].Remove(mark.Time);
            }
            foreach (var p in values)
            {
                if (p.Key is ExMark exmk)
                {
                    exmk.EndTime = p.Value[1];
                }
                p.Key.Time = p.Value[0];
                data[(int)p.Key.Type].Add(p.Key.Time, p.Key);
            }
        }

        public override CommandType CommandType
        {
            get { return CommandType.Time; }
        }
    }
}
