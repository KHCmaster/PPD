using PPDEditor;
using System;
using Xunit;

namespace UnitTests.PPDEditor
{
    /// <summary>
    /// エディターのフレームを WPF の描画に合わせて進めるときの、進めるかどうかの判断とフレームの間隔のテストです。
    /// </summary>
    public class FramePacerTests
    {
        // 144 Hz の画面の i 番目のフレーム
        static TimeSpan Frame(int i) => TimeSpan.FromSeconds(i / 144.0);

        [Fact]
        public void Rendering_RunsOncePerFrame()
        {
            var pacer = new FramePacer();

            Assert.True(pacer.OnRendering(Frame(1), 1.000, busy: true, minimized: false));
            // 同じフレームでもう一度呼ばれても進めない
            Assert.False(pacer.OnRendering(Frame(1), 1.001, busy: true, minimized: false));
            Assert.True(pacer.OnRendering(Frame(2), 1.007, busy: true, minimized: false));
        }

        [Fact]
        public void Idle_ThinsOutFrames()
        {
            var pacer = new FramePacer();
            int Run(int from, bool busy)
            {
                var ran = 0;
                for (int i = from; i < from + 144; i++)
                {
                    if (pacer.OnRendering(Frame(i), i / 144.0, busy, minimized: false))
                    {
                        ran++;
                    }
                }
                return ran;
            }

            // 再生も記録もしていないときは、144 Hz の画面で 1 回おきに進める
            Assert.InRange(Run(0, busy: false), 71, 73);
            // 再生中は毎回
            Assert.Equal(144, Run(144, busy: true));
        }

        [Fact]
        public void FrameInterval_FollowsFrames()
        {
            var pacer = new FramePacer();
            Assert.Equal(1 / 60.0, pacer.FrameInterval, 6);

            for (int i = 0; i < 100; i++)
            {
                pacer.OnRendering(Frame(i), i / 144.0, busy: true, minimized: false);
            }
            Assert.Equal(1 / 144.0, pacer.FrameInterval, 4);

            // 長く止まっていたあとでも、平均は大きく振れない
            pacer.OnRendering(Frame(10000), 100, busy: true, minimized: false);
            Assert.InRange(pacer.FrameInterval, 1 / 144.0, 0.02);
        }

        [Fact]
        public void Timer_RunsOnlyWhileRenderingStopped()
        {
            var pacer = new FramePacer();
            // WPF が描き始める前は、タイマーで進める
            Assert.True(pacer.OnTimer(0.5, minimized: false));

            Assert.True(pacer.OnRendering(Frame(144), 1.0, busy: true, minimized: false));
            Assert.False(pacer.OnTimer(1.05, minimized: false));
            // 間引いてフレームを進めなくても、WPF が描いている間はタイマーで進めない
            Assert.False(pacer.OnRendering(Frame(145), 1.007, busy: false, minimized: false));
            Assert.False(pacer.OnTimer(1.1, minimized: false));

            // WPF が描かなくなったら、タイマーのたびに進める
            Assert.True(pacer.OnTimer(1.2, minimized: false));
            Assert.True(pacer.OnTimer(1.215, minimized: false));

            // また描き始めたら、タイマーでは進めない
            Assert.True(pacer.OnRendering(Frame(200), 1.22, busy: true, minimized: false));
            Assert.False(pacer.OnTimer(1.235, minimized: false));
        }

        [Fact]
        public void Minimized_RunsByTimer()
        {
            // 最小化している間は、WPF が描いても、タイマーで決まった間隔で進める
            var pacer = new FramePacer();
            Assert.True(pacer.OnRendering(Frame(144), 1.0, busy: true, minimized: false));
            Assert.False(pacer.OnRendering(Frame(150), 1.045, busy: true, minimized: true));
            Assert.True(pacer.OnTimer(1.05, minimized: true));
            Assert.True(pacer.OnTimer(1.065, minimized: true));

            // 元に戻したら、WPF の描画で進める
            Assert.True(pacer.OnRendering(Frame(160), 1.07, busy: true, minimized: false));
            Assert.False(pacer.OnTimer(1.08, minimized: false));
        }
    }
}
