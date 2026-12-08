using System;

namespace PPDEditor.Automation
{
    /// <summary>
    /// 拍と秒の変換と、グリッドへの丸めです。タイムラインのグリッドと同じ式を使います。
    /// </summary>
    /// <remarks>
    /// 拍は 4 分音符の数です。BPM のずれ（bpmOffset）だけ、拍の 0 の位置がずれます（ずれの秒は 60 × bpmOffset ÷ BPM²。TimeLineDrawer と同じ）。
    /// BPM を変えるイベントは考えません（エディターのグリッドと同じ）。
    /// </remarks>
    public static class TimingService
    {
        /// <summary>
        /// 表示レベルの 1 マスの長さ（拍）を返します。
        /// </summary>
        public static double GetGridSize(DisplayLineMode mode)
        {
            return mode switch
            {
                DisplayLineMode.Fourth => 1,
                DisplayLineMode.Eigth => (double)1 / 2,
                DisplayLineMode.Sixteenth => (double)1 / 4,
                DisplayLineMode.ThirtySecond => (double)1 / 8,
                DisplayLineMode.SixtyFourth => (double)1 / 16,
                DisplayLineMode.Twelfth => (double)1 / 3,
                DisplayLineMode.TwentyFourth => (double)1 / 6,
                DisplayLineMode.FourthEighth => (double)1 / 12,
                _ => 1,
            };
        }

        /// <summary>
        /// 時間をいちばん近いグリッドの線に合わせます（タイムラインの「固定」のときと同じ）。
        /// </summary>
        /// <param name="time">時間（秒）。</param>
        /// <param name="bpm">レイヤーの BPM。</param>
        /// <param name="bpmOffset">レイヤーの BPM のずれ。</param>
        /// <param name="mode">表示レベル。</param>
        public static float SnapToGrid(float time, float bpm, float bpmOffset, DisplayLineMode mode)
        {
            double size = GetGridSize(mode);
            double bittime = 60 / (double)bpm;
            var a = (int)Math.Floor((time - 60 / bpm * bpmOffset / bpm) / bittime / size);
            double st = a * bittime * size + bittime * bpmOffset / bpm;
            double en = (a + 1) * bittime * size + bittime * bpmOffset / bpm;
            if (Math.Abs(time - st) > Math.Abs(time - en))
            {
                return (float)en;
            }
            return (float)st;
        }

        /// <summary>
        /// 拍の 0 の位置（秒）を返します。
        /// </summary>
        public static double GetOffsetSeconds(float bpm, float bpmOffset)
        {
            double bittime = 60 / (double)bpm;
            return bittime * bpmOffset / bpm;
        }

        /// <summary>
        /// 拍の 0 の位置（秒）から、レイヤーの BPM のずれを求めます（<see cref="GetOffsetSeconds"/> の逆）。
        /// </summary>
        public static double ToBpmOffset(double offsetSeconds, float bpm)
        {
            return offsetSeconds * bpm * bpm / 60;
        }

        /// <summary>
        /// 拍を秒に変換します。
        /// </summary>
        public static double BeatsToSeconds(double beats, float bpm, float bpmOffset)
        {
            return beats * 60 / bpm + GetOffsetSeconds(bpm, bpmOffset);
        }

        /// <summary>
        /// 秒を拍に変換します。
        /// </summary>
        public static double SecondsToBeats(double seconds, float bpm, float bpmOffset)
        {
            return (seconds - GetOffsetSeconds(bpm, bpmOffset)) * bpm / 60;
        }

        /// <summary>
        /// タップした時刻（秒）から BPM を計算します（BPM 計測のドックと同じく、間隔の平均から求める）。
        /// </summary>
        /// <returns>BPM。時刻が 2 つ未満か、間隔が 0 以下のときは null。</returns>
        public static double? BpmFromTaps(double[] taps)
        {
            if (taps == null || taps.Length < 2)
            {
                return null;
            }
            var span = taps[^1] - taps[0];
            if (span <= 0)
            {
                return null;
            }
            return 60 * (taps.Length - 1) / span;
        }
    }
}
