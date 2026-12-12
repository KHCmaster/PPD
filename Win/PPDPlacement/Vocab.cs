using System;

namespace PPDPlacement
{
    /// <summary>属性の語彙と量子化。モデルの入力と出力（埋め込みと分類の大きさ、ビンの切り方）と結びついているので、変えると配っているモデルと合わなくなる</summary>
    public static class Vocab
    {
        /// <summary>ボタンの種類（□ × ○ △ R L）。インデックス → PPD の ButtonType の値</summary>
        public static readonly int[] KindValues = { 0, 1, 2, 3, 8, 9 };
        public const int NKind = 6;

        public const int MaxGroup = 4;                 // 同時押しの最大数
        public const int NNGroup = MaxGroup;

        /// <summary>長押しの長さのクラス（0 = 単押し、i = HoldBeats[i - 1] 拍）</summary>
        public static readonly double[] HoldBeats =
        {
            1 / 32.0, 1 / 16.0, 1 / 12.0, 1 / 8.0, 1 / 6.0, 3 / 16.0, 1 / 4.0, 1 / 3.0, 3 / 8.0, 1 / 2.0,
            2 / 3.0, 3 / 4.0, 1.0, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 3.5, 4.0, 5.0, 6.0, 8.0, 12.0, 16.0,
        };
        public static readonly int NHold = HoldBeats.Length + 1;

        public const double ScreenW = 800.0, ScreenH = 450.0;
        public const double XYStep = 10.0;
        public const int NX = 81;                      // 0..800 を 10 刻み
        public const int NY = 46;                      // 0..450 を 10 刻み
        public const double AngleStepDeg = 5.0;
        public const int NAngle = 72;

        // 属性の手順（ヘッドの順番）
        public const int StepNGroup = 0, StepKind = 1, StepHold = 2, StepX = 3, StepY = 4, StepAngle = 5;
        public const int NSteps = 6;
        public static readonly string[] StepNames = { "ngroup", "kind", "hold", "x", "y", "angle" };
        public static readonly int[] StepSizes = { NNGroup, NKind, 0, NX, NY, NAngle };

        static Vocab()
        {
            StepSizes[StepHold] = NHold;
        }

        // 拍の特徴量
        public const int BeatRes = 48;                 // 1/48 拍の格子
        public const int DBeatGridMax = 4 * BeatRes;
        public const int NDBeat = 1 + DBeatGridMax + 16;
        public const int NPhase = BeatRes;
        public const int NDiffBins = 60;
        public const int NGroupCont = 14;
        public const int NGlobalCont = 5;

        public const int RetrieveK = 4;
        public const int CopyDK = 64;
        public const double CopyNullBias = 2.0;

        public static int KindIndex(int kindValue)
        {
            int i = Array.IndexOf(KindValues, kindValue);
            return i < 0 ? 0 : i;
        }

        public static bool IsKnownKind(int kindValue) => Array.IndexOf(KindValues, kindValue) >= 0;

        /// <summary>偶数への丸め（0.5 は 0、1.5 は 2）</summary>
        public static double RoundEven(double v) => Math.Round(v, MidpointRounding.ToEven);

        public static int XToBin(double x) => (int)Math.Clamp(RoundEven(x / XYStep), 0, NX - 1);

        public static int YToBin(double y) => (int)Math.Clamp(RoundEven(y / XYStep), 0, NY - 1);

        public static int AngleToBin(double angleRad)
        {
            double deg = FlooredMod(angleRad * (180.0 / Math.PI), 360.0);
            long b = (long)Math.Floor(deg / AngleStepDeg + 0.5);
            return (int)(((b % NAngle) + NAngle) % NAngle);
        }

        public static double BinToX(int b) => b * XYStep;

        public static double BinToY(int b) => b * XYStep;

        public static double BinToAngle(int b) => b * AngleStepDeg * (Math.PI / 180.0);

        /// <summary>剰余（結果は除数と同じ符号。C# の % は被除数と同じ符号）</summary>
        public static double FlooredMod(double a, double b)
        {
            double r = a % b;
            if (r != 0 && (r < 0) != (b < 0)) r += b;
            return r;
        }

        /// <summary>長押しの長さ（拍）→ クラス。対数で最も近いもの（単押しは 0）</summary>
        public static int HoldToClass(bool isHold, double durBeats)
        {
            if (!isHold) return 0;
            double ld = Math.Log(Math.Max(durBeats, 1e-3));
            int best = 0;
            double bestD = double.PositiveInfinity;
            for (int i = 0; i < HoldBeats.Length; i++)
            {
                double d = Math.Abs(ld - Math.Log(HoldBeats[i]));
                if (d < bestD)
                {
                    bestD = d;
                    best = i;
                }
            }
            return best + 1;
        }

        public static double HoldClassToBeats(int c) => c <= 0 ? 0.0 : HoldBeats[c - 1];

        /// <summary>拍の差 → ビン（NaN は 0、4 拍以下は 1/48 拍の格子、それより長いものは対数のビン）</summary>
        public static int DBeatToBin(double d)
        {
            if (!double.IsFinite(d)) return 0;
            double k = RoundEven(d * BeatRes);
            if (k <= DBeatGridMax) return (int)Math.Max(1, k);
            double lb = Math.Floor(Math.Log2(Math.Max(d, 4.0) / 4.0) * 4);
            return 1 + DBeatGridMax + (int)Math.Clamp(lb, 0, 15);
        }
    }
}
