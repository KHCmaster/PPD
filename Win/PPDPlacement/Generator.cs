using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PPDPlacement
{
    /// <summary>入力のノーツ。time 以外は省略でき、省略したものを生成する（すべてあるノーツは文脈として使う）</summary>
    public sealed class NoteInput
    {
        public double Time { get; set; }
        public int? Kind { get; set; }
        public bool? Hold { get; set; }
        public double? EndTime { get; set; }
        public double? X { get; set; }
        public double? Y { get; set; }
        public double? Angle { get; set; }

        public bool IsComplete => Kind.HasValue && Hold.HasValue && X.HasValue && Y.HasValue && Angle.HasValue;

        public bool HasAny => Kind.HasValue || Hold.HasValue || X.HasValue || Y.HasValue || Angle.HasValue;
    }

    /// <summary>生成したノーツ（角度はラジアン、時刻は秒）</summary>
    public sealed class NoteOutput
    {
        public double Time { get; set; }
        public int Kind { get; set; }
        public bool Hold { get; set; }
        public double EndTime { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Angle { get; set; }
        public bool IsContext { get; set; }
    }

    public sealed class GenerateOptions
    {
        public double Temperature { get; set; } = 1.0;
        /// <summary>1 未満にすると上位の候補だけから選ぶ（譜面は単調になる。1 がデータに最も近い）</summary>
        public double TopP { get; set; } = 1.0;
        public int MaxSimultaneous { get; set; } = Vocab.MaxGroup;
        /// <summary>時刻ごとのノーツが 1 つのとき、同時押しにしない</summary>
        public bool KeepGroups { get; set; }
        /// <summary>null なら毎回違う結果になる</summary>
        public ulong? Seed { get; set; }
        /// <summary>文脈のノーツも結果に入れる</summary>
        public bool ReturnAll { get; set; }
        /// <summary>長押しと ACFT の長いスライドの規則（ScreenRules）を使う</summary>
        public bool HoldRules { get; set; } = true;
        /// <summary>生成した後に、単押しのまっすぐな並びを等間隔にする（<see cref="NoteCorrection.CorrectSpacing"/>）</summary>
        public bool EvenSpacing { get; set; } = true;
        /// <summary>生成した後に、単押しの並びの角度を一定の割合で変わるようにする（<see cref="NoteCorrection.CorrectAngles"/>）</summary>
        public bool SmoothAngles { get; set; } = true;
        /// <summary>1 回の生成で使うスレッドの数（0 = 自動。結果はスレッドの数によらない）</summary>
        public int Threads { get; set; }
        /// <summary>生成時の補正（<see cref="PPDPlacement.Calibration"/>）を使う。false なら使わない</summary>
        public bool Calibrate { get; set; } = true;
        /// <summary>使う補正。null ならモデルの重みファイルに入っているもの（<see cref="PlacementModel.Calibration"/>）</summary>
        public Calibration Calibration { get; set; }
    }

    public sealed class GenerateRequest
    {
        public double Bpm { get; set; }
        public double Difficulty { get; set; } = 20.0;
        public List<NoteInput> Notes { get; set; } = [];
        /// <summary>ACFT のスライドの倍率（null なら 1）</summary>
        public SlideScale SlideScale { get; set; }
    }

    /// <summary>生成の途中の値を受け取る（テストと調査用）</summary>
    public interface IGenerationObserver
    {
        void OnEncoded(float[] gvec, float[] encProj, int groups);
        void OnDecoderState(int pos, ReadOnlySpan<float> h);
        /// <summary>手順 step の（コピーを混ぜた後の）ロジットか対数確率</summary>
        void OnStep(int pos, int step, ReadOnlySpan<float> logits);
    }

    /// <summary>
    /// 譜面のノーツの属性を生成する。
    /// タイミングのエンコーダーが曲全体を見たうえで、ノーツを 1 つずつ、グループの大きさ → 種類 → 長押し → x → y → 角度 の順に決める。
    /// </summary>
    public sealed class Generator
    {
        readonly PlacementModel model;

        public Generator(PlacementModel model)
        {
            this.model = model;
        }

        /// <param name="progress">タイミングのグループを 1 つ決めるごとに、終わった割合（0～1）を報告する。</param>
        /// <param name="observer">途中の値を受け取る（テストと調査用。ふつうは null）。</param>
        /// <param name="cancellationToken">取り消すと、グループの間で OperationCanceledException を投げる。</param>
        public List<NoteOutput> Generate(GenerateRequest request, GenerateOptions options = null,
            IProgress<double> progress = null, IGenerationObserver observer = null, CancellationToken cancellationToken = default)
        {
            options ??= new GenerateOptions();
            var m = model;
            var cfg = m.Config;
            int d = cfg.DModel;
            double bpm = request.Bpm;
            if (!(bpm > 0)) throw new ArgumentException("bpm must be positive");
            double difficulty = request.Difficulty;
            int maxSim = Math.Max(1, Math.Min(Vocab.MaxGroup, options.MaxSimultaneous));
            ulong seed = options.Seed ?? (ulong)Random.Shared.NextInt64();
            var sampler = new Sampler(options.Temperature, options.TopP, seed);

            // 時刻（小数 6 桁に丸めたもの）ごとのグループ。グループの中は入力の順
            var groups = new Dictionary<double, List<NoteInput>>();
            foreach (var n in request.Notes)
            {
                double key = Math.Round(n.Time, 6);
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
                list.Add(n);
            }
            var gtimes = groups.Keys.OrderBy(t => t).ToArray();
            int G = gtimes.Length;
            var result = new List<NoteOutput>();
            if (G == 0) return result;
            // 文脈も入れた全部のノーツと、入力で位置と角度を決めてあったか（整えるときに動かさない）
            var all = new List<NoteOutput>();
            var givenPosition = new List<bool>();
            var givenAngle = new List<bool>();

            double phase = Features.EstimatePhase(gtimes, bpm);
            var gf = Features.Groups(gtimes, bpm, phase);
            var gl = Features.Global(difficulty, bpm, G, gtimes[G - 1] - gtimes[0]);
            var gvec = m.GlobalVector(gl);
            var encProj = m.EncodeProjected(gf, gvec, G);
            observer?.OnEncoded(gvec, encProj, G);
            cancellationToken.ThrowIfCancellationRequested();

            var s = new DecodeSession(m);
            using var pool = new WorkerPool(options.Threads > 0 ? options.Threads : WorkerPool.DefaultCount);
            s.SetPool(pool);
            var retriever = new NGramRetriever();
            var gDtq = Features.GroupDtq(gtimes, bpm);

            // 生成時の補正（譜面ごとの癖の揺らぎを先に決める）、フレーズ検索、揃えた区間、区間のコピー
            string seedText = seed.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var calib0 = options.Calibrate ? options.Calibration ?? m.Calibration : null;
            var calib = calib0 != null && !calib0.IsEmpty ? calib0.Jitter(seedText) : null;
            bool usePh = cfg.Phrase;
            var phCal = calib?.Get("phrase");
            var tracker = usePh || phCal != null || calib?.Has("phrase_copy") == true ? new PhraseTracker(gtimes, bpm, phase) : null;
            var aligner = calib?.UsesAligner == true ? new AlignTracker(gtimes, bpm, phase) : null;
            var secs = calib != null && calib.GetScalar("sec_copy", 0.0) > 0 ? new SectionCopier(gtimes, bpm, phase, calib, seedText) : null;
            int lastSize = 0;                                   // 前のグループのノーツの数
            var onsetHist = new List<List<(int x, int y)>>();   // タイミングごとのノーツの位置のビン
            var onsetAng = new List<List<int>>();               // その角度のビン
            var farPos = new Dictionary<int, HashSet<int>>();   // 8 タイミングより前のノーツの x → y
            var seenAng = new HashSet<int>();                   // それまでのノーツの角度
            var recent = new List<(int x, int y)>();
            var cl = new float[128];
            var ph = new float[Vocab.NX];
            var ySel = new bool[Vocab.NY];
            var xSel = new bool[Vocab.NX];
            var x = new float[d];
            var h = new float[d];
            var z = new float[d];
            var f = new float[d];
            var logits = new float[Vocab.NX];
            var lp = new float[Vocab.NX];
            var allowedX = new bool[Vocab.NX];
            var allowedY = new bool[Vocab.NY];
            var allowedG = new bool[Vocab.NNGroup];
            var allowedH = new bool[Vocab.NHold];
            var fits = new bool[Vocab.NHold];
            var cells = new bool[Vocab.NX * Vocab.NY];
            int pKind = Vocab.NKind, pHold = Vocab.NHold, pX = Vocab.NX, pY = Vocab.NY, pAngle = Vocab.NAngle;
            int ppX = Vocab.NX, ppY = Vocab.NY;            // prev の 1 つ前（prev_delta 用）
            int pos = 0;

            ScreenRules rules = options.HoldRules ? new ScreenRules(bpm, request.SlideScale) : null;
            var known = new HashSet<NoteInput>(ReferenceEqualityComparer.Instance);
            if (rules != null)
            {
                foreach (var n in request.Notes)
                {
                    if (n.IsComplete && (!n.Hold.Value || n.EndTime.HasValue))
                    {
                        rules.Add(n.Kind.Value, n.Time, n.Hold.Value, n.Hold.Value ? n.EndTime.Value : n.Time, n.X.Value, n.Y.Value);
                        known.Add(n);
                    }
                }
            }

            for (int g = 0; g < G; g++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double t = gtimes[g];
                double? tNext = g + 1 < G ? gtimes[g + 1] : null;
                rules?.Prune(t);
                var inputs = groups[t];
                bool anyFields = inputs.Any(n => n.HasAny);
                int? forcedSize = null;
                if (anyFields || inputs.Count >= 2 || options.KeepGroups) forcedSize = Math.Max(1, Math.Min(inputs.Count, maxSim));
                int size = forcedSize ?? 1;
                var placed = new List<(int x, int y)>();
                int? cb = g > 0 ? Calibration.Bucket((t - gtimes[g - 1]) * bpm / 60.0) : null;
                int? stX = null, stY = null;            // 前の動きをそのまま続けるビン
                if (calib != null && lastSize == 1 && pX < Vocab.NX && ppX < Vocab.NX)
                {
                    int mdx = pX - ppX, mdy = pY - ppY;
                    if (mdx != 0 || mdy != 0)
                    {
                        stX = pX + mdx;
                        stY = pY + mdy;
                    }
                }
                if (g > Calibration.RevisitBack)
                {
                    foreach (var (fx, fy) in onsetHist[g - Calibration.RevisitBack - 1])
                    {
                        if (!farPos.TryGetValue(fx, out var set)) farPos[fx] = set = [];
                        set.Add(fy);
                    }
                }
                if (g > 0) seenAng.UnionWith(onsetAng[g - 1]);
                recent.Clear();                         // 2..8 タイミング前のノーツ
                for (int gg = Math.Max(0, g - Calibration.RevisitBack); gg < g - 1; gg++) recent.AddRange(onsetHist[gg]);
                var secPos = secs?.Positions(g, onsetHist, onsetAng);
                var placedAng = new List<int>();
                for (int i = 0; i < size; i++)
                {
                    var noteIn = i < inputs.Count ? inputs[i] : new NoteInput { Time = t };
                    int dtq = i == 0 ? gDtq[g] : -1;
                    var r = retriever.Query(dtq, i);
                    var phq = tracker?.Query(g, i, dtq);
                    var alq = aligner?.Query(g, i);
                    CopyChoice cp;
                    if (secPos != null)                 // コピーする区間：元のタイミングの位置と大きさ
                    {
                        cp = i < secPos.Count ? new CopyChoice { Xy = secPos[i], Size = secPos.Count } : new CopyChoice { Size = secPos.Count };
                    }
                    else
                    {
                        cp = calib?.ChooseCopy(i, alq, phq, sampler.Draw);
                    }
                    var forceXy = cp?.Xy;
                    int? copySize = cp?.Size;
                    var mphq = usePh ? phq : null;      // モデルに渡すフレーズ検索
                    // 最も長く続いているフレーズの一致の値（補正の phrase）
                    int[] pc = null;
                    float pcBonus = 0;
                    if (phCal != null && phq != null)
                    {
                        int best = phq.Best(out int pcC);
                        if (pcC >= 1)
                        {
                            pc = new int[Vocab.NSteps];
                            for (int st = Vocab.StepKind; st < Vocab.NSteps; st++) pc[st] = phq.Cand[st][best];
                            pcBonus = (float)phCal[Phrase.RunBin(pcC)];
                        }
                    }

                    // デコーダーの入力
                    Array.Copy(encProj, g * d, x, 0, d);
                    m.DIdx.AddRow(i, x);
                    m.DKnownNg.AddRow(i == 0 ? 0 : size, x);
                    m.PKind.AddRow(pKind, x);
                    m.PHold.AddRow(pHold, x);
                    m.PX.AddRow(pX, x);
                    m.PY.AddRow(pY, x);
                    m.PAngle.AddRow(pAngle, x);
                    m.PSame.AddRow(i > 0 ? 1 : 0, x);
                    for (int j = 0; j < d; j++) x[j] += gvec[j];
                    if (cfg.Retrieve)
                    {
                        m.QLen.AddRow(r.Length, x);
                        m.QKind.AddRow(r.Kind, x);
                        m.QHold.AddRow(r.Hold, x);
                        m.QX.AddRow(r.X, x);
                        m.QY.AddRow(r.Y, x);
                        m.QAngle.AddRow(r.Angle, x);
                    }
                    if (cfg.PrevDelta)
                    {
                        m.PdxEmb.AddRow(PlacementModel.DeltaIndex(pX, ppX, Vocab.NX), x);
                        m.PdyEmb.AddRow(PlacementModel.DeltaIndex(pY, ppY, Vocab.NY), x);
                    }
                    if (mphq != null)
                    {
                        m.PhraseSourceSum(mphq, f);
                        for (int j = 0; j < d; j++) x[j] += f[j];
                    }
                    s.SetPosition(m, pos);
                    m.DecodeStep(s, x, h);
                    observer?.OnDecoderState(pos, h);

                    // グループの大きさ（グループの最初のノーツで決める）
                    Array.Copy(h, z, d);
                    Step(Vocab.StepNGroup, s, z, pos, 0, 0, logits, f, lp, observer, null, 0, 0, out var lg);
                    if (i == 0 && forcedSize == null)
                    {
                        if (copySize.HasValue)
                        {
                            size = Math.Min(copySize.Value, maxSim);
                        }
                        else
                        {
                            for (int c = 0; c < Vocab.NNGroup; c++) allowedG[c] = c < maxSim;
                            var w = Work(lg, cl);
                            calib?.Size(w, cb);
                            size = sampler.Sample(w, allowedG) + 1;
                        }
                    }
                    m.AttrEmb[Vocab.StepNGroup].AddRow(size - 1, z);

                    // 種類
                    Step(Vocab.StepKind, s, z, pos, 0, r.Kind, logits, f, lp, observer, mphq, 0, 0, out lg);
                    int k;
                    if (noteIn.Kind.HasValue)
                    {
                        k = Vocab.KindIndex(noteIn.Kind.Value);
                    }
                    else
                    {
                        var w = Work(lg, cl);
                        calib?.Kind(w, cb, i == 0 ? pKind : null);
                        PhraseBonus(w, pc, Vocab.StepKind, pcBonus);
                        k = sampler.Sample(w);
                    }
                    Commit(Vocab.StepKind, s, k);
                    m.AttrEmb[Vocab.StepKind].AddRow(k, z);

                    // 長押しと長さのクラス
                    int kindVal = Vocab.KindValues[k];
                    Step(Vocab.StepHold, s, z, pos, 0, r.Hold, logits, f, lp, observer, mphq, 0, 0, out lg);
                    {
                        var w = Work(lg, cl);
                        PhraseBonus(w, pc, Vocab.StepHold, pcBonus);
                        lg = w;
                    }
                    bool? hv = noteIn.Hold;
                    if (rules != null) rules.HoldFits(kindVal, t, tNext, fits);
                    int hc;
                    if (hv.HasValue && !hv.Value)
                    {
                        hc = 0;
                    }
                    else if (hv == true && noteIn.EndTime.HasValue)
                    {
                        hc = Vocab.HoldToClass(true, (noteIn.EndTime.Value - t) * bpm / 60.0);
                    }
                    else if (hv == true)
                    {
                        bool anyFit = false;
                        for (int c = 0; c < Vocab.NHold; c++)
                        {
                            allowedH[c] = c > 0;
                            if (rules != null && c > 0 && fits[c]) anyFit = true;
                        }
                        if (anyFit)
                        {
                            for (int c = 0; c < Vocab.NHold; c++) allowedH[c] &= fits[c];
                        }
                        hc = sampler.Sample(lg, allowedH);
                    }
                    else
                    {
                        hc = rules != null ? sampler.Sample(lg, fits) : sampler.Sample(lg);
                    }
                    Commit(Vocab.StepHold, s, hc);
                    m.AttrEmb[Vocab.StepHold].AddRow(hc, z);
                    if (cfg.PosLayers > 0) m.PosStack(s, z);

                    bool isContext = noteIn.IsComplete;
                    double endT = hc > 0 ? t + Vocab.HoldClassToBeats(hc) * 60.0 / bpm : t;
                    if (hv == true && noteIn.EndTime.HasValue) endT = noteIn.EndTime.Value;
                    bool isHold = hc > 0;
                    if (isHold && !isContext)
                    {
                        // 規則がなくても、次のタイミングまでには離す
                        if (tNext.HasValue && endT > tNext.Value) endT = tNext.Value;
                        if (endT <= t)
                        {
                            isHold = false;
                            endT = t;
                        }
                    }
                    bool hasCells = rules != null && rules.FreeCells(kindVal, t, isHold, endT, cells);

                    // x
                    Step(Vocab.StepX, s, z, pos, pX, r.X, logits, f, lp, observer, mphq, 0, 0, out lg);
                    bool[] xOk = null;
                    if (hasCells)
                    {
                        for (int c = 0; c < Vocab.NX; c++)
                        {
                            bool any = false;
                            for (int yb = 0; yb < Vocab.NY && !any; yb++) any = cells[c * Vocab.NY + yb];
                            allowedX[c] = any;
                        }
                        xOk = allowedX;
                    }
                    int xb;
                    if (noteIn.X.HasValue)
                    {
                        xb = Vocab.XToBin(noteIn.X.Value);
                    }
                    else if (forceXy.HasValue && forceXy.Value.x >= 0 && forceXy.Value.x < Vocab.NX
                             && (xOk == null || !Any(xOk) || xOk[forceXy.Value.x]))
                    {
                        xb = forceXy.Value.x;
                    }
                    else
                    {
                        if (cp?.CandX != null) xOk = Only(xOk, cp.CandX, xSel);
                        var w = Work(lg, cl);
                        if (calib != null)
                        {
                            calib.Straight(w, cb, i == 0 ? stX : null);
                            calib.PosX(w, i, cb, pX, pY, recent);
                        }
                        PhraseBonus(w, pc, Vocab.StepX, pcBonus);
                        calib?.AlignBonus(w, alq, i, true);
                        xb = xOk != null ? sampler.Sample(w, xOk) : sampler.Sample(w);
                    }
                    Commit(Vocab.StepX, s, xb);
                    m.AttrEmb[Vocab.StepX].AddRow(xb, z);
                    if (cfg.DeltaEmbed) m.DxEmb.AddRow(PlacementModel.DeltaIndex(xb, pX, Vocab.NX), z);

                    // y（同時押しのノーツを重ねない）
                    Step(Vocab.StepY, s, z, pos, pY, r.Y, logits, f, lp, observer, mphq, xb, 0, out lg);
                    int yb2;
                    if (noteIn.Y.HasValue)
                    {
                        yb2 = Vocab.YToBin(noteIn.Y.Value);
                    }
                    else
                    {
                        for (int c = 0; c < Vocab.NY; c++) allowedY[c] = true;
                        foreach (var (px, py) in placed)
                        {
                            if (Math.Abs(px - xb) <= 2)
                            {
                                for (int c = 0; c < Vocab.NY; c++) allowedY[c] &= Math.Abs(c - py) > 2;
                            }
                        }
                        if (hasCells)
                        {
                            bool any = false;
                            for (int c = 0; c < Vocab.NY; c++) any |= allowedY[c] && cells[xb * Vocab.NY + c];
                            if (any)
                            {
                                for (int c = 0; c < Vocab.NY; c++) allowedY[c] &= cells[xb * Vocab.NY + c];
                            }
                        }
                        if (forceXy.HasValue && xb == forceXy.Value.x && forceXy.Value.y >= 0 && forceXy.Value.y < Vocab.NY
                            && (!Any(allowedY) || allowedY[forceXy.Value.y]))
                        {
                            yb2 = forceXy.Value.y;
                        }
                        else
                        {
                            var yOk = allowedY;
                            if (cp?.CandX != null)
                            {
                                var vy = new List<int>();
                                for (int c = 0; c < cp.CandX.Length; c++)
                                {
                                    if (cp.CandX[c] == xb) vy.Add(cp.CandY[c]);
                                }
                                yOk = Only(allowedY, vy.ToArray(), ySel);
                            }
                            var w = Work(lg, cl);
                            if (calib != null)
                            {
                                calib.Straight(w, cb, i == 0 && stX.HasValue && xb == stX.Value ? stY : null);
                                calib.PosY(w, i, cb, pX, pY, xb, recent, farPos);
                            }
                            if (pc != null && xb == pc[Vocab.StepX]) PhraseBonus(w, pc, Vocab.StepY, pcBonus);
                            calib?.AlignBonus(w, alq, i, false, xb);
                            yb2 = sampler.Sample(w, yOk);
                        }
                    }
                    Commit(Vocab.StepY, s, yb2);
                    m.AttrEmb[Vocab.StepY].AddRow(yb2, z);
                    if (cfg.DeltaEmbed) m.DyEmb.AddRow(PlacementModel.DeltaIndex(yb2, pY, Vocab.NY), z);

                    // 角度
                    Step(Vocab.StepAngle, s, z, pos, pAngle, r.Angle, logits, f, lp, observer, mphq, xb, yb2, out lg);
                    int? fa = secPos != null ? secs.Angle(i) : null;     // コピーする区間：元の角度
                    int ab;
                    if (noteIn.Angle.HasValue)
                    {
                        ab = Vocab.AngleToBin(noteIn.Angle.Value);
                    }
                    else if (fa.HasValue)
                    {
                        ab = fa.Value;
                    }
                    else
                    {
                        var w = Work(lg, cl);
                        calib?.AngleTilt(w, i, cb, pAngle, seenAng);
                        if (pc != null && xb == pc[Vocab.StepX] && yb2 == pc[Vocab.StepY]) PhraseBonus(w, pc, Vocab.StepAngle, pcBonus);
                        ab = sampler.Sample(w);
                    }
                    Commit(Vocab.StepAngle, s, ab);

                    placed.Add((xb, yb2));
                    placedAng.Add(ab);
                    var note = new NoteOutput
                    {
                        Time = t,
                        Kind = kindVal,
                        Hold = isHold,
                        EndTime = endT,
                        X = noteIn.X ?? Vocab.BinToX(xb),
                        Y = noteIn.Y ?? Vocab.BinToY(yb2),
                        Angle = noteIn.Angle ?? Vocab.BinToAngle(ab),
                        IsContext = isContext,
                    };
                    all.Add(note);
                    givenPosition.Add(noteIn.X.HasValue || noteIn.Y.HasValue);
                    givenAngle.Add(noteIn.Angle.HasValue);
                    if (rules != null && !known.Contains(noteIn)) rules.Add(kindVal, t, isHold, endT, note.X, note.Y);
                    ppX = pX;
                    ppY = pY;
                    pKind = k;
                    pHold = hc;
                    pX = xb;
                    pY = yb2;
                    pAngle = ab;
                    retriever.Add(dtq, i, k, hc, xb, yb2, ab);
                    tracker?.Add(k, hc, xb, yb2, ab);
                    aligner?.Add(k, hc, xb, yb2, ab);
                    pos++;
                }
                lastSize = size;
                onsetHist.Add(placed);
                onsetAng.Add(placedAng);
                progress?.Report((g + 1) / (double)G);
            }

            if (options.EvenSpacing)
            {
                // ACFT の長いスライドは、鎖を確かめて置いたので動かさない
                var movable = new bool[all.Count];
                for (int i = 0; i < all.Count; i++) movable[i] = !(givenPosition[i] || (all[i].Hold && ScreenRules.IsSlide(all[i].Kind)));
                Func<int, double, double, bool> covered = null;
                if (rules != null)
                {
                    // 動かしたノーツを、表示中の長いスライドの鎖の上にしない
                    var pieces = rules.ChainPieces(all);
                    covered = (i, px, py) => rules.Covers(pieces, all[i], px, py);
                }
                NoteCorrection.CorrectSpacing(all, movable, covered);
            }
            if (options.SmoothAngles)
            {
                NoteCorrection.CorrectAngles(all, [.. givenAngle.Select(given => !given)]);
            }
            foreach (var note in all)
            {
                if (!note.IsContext || options.ReturnAll) result.Add(note);
            }
            return result;
        }

        /// <summary>手順を 1 つ進め、選ぶための値（コピーを混ぜたものはその対数確率）を lg に返す</summary>
        void Step(int step, DecodeSession s, float[] z, int pos, int prev, int retrieved, float[] logits, float[] f, float[] lp,
            IGenerationObserver observer, PhraseQuery phrase, int curX, int curY, out ReadOnlySpan<float> lg)
        {
            var m = model;
            int C = Vocab.StepSizes[step];
            m.HeadStep(step, s, z, prev, retrieved, logits, f, phrase, curX, curY);
            if (m.Config.CopyHeads > 0 && step != Vocab.StepNGroup)
            {
                m.CopyStep(step, s, f, logits, lp);
                lg = new ReadOnlySpan<float>(lp, 0, C);
            }
            else
            {
                lg = new ReadOnlySpan<float>(logits, 0, C);
            }
            observer?.OnStep(pos, step, lg);
        }

        /// <summary>補正を足すための lg の写し</summary>
        static Span<float> Work(ReadOnlySpan<float> lg, float[] buf)
        {
            lg.CopyTo(buf);
            return buf.AsSpan(0, lg.Length);
        }

        /// <summary>最も長く続いているフレーズの一致の値に calib["phrase"][一致の長さ] を足す</summary>
        static void PhraseBonus(Span<float> w, int[] pc, int step, float bonus)
        {
            if (pc == null) return;
            int v = pc[step];
            if (v >= 0 && v < w.Length) w[v] += bonus;
        }

        static bool Any(bool[] a)
        {
            foreach (var v in a)
            {
                if (v) return true;
            }
            return false;
        }

        /// <summary>allowed を vals のビンだけに絞る（何も残らなければそのまま）。結果は buf か allowed</summary>
        static bool[] Only(bool[] allowed, int[] vals, bool[] buf)
        {
            Array.Clear(buf);
            bool anyV = false;
            foreach (int v in vals)
            {
                if (v >= 0 && v < buf.Length)
                {
                    buf[v] = true;
                    anyV = true;
                }
            }
            if (!anyV) return allowed;
            if (allowed != null && Any(allowed))
            {
                for (int i = 0; i < buf.Length; i++) buf[i] &= allowed[i];
            }
            return Any(buf) ? buf : allowed;
        }

        void Commit(int step, DecodeSession s, int value)
        {
            if (model.Config.CopyHeads > 0) PlacementModel.CopyCommit(step, s, value);
        }
    }
}
