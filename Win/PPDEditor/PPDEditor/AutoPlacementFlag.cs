using System.Collections.Generic;
using System.Linq;

namespace PPDEditor
{
    /// <summary>
    /// 自動配置で置いたマークの印です（マークのパラメーター __ap__ に、モデルの版を入れる）。
    /// </summary>
    /// <remarks>
    /// 自動配置で決めたもの（位置、角度、ボタン、長押しかどうか）をユーザーが変えると外す。元に戻すと、印も戻る。
    /// タイミングだけを変えたとき（時間をずらす、小節線に合わせるなど）と、そのままコピーしたときは残す。
    /// パラメーターとして譜面に保存する（パラメーターは ID のあるマークにしか保存されないので、置くときに ID を付ける）が、
    /// パラメーターの編集やスクリプトには見せない。
    /// </remarks>
    public static class AutoPlacementFlag
    {
        /// <summary>
        /// 印のパラメーターのキーです。
        /// </summary>
        public const string Key = "__ap__";

        /// <summary>
        /// 画面に出さないパラメーターのキーかどうかです。
        /// </summary>
        public static bool IsHidden(string key)
        {
            return key == Key;
        }

        /// <summary>
        /// 画面に出すパラメーター（印を除いたもの）です。
        /// </summary>
        public static IEnumerable<KeyValuePair<string, string>> Visible(IEnumerable<KeyValuePair<string, string>> parameters)
        {
            return parameters.Where(p => !IsHidden(p.Key));
        }

        /// <summary>
        /// 印を除いたパラメーターです（ボタンを変えてコピーするときなど）。
        /// </summary>
        public static KeyValuePair<string, string>[] Without(KeyValuePair<string, string>[] parameters)
        {
            return parameters == null ? null : [.. Visible(parameters)];
        }

        /// <summary>
        /// マークに印があるかどうかです。
        /// </summary>
        public static bool Has(Mark mark)
        {
            return mark?[Key] != null;
        }

        /// <summary>
        /// 新しく作ったマーク（元に戻すときは捨てるもの）から印を外します。
        /// </summary>
        public static void Remove(Mark mark)
        {
            mark?.RemoveParameter(Key);
        }

        /// <summary>
        /// コマンドで変えたマークから印を外し、元に戻すときに戻します。
        /// </summary>
        /// <remarks>
        /// マウスで動かしている間は同じコマンドを何度も実行するので、外したときの値は最初のものを覚えておく。
        /// </remarks>
        public sealed class Removal
        {
            readonly Dictionary<Mark, string> removed = [];

            /// <summary>
            /// マークの印を外します。
            /// </summary>
            public void Remove(Mark mark)
            {
                var value = mark[Key];
                if (value != null)
                {
                    removed[mark] = value;
                    mark.RemoveParameter(Key);
                }
            }

            /// <summary>
            /// 外した印を戻します（元に戻すとき）。
            /// </summary>
            public void Restore()
            {
                foreach (var pair in removed)
                {
                    pair.Key[Key] = pair.Value;
                }
            }

            /// <summary>
            /// マークの印を戻します（変えた値が元と同じになったとき）。
            /// </summary>
            public void Restore(Mark mark)
            {
                if (removed.TryGetValue(mark, out var value))
                {
                    mark[Key] = value;
                }
            }
        }
    }
}
