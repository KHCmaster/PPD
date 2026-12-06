using PPDPlacement;
using System;
using Xunit;

namespace UnitTests.Libraries
{
    /// <summary>
    /// 生成のときの補正（v17）で使う部品のテストです。期待値は CPython（random、math.erf、generate_v3.jitter_calib）で求めたもの。
    /// </summary>
    public sealed class PPDPlacementCalibrationTests
    {
        [Fact]
        public void PyRandom_MatchesCPythonStringSeed()
        {
            // random.Random("style|7").random() を 3 回
            var r = new PyRandom("style|7");
            Assert.Equal(0.8190872113652661, r.Random());
            Assert.Equal(0.008950465735782398, r.Random());
            Assert.Equal(0.7642364953376991, r.Random());
        }

        [Fact]
        public void PyRandom_MatchesCPythonDistributions()
        {
            // r = random.Random("sec|123"); gauss, gauss, betavariate(2.5, 4), gammavariate(0.5, 1), randrange(10), randint(3, 9), gammavariate(3, 2)
            var r = new PyRandom("sec|123");
            Assert.Equal(-0.30048845804750857, r.Gauss(0, 1));
            Assert.Equal(-0.03731485103587511, r.Gauss(0, 1));
            Assert.Equal(0.20878982340405552, r.BetaVariate(2.5, 4.0));
            Assert.Equal(1.2043124221586767, r.GammaVariate(0.5, 1.0));
            Assert.Equal(8, r.RandRange(10));
            Assert.Equal(7, r.RandInt(3, 9));
            Assert.Equal(3.519201424865586, r.GammaVariate(3.0, 2.0));
        }

        [Theory]
        [InlineData(0.0, 0.0)]
        [InlineData(0.1, 0.1124629160182849)]
        [InlineData(0.5, 0.5204998778130465)]
        [InlineData(1.0, 0.8427007929497149)]
        [InlineData(-2.0, -0.9953222650189527)]
        [InlineData(3.5, 0.9999992569016276)]
        public void PreciseErf_MatchesCPython(double x, double expected)
        {
            Assert.Equal(expected, PreciseMath.Erf(x), 15);
        }

        [Fact]
        public void Jitter_MatchesPython()
        {
            const string json = """
                {"y_rev":[0.5,-0.25,0.1,0.0],"x_same":[1.0,2.0,3.0,4.0],"x_marg":[0.3],
                 "style_sd":{"y_rev":0.8,"x_marg":0.5,"chord":0.0},"style_q":{"x_marg":[-1.0,0.0,0.5,2.0]}}
                """;
            var c = Calibration.FromJson(json);
            var j = c.Jitter("42");
            // generate_v3.jitter_calib(calib, "42")
            Assert.Equal([-1.0369984036761473, -1.7869984036761473, -1.4369984036761472, -1.5369984036761473], j.Get("y_rev"));
            Assert.Equal([1.0, 2.0, 3.0, 4.0], j.Get("x_same"));
            Assert.Equal([0.46176036519000974], j.Get("x_marg"));
            Assert.Null(j.Get("chord"));
            // 元の補正は変えない。同じシードなら同じ癖
            Assert.Equal([0.5, -0.25, 0.1, 0.0], c.Get("y_rev"));
            Assert.Equal(j.Get("y_rev"), c.Jitter("42").Get("y_rev"));
            Assert.NotEqual(j.Get("y_rev"), c.Jitter("43").Get("y_rev"));
        }

        [Theory]
        [InlineData(0.25, 0)]
        [InlineData(0.3, 0)]
        [InlineData(0.5, 1)]
        [InlineData(1.0, 2)]
        [InlineData(2.0, 3)]
        public void Bucket_UsesTheEdges(double dbeats, int expected)
        {
            Assert.Equal(expected, Calibration.Bucket(dbeats));
        }

        [Fact]
        public void ChangedAlignMode_IsNotSupported()
        {
            Assert.Throws<NotSupportedException>(() => Calibration.FromJson("""{"align_mode":{"chord":true}}"""));
            Assert.False(Calibration.FromJson("""{"align_mode":{"first":0,"phase":true,"chord":false,"resume":false}}""").UsesAligner);
        }
    }
}
