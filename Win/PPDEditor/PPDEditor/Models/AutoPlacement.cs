using PPDEditor.Command.PPDSheet;
using PPDPlacement;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditor.Models
{
    /// <summary>
    /// 自動配置の設定です（自動配置のドックで決める）。
    /// </summary>
    /// <param name="Bpm">曲の BPM（拍の長さを決める）。</param>
    /// <param name="Difficulty">譜面の難しさ（学習した譜面の難易度と同じ尺度。大きいほど難しい譜面に近づける）。</param>
    /// <param name="Seed">乱数のシード（同じシードと設定なら同じ結果になる）。</param>
    /// <param name="Temperature">サンプリングの温度（1 が学習した譜面に最も近い）。</param>
    /// <param name="HoldRules">長押しを次のタイミングまでに離し、ACFT の長いスライドの鎖をほかのノーツと重ねないか。</param>
    /// <param name="UseInputHolds">入力のロングマークの有無と長さを、そのまま使うか。</param>
    /// <param name="KeepGroups">マークが 1 つだけのタイミングを、同時押しにしないか。</param>
    /// <param name="EvenSpacing">決めた後に、単押しのまっすぐな並びを等間隔にするか（位置は 10 px 刻みで決めるので、斜めの並びなどは数 px ずれる）。</param>
    /// <param name="SmoothAngles">決めた後に、単押しの並びの角度を一定の割合で変わるようにするか（角度は 5° 刻みで決める）。</param>
    /// <param name="HideSourceLayer">新しいレイヤーに置くとき、元のレイヤーを隠すか。</param>
    public sealed record AutoPlacementSettings(float Bpm, float Difficulty, ulong Seed, float Temperature,
        bool HoldRules, bool UseInputHolds, bool KeepGroups, bool EvenSpacing, bool SmoothAngles, bool HideSourceLayer);

    /// <summary>
    /// 自動配置で置くときの入力です（<see cref="AutoPlacement.CreateInput"/> で作る）。
    /// </summary>
    /// <param name="Timings">タイミングにするマークの時間と、ロングマークの終わりの時間（ロングマークでなければ null）。</param>
    /// <param name="Replaced">選択範囲に置くときに、置き換える（消す）マーク。</param>
    public sealed record AutoPlacementInput((float Time, float? EndTime)[] Timings, Mark[] Replaced);

    /// <summary>
    /// 自動配置です。マークのタイミングから、ボタンの種類、長押し、位置、角度を学習済みのモデル（PPDPlacement のライブラリ）で決めます。
    /// </summary>
    /// <remarks>
    /// 同じ時間のマークは同時押しになる（数はマークの数）。マークのボタンの種類や位置は使わない。
    /// 選択範囲に置くときは、範囲の前後のマーク（と、範囲の中の選んでいない行のマーク）を文脈としてモデルに渡す。
    /// 前のノーツに続くように決め、後のタイミングまでにホールドを離し、ACFT の長いスライドの鎖をそれらと重ねない。
    /// </remarks>
    public static class AutoPlacement
    {
        /// <summary>
        /// 選択範囲に置くときに、文脈にする範囲の前のタイミングの数です。
        /// </summary>
        /// <remarks>
        /// 文脈のノーツもモデルが 1 つずつ読むので、多いと置くのが遅くなる。
        /// </remarks>
        public const int ContextGroupsBefore = 64;

        /// <summary>
        /// 選択範囲に置くときに、文脈にする範囲の後のタイミングの数です（範囲の後のノーツが現れる間、ACFT の長いスライドの鎖を重ねないため）。
        /// </summary>
        public const int ContextGroupsAfter = 16;

        // 自動配置で置いたマークの、置いたときの記録（マークがなくなれば、記録も消える）
        static readonly ConditionalWeakTable<Mark, PlacedGroup> placedGroups = [];

        /// <summary>
        /// 1 つのタイミングに置いたマークと、そのタイミングにした元のマークです。
        /// </summary>
        /// <param name="timings">タイミングにした元のマーク（時間と、ロングマークの終わりの時間）。</param>
        /// <param name="marks">置いたマークと、置いたときの時間とロングマークの終わりの時間。</param>
        sealed class PlacedGroup((float Time, float? EndTime)[] timings, (Mark Mark, float Time, float? EndTime)[] marks)
        {
            public (float Time, float? EndTime)[] Timings { get; } = timings;

            public (Mark Mark, float Time, float? EndTime)[] Marks { get; } = marks;

            /// <summary>
            /// 置いたマークがどれも、置いたときの時間と長さのまま、レイヤーにあるかです。
            /// </summary>
            public bool IsIntact(PPDSheet sheet)
            {
                return Marks.All(p => sheet.Data[(int)p.Mark.Type].TryGetValue(p.Time, out var current) && current == p.Mark
                    && (current as ExMark)?.EndTime == p.EndTime);
            }
        }

        /// <summary>
        /// マークから、置くときの入力を作ります。
        /// </summary>
        /// <remarks>
        /// 自動配置で置いたマークが置いたときのまま残っているタイミングでは、そのタイミングに置いたマーク全部の代わりに、
        /// 置いたときにタイミングにした元のマークを使う（置き換えるのは、そのタイミングに置いたマーク全部）。
        /// 置き直すたびに同時押しが増えたり、置いたロングマークが入力のロングマークになったりしないようにするため。
        /// </remarks>
        /// <param name="sheet">マークのあるレイヤー。</param>
        /// <param name="marks">タイミングにするマーク（選択範囲のマークか、レイヤーのマーク全部）。</param>
        public static AutoPlacementInput CreateInput(PPDSheet sheet, IEnumerable<Mark> marks)
        {
            var timings = new List<(float Time, float? EndTime)>();
            var replaced = new List<Mark>();
            var used = new HashSet<PlacedGroup>();
            foreach (var group in marks.GroupBy(m => RoundTime(m.Time)))
            {
                var placed = FindPlacedGroup(sheet, group);
                if (placed == null)
                {
                    timings.AddRange(group.Select(m => (m.Time, (m as ExMark)?.EndTime)));
                    replaced.AddRange(group);
                }
                else if (used.Add(placed))
                {
                    timings.AddRange(placed.Timings);
                    replaced.AddRange(placed.Marks.Select(p => p.Mark));
                }
            }
            return new AutoPlacementInput([.. timings], [.. replaced]);
        }

        // マークがどれも同じときに置いたもので、そのとき置いたマークが全部そのまま残っていれば、その記録を返す
        private static PlacedGroup FindPlacedGroup(PPDSheet sheet, IEnumerable<Mark> marks)
        {
            PlacedGroup found = null;
            foreach (var mark in marks)
            {
                if (!placedGroups.TryGetValue(mark, out var group) || (found != null && group != found))
                {
                    return null;
                }
                found = group;
            }
            return found != null && found.IsIntact(sheet) ? found : null;
        }

        /// <summary>
        /// 選択範囲に置くときに、文脈にするマークを選びます。置き換えないマークのうち、置き換えるタイミングの間にあるものと、
        /// その前の <see cref="ContextGroupsBefore"/> 個と後の <see cref="ContextGroupsAfter"/> 個のタイミングにあるもの。
        /// </summary>
        /// <param name="marks">レイヤーのマーク全部。</param>
        /// <returns>時間の順のマーク。</returns>
        public static Mark[] SelectContext(IEnumerable<Mark> marks, AutoPlacementInput input)
        {
            if (input.Timings.Length == 0)
            {
                return [];
            }
            var replaced = new HashSet<Mark>(input.Replaced, ReferenceEqualityComparer.Instance);
            var others = marks.Where(m => !replaced.Contains(m)).ToArray();
            var first = input.Timings.Min(t => t.Time);
            var last = input.Timings.Max(t => t.Time);
            var from = others.Select(m => m.Time).Where(t => t < first).Distinct().OrderDescending().Take(ContextGroupsBefore).DefaultIfEmpty(first).Min();
            var to = others.Select(m => m.Time).Where(t => t > last).Distinct().Order().Take(ContextGroupsAfter).DefaultIfEmpty(last).Max();
            return [.. others.Where(m => m.Time >= from && m.Time <= to).OrderBy(m => m.Time)];
        }

        /// <summary>
        /// マークを、文脈（そのまま残すノーツ）にします。
        /// </summary>
        public static NoteInput ToContext(Mark mark)
        {
            var exMark = mark as ExMark;
            return new NoteInput
            {
                Time = mark.Time,
                Kind = (int)mark.Type,
                Hold = exMark != null,
                EndTime = exMark?.EndTime,
                X = mark.Position.X,
                Y = mark.Position.Y,
                Angle = mark.Rotation,
            };
        }

        /// <summary>
        /// マークのタイミングから、生成の入力を作ります。
        /// </summary>
        /// <param name="marks">マークの時間と、ロングマークの終わりの時間（ロングマークでなければ null）。</param>
        /// <param name="slideScales">イベントの時間と、その時間からのスライドの倍率。</param>
        /// <param name="context">文脈にするノーツ（ボタンの種類などをすべて決めたもの。結果には入らない）。</param>
        public static GenerateRequest CreateRequest(IEnumerable<(float Time, float? EndTime)> marks, AutoPlacementSettings settings,
            IEnumerable<(float Time, float SlideScale)> slideScales, IEnumerable<NoteInput> context = null)
        {
            var request = new GenerateRequest
            {
                Bpm = settings.Bpm,
                Difficulty = settings.Difficulty,
                SlideScale = new SlideScale(slideScales.Select(e => ((double)e.Time, (double)e.SlideScale))),
            };
            var notes = new List<NoteInput>();
            foreach (var (time, endTime) in marks)
            {
                var note = new NoteInput { Time = time };
                if (settings.UseInputHolds)
                {
                    note.Hold = endTime.HasValue;
                    if (endTime.HasValue)
                    {
                        note.EndTime = endTime.Value;
                    }
                }
                notes.Add(note);
            }
            // 同じ時間では文脈のノーツを先にする（モデルは、先に読んだノーツに続けて決める）
            request.Notes.AddRange((context ?? []).Concat(notes).OrderBy(n => n.Time));
            return request;
        }

        public static GenerateOptions CreateOptions(AutoPlacementSettings settings)
        {
            return new GenerateOptions
            {
                Temperature = settings.Temperature,
                Seed = settings.Seed,
                HoldRules = settings.HoldRules,
                KeepGroups = settings.KeepGroups,
                EvenSpacing = settings.EvenSpacing,
                SmoothAngles = settings.SmoothAngles,
            };
        }

        /// <summary>
        /// モデルを確かめ（なければダウンロードし）、読み込んで、ノーツを決めます。
        /// </summary>
        /// <param name="report">今していることと、その終わった割合（分からないときは null）を知らせます（別のスレッドから呼ぶことがある）。</param>
        public static async Task<List<NoteOutput>> RunAsync(PlacementModelFile modelFile, GenerateRequest request, GenerateOptions options,
            Action<string, double?> report, CancellationToken cancellationToken)
        {
            report(Utility.Language["APChecking"], null);
            if (!await Task.Run(modelFile.IsValid, cancellationToken).ConfigureAwait(false))
            {
                var downloading = String.Format(Utility.Language["APDownloading"], modelFile.SizeInMegabytes);
                report(downloading, 0);
                await modelFile.DownloadAsync(new CallbackProgress(value => report(downloading, value)), cancellationToken).ConfigureAwait(false);
            }
            report(Utility.Language["APLoading"], null);
            var model = await Task.Run(modelFile.Load, cancellationToken).ConfigureAwait(false);
            var generating = Utility.Language["APGenerating"];
            report(generating, 0);
            return await Task.Run(() => new Generator(model).Generate(request, options, new CallbackProgress(value => report(generating, value)), null, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 決めたノーツをレイヤーに置きます。<paramref name="replaced"/> があれば、先に消して置き換えます。
        /// まとめて 1 つのコマンドにするので、1 回の「元に戻す」で元に戻ります。
        /// 置いたマークには自動配置の印（<see cref="AutoPlacementFlag"/>、値はモデルの版）を付け、印を保存できるように ID を付けます。
        /// </summary>
        /// <param name="request">ノーツを決めたときの入力（ノーツの時間を、元のマークの時間に戻すのに使う）。</param>
        /// <param name="timings">タイミングにしたマーク（置いたマークと一緒に覚えておき、置き直すときに使う。<see cref="CreateInput"/>）。</param>
        /// <param name="replaced">消すマーク（このレイヤーのもの）。</param>
        /// <param name="version">印の値にするモデルの版（null なら配っているモデルの版）。</param>
        /// <returns>置いたマーク（同じボタンの同じ時間や、同じボタンのロングマークの間にあって置けなかったものは入らない）。</returns>
        public static List<Mark> AddNotes(PPDSheet sheet, IEnumerable<NoteOutput> notes, GenerateRequest request,
            IEnumerable<(float Time, float? EndTime)> timings, Mark[] replaced = null, string version = null)
        {
            KeyValuePair<string, string>[] flag = [new(AutoPlacementFlag.Key, version ?? PlacementModelFile.Default.Version)];
            // 生成したノーツの時間は小数 6 桁に丸めてあるので、元のマークの時間（float）に戻す。
            // 入力の時間は float を double にしたものなので、float に戻すと元の値になる
            var times = new Dictionary<double, float>();
            foreach (var input in request.Notes)
            {
                times.TryAdd(Math.Round(input.Time, 6), (float)input.Time);
            }
            var placed = new List<Mark>();
            sheet.StartGroupCommand();
            try
            {
                if (replaced != null)
                {
                    sheet.DeleteMarks(replaced);
                }
                foreach (var note in notes)
                {
                    var time = times.TryGetValue(Math.Round(note.Time, 6), out var sourceTime) ? sourceTime : (float)note.Time;
                    // ボタンの種類（0～3 は □×○△、8 は R、9 は L）は ButtonType と同じ値
                    var mark = note.Hold
                        ? sheet.AddExMark(time, (float)note.EndTime, (float)note.X, (float)note.Y, (float)note.Angle, note.Kind, sheet.NextID(), flag, false)
                        : sheet.AddMark(time, (float)note.X, (float)note.Y, (float)note.Angle, note.Kind, sheet.NextID(), flag, false);
                    if (mark != null)
                    {
                        placed.Add(mark);
                    }
                }
            }
            finally
            {
                sheet.EndGroupCommand();
            }
            Remember(placed, timings);
            return placed;
        }

        // 置いたマークを、タイミングにした元のマークと一緒に、タイミングごとに覚えておく
        private static void Remember(List<Mark> placed, IEnumerable<(float Time, float? EndTime)> timings)
        {
            var sources = timings.GroupBy(t => RoundTime(t.Time)).ToDictionary(g => g.Key, g => g.ToArray());
            foreach (var group in placed.GroupBy(m => RoundTime(m.Time)))
            {
                if (sources.TryGetValue(group.Key, out var source))
                {
                    var record = new PlacedGroup(source, [.. group.Select(m => (m, m.Time, (m as ExMark)?.EndTime))]);
                    foreach (var mark in group)
                    {
                        placedGroups.AddOrUpdate(mark, record);
                    }
                }
            }
        }

        // モデルと同じく、小数 6 桁に丸めた時間を同じタイミングとする
        private static double RoundTime(float time)
        {
            return Math.Round(time, 6);
        }

        /// <summary>
        /// 報告されたその場で呼ぶ IProgress です（Progress&lt;T&gt; と違い、呼んだスレッドで順に呼ぶ）。
        /// </summary>
        sealed class CallbackProgress(Action<double> callback) : IProgress<double>
        {
            public void Report(double value)
            {
                callback(value);
            }
        }
    }
}
