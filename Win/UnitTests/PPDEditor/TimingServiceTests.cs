using PPDEditor;
using PPDEditor.Automation;
using System;
using Xunit;

namespace UnitTests.PPDEditor
{
    /// <summary>
    /// 拍と秒の変換と、グリッドへの丸め（TimingService）のテストです。
    /// </summary>
    public class TimingServiceTests
    {
        // 切り出す前の Seekmain.AdjusttimeWhenFixed の式（固定のとき）
        static float OldAdjust(float time, float bpm, float bpmStart, DisplayLineMode mode)
        {
            double size = mode switch
            {
                DisplayLineMode.Eigth => (double)1 / 2,
                DisplayLineMode.Sixteenth => (double)1 / 4,
                DisplayLineMode.ThirtySecond => (double)1 / 8,
                DisplayLineMode.SixtyFourth => (double)1 / 16,
                DisplayLineMode.Twelfth => (double)1 / 3,
                DisplayLineMode.TwentyFourth => (double)1 / 6,
                DisplayLineMode.FourthEighth => (double)1 / 12,
                _ => 1,
            };
            double bittime = 60 / (double)bpm;
            var a = (int)Math.Floor((time - 60 / bpm * bpmStart / bpm) / bittime / size);
            double st = a * bittime * size + bittime * bpmStart / bpm;
            double en = (a + 1) * bittime * size + bittime * bpmStart / bpm;
            return Math.Abs(time - st) > Math.Abs(time - en) ? (float)en : (float)st;
        }

        [Fact]
        public void SnapToGrid_SameAsTimeline()
        {
            var random = new Random(1234);
            foreach (DisplayLineMode mode in Enum.GetValues<DisplayLineMode>())
            {
                for (int i = 0; i < 2000; i++)
                {
                    var time = (float)(random.NextDouble() * 300);
                    var bpm = (float)(60 + random.NextDouble() * 200);
                    var offset = (float)(random.NextDouble() * 100 - 50);
                    Assert.Equal(OldAdjust(time, bpm, offset, mode), TimingService.SnapToGrid(time, bpm, offset, mode));
                }
            }
        }

        [Fact]
        public void BeatsAndSeconds()
        {
            // BPM 128、ずれなし: 64 拍目は 30 秒
            Assert.Equal(30, TimingService.BeatsToSeconds(64, 128, 0), 6);
            Assert.Equal(64, TimingService.SecondsToBeats(30, 128, 0), 6);
            // ずれは 60 × offset ÷ BPM² 秒（タイムラインの線と同じ）
            Assert.Equal(60.0 * 50 / (120 * 120), TimingService.GetOffsetSeconds(120, 50), 9);
            Assert.Equal(2 + 60.0 * 50 / (120 * 120), TimingService.BeatsToSeconds(4, 120, 50), 9);
            Assert.Equal(4, TimingService.SecondsToBeats(TimingService.BeatsToSeconds(4, 120, 50), 120, 50), 9);

            // 拍の位置はグリッドの線の上にある
            foreach (var beats in new[] { 0.0, 1, 2.5, 17.25, 100 })
            {
                var seconds = (float)TimingService.BeatsToSeconds(beats, 150, 30);
                Assert.Equal(seconds, TimingService.SnapToGrid(seconds, 150, 30, DisplayLineMode.Sixteenth), 4);
            }
            Assert.Equal(0.25, TimingService.GetGridSize(DisplayLineMode.Sixteenth));
            Assert.Equal(1.0 / 12, TimingService.GetGridSize(DisplayLineMode.FourthEighth));
        }

        [Fact]
        public void BpmFromTaps()
        {
            Assert.Null(TimingService.BpmFromTaps(null));
            Assert.Null(TimingService.BpmFromTaps([1]));
            Assert.Null(TimingService.BpmFromTaps([1, 1]));
            // 0.5 秒ごとに 5 回: 間は 4 つで 120
            Assert.Equal(120, TimingService.BpmFromTaps([0, 0.5, 1, 1.5, 2]).Value, 9);
        }
    }
}
