using System;

namespace PPDEditor
{
    /// <summary>
    /// エディターのフレームを、WPF が画面を描く前（CompositionTarget.Rendering）に進めるときの、進めるかどうかの判断と、フレームの間隔です。
    /// </summary>
    /// <remarks>
    /// 時間は秒で受け取る（テストで決まった時間を渡せるように、時計は持たない）。
    /// </remarks>
    sealed class FramePacer
    {
        /// <summary>
        /// 再生も記録もしていないときの、フレームの最短の間隔（秒）です。
        /// 60 Hz の画面では毎回、144 Hz の画面では 1 回おきに進む（以前と同じく 60 fps くらいにして、CPU を使いすぎないようにする）。
        /// </summary>
        public const double IdleInterval = 0.012;

        /// <summary>
        /// WPF が画面を描かなくなったと見なす時間（秒）です。これより長く描いていなければ、タイマーで進める。
        /// </summary>
        public const double StallTime = 0.1;

        // 間隔の平均を追う速さ（1 フレームで差の 1/10 だけ近づく）
        const double Smoothing = 0.1;
        // 平均に入れる間隔の上限（止まっていた間の長い間隔で、平均が大きく振れないようにする）
        const double MaxInterval = 0.1;

        TimeSpan lastRenderingTime = TimeSpan.MinValue;
        // WPF が最後に画面を描こうとした時間（間引いてフレームを進めなかったときも含む）
        double lastRenderingTick = double.NaN;
        double lastFrameTime = double.NaN;

        /// <summary>
        /// 進めたフレームの間隔の平均（秒）です。
        /// </summary>
        public double FrameInterval { get; private set; } = 1 / 60.0;

        /// <summary>
        /// WPF が画面を描く前に呼びます。このときにフレームを進めるなら true を返します。
        /// </summary>
        /// <param name="renderingTime">RenderingEventArgs.RenderingTime です。同じフレームで何回も呼ばれることがあるので、前と同じなら進めない。</param>
        /// <param name="now">今の時間（秒）です。</param>
        /// <param name="busy">再生か記録をしているかです。していなければ、フレームを間引く。</param>
        /// <param name="minimized">ウィンドウを最小化しているかです。</param>
        public bool OnRendering(TimeSpan renderingTime, double now, bool busy, bool minimized)
        {
            if (renderingTime == lastRenderingTime)
            {
                return false;
            }
            lastRenderingTime = renderingTime;
            // 最小化している間は、タイマーで決まった間隔で進める（WPF が描く間隔は延びることがある）
            if (minimized)
            {
                return false;
            }
            lastRenderingTick = now;
            if (!busy && now - lastFrameTime < IdleInterval)
            {
                return false;
            }
            StartFrame(now);
            return true;
        }

        /// <summary>
        /// タイマーで呼びます。最小化しているときと、WPF がしばらく画面を描いていないときは、呼ばれるたびに true を返します（タイマーの間隔でフレームを進める）。
        /// </summary>
        /// <param name="now">今の時間（秒）です。</param>
        /// <param name="minimized">ウィンドウを最小化しているかです。</param>
        public bool OnTimer(double now, bool minimized)
        {
            if (!minimized && now - lastRenderingTick < StallTime)
            {
                return false;
            }
            StartFrame(now);
            return true;
        }

        private void StartFrame(double now)
        {
            if (!double.IsNaN(lastFrameTime))
            {
                var interval = Math.Clamp(now - lastFrameTime, 0, MaxInterval);
                FrameInterval += (interval - FrameInterval) * Smoothing;
            }
            lastFrameTime = now;
        }
    }
}
