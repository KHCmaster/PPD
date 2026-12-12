using PPDEditorCommon;
using PPDEditor.ViewModels.Docks;
using PPDFramework;
using PPDFramework.PPDStructure.PPDData;
using System.Numerics;
using PPDMath;
using Point = Vortice.Mathematics.Int2;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PPDEditor.Command.PPDSheet
{
    public class PPDSheet
    {
        public enum Direction
        {
            Up = 0,
            Left = 1,
            Down = 2,
            Right = 3
        }
        readonly int[] defaultDrawingOrder = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
        public event EventHandler DisplayDataChanged;
        public event EventHandler CommandChanged;
        string name;
        CustomPoint recstart = new(-1, -1);
        CustomPoint recend = new(-2, -1);
        private float bpm = 100;
        private float bpmstart;
        private int defaultinterval = 240;
        private DisplayLineMode displayMode = DisplayLineMode.Fourth;
        private DisplayBeatType beatType = DisplayBeatType.Fourth;
        int[] focusedmark = [-1, -1];
        readonly SortedList<float, Mark>[] data;
        readonly SortedList<float, SameTimingMarks> data2;
        readonly List<Mark> dataForColorDraw;
        readonly CommandManager commandManager;
        const int buttonnum = 10;

        // 毎フレームの更新と描画で、時間の近いマークだけを見るための状態。
        // activeGroups は、更新が要るマーク（Mark.IsActive）がある時間の、data2 の番号（小さい順）
        List<int> activeGroups = [];
        List<int> nextActiveGroups = [];
        bool fullUpdateRequired = true;
        float lastUpdateTime;
        float lastBp;
        EventManagerViewModel lastEvents;
        int lastEventsVersion;
        Mark[] sortedMarks = new Mark[buttonnum];
        readonly bool[] areaRows = new bool[buttonnum];
        // 見え始める時間などを比べるときの、float の誤差のための余裕（秒）
        const float WindowMargin = 0.01f;

        /// <summary>
        /// 以前と同じく、毎フレームすべてのマークを更新して描くかです（テストで、時間の近いマークだけを見たときと比べるため）。
        /// </summary>
        internal bool AlwaysFullUpdate { get; set; }

        /// <summary>
        /// 最後の UpdateMark で更新した時間（data2 の要素）の数です（テストで使う）。
        /// </summary>
        internal int UpdatedGroupCount { get; private set; }

        /// <summary>
        /// 時間軸に表示している行（範囲選択で使う）を返します。テストで差し替えます。
        /// </summary>
        internal Func<int[]> GetVisibleRows { get; set; } = () => WindowUtility.TimeLineForm.RowManager.OrderedVisibleRows;

        /// <summary>
        /// 次のマークの ID を返します。テストで差し替えます。
        /// </summary>
        internal Func<uint> NextID { get; set; } = () => WindowUtility.LayerManager.IDProvider.Next();

        /// <summary>
        /// 譜面のイベント（表示やノーツの種類、描く順番）です。テストで差し替えます。
        /// </summary>
        internal Func<EventManagerViewModel> GetEvents { get; set; } = () => WindowUtility.EventManager.ViewModel;
        public PPDSheet()
        {
            dataForColorDraw = [];
            commandManager = new CommandManager();
            commandManager.CommandChanged += CommandManager_CommandChanged;
            data = new SortedList<float, Mark>[buttonnum];
            for (int i = 0; i < buttonnum; i++)
            {
                data[i] = [];
            }
            data2 = [];
        }

        void CommandManager_CommandChanged(CommandType commandType)
        {
            if ((commandType & CommandType.Time) == CommandType.Time)
            {
                ChangeDrawData();
            }
            CommandChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ChangeDrawData()
        {
            foreach (SameTimingMarks marks in data2.Values)
            {
                marks.Clear();
            }
            for (int i = 0; i < data.Length; i++)
            {
                foreach (KeyValuePair<float, Mark> pair in data[i])
                {
                    if (!data2.TryGetValue(pair.Key, out SameTimingMarks marks))
                    {
                        marks = [];
                        data2.Add(pair.Key, marks);
                    }
                    marks.Add(pair.Value);
                }
            }
            var removes = data2.Where(p => p.Value.Count == 0).Select(p => p.Key).ToArray();
            foreach (var remove in removes)
            {
                data2.Remove(remove);
            }

            // 番号が変わり、マークが増えたり時間が変わったりしたので、次の更新ではすべてのマークを見る
            fullUpdateRequired = true;
            activeGroups.Clear();
            for (int i = 0; i < data2.Count; i++)
            {
                if (HasActiveMark(data2.Values[i]))
                {
                    activeGroups.Add(i);
                }
            }
        }

        private static bool HasActiveMark(SameTimingMarks marks)
        {
            for (int i = 0; i < marks.Count; i++)
            {
                if (marks[i].IsActive)
                {
                    return true;
                }
            }
            return false;
        }

        // keys（小さい順）で、value 以上の最初の番号
        private static int LowerBound(IList<float> keys, float value)
        {
            int low = 0, high = keys.Count;
            while (low < high)
            {
                var middle = (low + high) >> 1;
                if (keys[middle] < value)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            return low;
        }

        // keys（小さい順）で、value より大きい最初の番号
        private static int UpperBound(IList<float> keys, float value)
        {
            int low = 0, high = keys.Count;
            while (low < high)
            {
                var middle = (low + high) >> 1;
                if (keys[middle] <= value)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            return low;
        }

        public float BPM
        {
            get
            {
                return bpm;
            }
            set
            {
                bpm = value;
                DisplayDataChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public float BPMStart
        {
            get
            {
                return bpmstart;
            }
            set
            {
                bpmstart = value;
                DisplayDataChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public string DisplayName
        {
            get
            {
                return name;
            }
            set
            {
                name = value;
            }
        }
        public int DisplayWidth
        {
            get
            {
                return defaultinterval;
            }
            set
            {
                defaultinterval = value;
                DisplayDataChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public DisplayLineMode DisplayMode
        {
            get
            {
                return displayMode;
            }
            set
            {
                displayMode = value;
                DisplayDataChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public DisplayBeatType BeatType
        {
            get
            {
                return beatType;
            }
            set
            {
                beatType = value;
                DisplayDataChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public CustomPoint RecStart
        {
            get
            {
                return recstart;
            }
            set
            {
                recstart = value;
            }
        }
        public CustomPoint RecEnd
        {
            get
            {
                return recend;
            }
            set
            {
                recend = value;
            }
        }

        public bool AreaSelectionEnabled
        {
            get
            {
                return recstart.X != recend.X;
            }
        }

        /// <summary>
        /// 範囲を選んでいるか（選び始めていて、時間の幅がある）です。
        /// </summary>
        /// <remarks>
        /// <see cref="AreaSelectionEnabled"/> は時間の幅だけを見るので、マークを置いたり選んだりして範囲を消したとき（始まりを -1 にする）も true のことがある。
        /// </remarks>
        public bool HasAreaSelection
        {
            get
            {
                return recstart.X != -1 && recstart.Y != -1 && AreaSelectionEnabled;
            }
        }

        public int[] FocusedMark
        {
            get
            {
                return focusedmark;
            }
            set
            {
                focusedmark = value;
            }
        }

        public bool Undo()
        {
            if (commandManager.CanUndo)
            {
                commandManager.Undo();
                return commandManager.CanUndo;
            }
            return false;
        }

        public bool CanUndo
        {
            get
            {
                return commandManager.CanUndo;
            }
        }

        public bool Redo()
        {
            if (commandManager.CanRedo)
            {
                commandManager.Redo();
                return commandManager.CanRedo;
            }
            return false;
        }

        public bool CanRedo
        {
            get
            {
                return commandManager.CanRedo;
            }
        }

        public SortedList<float, Mark>[] Data
        {
            get
            {
                return data;
            }
        }

        public Mark[] GetAreaData()
        {
            return GetAreaData(false);
        }

        public Mark[] GetAreaData(bool onlyHead)
        {
            if (recstart.X == -1 || recstart.Y == -1)
            {
                return [];
            }
            var rows = GetVisibleRows();
            var width = Math.Abs(recstart.X - recend.X);
            int starty = (recstart.Y <= recend.Y ? recstart.Y : recend.Y);
            int height = Math.Abs(recstart.Y - recend.Y) + 1;
            var selectedRows = new List<int>();
            for (int i = starty; i < Math.Min(starty + height, rows.Length); i++)
            {
                selectedRows.Add(rows[i]);
            }
            selectedRows.Sort();
            float starttime = (recstart.X <= recend.X ? recstart.X : recend.X);
            float endtime = starttime + width;
            int num = 0;
            int[] startnum = new int[10];
            for (int i = 0; i < startnum.Length; i++)
            {
                startnum[i] = -1;
            }
            foreach (var row in selectedRows)
            {
                bool first = true;
                for (int j = 0; j < data[row].Count; j++)
                {
                    if (data[row].Keys[j] < starttime) continue;
                    if (data[row].Keys[j] > endtime) break;
                    if (first)
                    {
                        first = false;
                        startnum[row] = j;
                    }
                    num++;
                }
            }
            Mark[] mks = new Mark[num];
            int iter = 0;
            while (true)
            {
                float minimumtime = float.MaxValue;
                int minimumnum = -1;
                foreach (var row in selectedRows)
                {
                    if (startnum[row] == -1 || startnum[row] >= data[row].Count)
                    {
                        continue;
                    }
                    if (data[row].Keys[startnum[row]] > endtime)
                    {
                        startnum[row] = -1;
                        continue;
                    }
                    if (minimumtime > data[row].Keys[startnum[row]])
                    {
                        minimumnum = row;
                        minimumtime = data[row].Keys[startnum[row]];
                        continue;
                    }
                }
                if (minimumnum == -1)
                {
                    break;
                }
                else
                {
                    mks[iter] = data[minimumnum].Values[startnum[minimumnum]];
                    iter++;
                    startnum[minimumnum]++;
                    if (onlyHead)
                    {
                        return [mks[0]];
                    }
                }
            }
            return mks;
        }

        public int AreaSelectionCount
        {
            get
            {
                return GetAreaData().Length;
            }
        }

        public Mark AddMark(float time, int num, bool selectMark = true)
        {
            return AddMark(time, 400, 225, 0, num, 0, selectMark);
        }
        public Mark AddMark(float time, float x, float y, float rotation, int num, uint id, bool selectMark = true)
        {
            return AddMark(time, x, y, rotation, num, id, null, selectMark);
        }
        public Mark AddMark(float time, float x, float y, float rotation, int num, uint id, KeyValuePair<string, string>[] parameters, bool selectMark = true)
        {
            var position = MathCompat.ClampSharpDX(new Vector2(x, y), Vector2.Zero, new Vector2(800, 450));
            rotation = NormalizeAngle(rotation);
            if (num >= 0 && num < 10)
            {
                if (!data[num].ContainsKey(time) && !Checklongmark(num, time))
                {
                    var mk = CreateMark(position.X, position.Y, (ButtonType)num, time, rotation, id);
                    if (parameters != null)
                    {
                        foreach (var parameter in parameters)
                        {
                            mk[parameter.Key] = parameter.Value;
                        }
                    }
                    var command = new AddMarkCommand(data, mk);
                    commandManager.AddCommand(command);
                    if (selectMark)
                    {
                        focusedmark[0] = num;
                        focusedmark[1] = data[num].IndexOfKey(time);
                    }
                    return mk;
                }
            }
            return null;
        }
        public Mark AddExMark(float time, float endtime, int num, bool selectMark = true)
        {
            return AddExMark(time, endtime, 400, 225, 0, num, 0, selectMark);
        }
        public Mark AddExMark(float time, float endtime, float x, float y, float rotation, int num, uint id, bool selectMark = true)
        {
            return AddExMark(time, endtime, x, y, rotation, num, id, null, selectMark);
        }
        public Mark AddExMark(float time, float endtime, float x, float y, float rotation, int num, uint id, KeyValuePair<string, string>[] parameters, bool selectMark = true)
        {
            var position = MathCompat.ClampSharpDX(new Vector2(x, y), Vector2.Zero, new Vector2(800, 450));
            rotation = NormalizeAngle(rotation);
            if (num >= 0 && num < 10)
            {
                if (!data[num].ContainsKey(time) && !Checklongmark(num, time))
                {
                    Mark mk = CreateExMark(position.X, position.Y, (ButtonType)num, time, endtime, rotation, id);
                    if (parameters != null)
                    {
                        foreach (var parameter in parameters)
                        {
                            mk[parameter.Key] = parameter.Value;
                        }
                    }
                    var command = new AddMarkCommand(data, mk);
                    commandManager.AddCommand(command);
                    if (selectMark)
                    {
                        focusedmark[0] = num;
                        focusedmark[1] = data[num].IndexOfKey(time);
                    }
                    return mk;
                }
            }
            return null;
        }
        public void Swap(ButtonType first, ButtonType second)
        {
            if (first == second) return;
            var command = new SwapLineCommand(data, first, second);
            commandManager.AddCommand(command);
        }
        /// <summary>
        /// マークを時間に合わせて更新します。
        /// </summary>
        /// <param name="time">今の時間です。</param>
        /// <param name="speedscale">マークの速さの倍率です。</param>
        /// <param name="triggerLead">マークの時間のどれだけ前から、通り過ぎた（音を鳴らす）とするか（秒）です。</param>
        /// <returns>ボタンごとの、音を鳴らすかどうかです。</returns>
        /// <remarks>
        /// 以前は毎フレームすべてのマークを更新していたので、マークの多い譜面ではフレームが遅くなり、音が遅れていた。
        /// 今は、更新が要るマーク（見えているマークと、長押しの途中のマーク）と、前のフレームの時間から見え始める時間までのマークだけを更新する。
        /// ほかのマークは見えないままで音も鳴らないので、更新しなくても結果は変わらない。
        /// 時間が戻ったときと、マーク・イベント・速さが変わったときは、すべてのマークを更新する。
        /// </remarks>
        public bool[] UpdateMark(float time, float speedscale, float triggerLead = Mark.DefaultTriggerLead)
        {
            bool[] ret = new bool[buttonnum];
            var em = GetEvents();
            var bp = speedscale * bpm;
            // マークが見え始めるのは、マークの時間の 2 * 130 / bp 秒（BPM 130 で 2 秒）前から（Mark.Update と同じ）
            var appearTime = 2 * Mark.defaultbpm / bp;
            var full = fullUpdateRequired || AlwaysFullUpdate || em != lastEvents || em.EventsVersion != lastEventsVersion ||
                bp != lastBp || !(time >= lastUpdateTime) || !(appearTime > 0 && appearTime < float.PositiveInfinity);
            // 最初のイベントより前のマークは、最初のイベントに従う（以前と同じ）
            var firstEvent = em.GetEvent(0) ?? new EventData();
            nextActiveGroups.Clear();
            UpdatedGroupCount = 0;
            if (full)
            {
                for (int i = 0; i < data2.Count; i++)
                {
                    UpdateGroup(i, em, firstEvent, time, bp, triggerLead, ret);
                }
            }
            else
            {
                // 前のフレームから今までに時間を過ぎたマークから、見え始めるマークまで。
                // 止まっている間があると、マークにとっての今の時間はその分だけ先に進む（GetCorrectTime）
                var keys = data2.Keys;
                var start = LowerBound(keys, lastUpdateTime - triggerLead - WindowMargin);
                var end = UpperBound(keys, time + em.TotalStopDuration + appearTime + WindowMargin);
                var index = 0;
                for (; index < activeGroups.Count && activeGroups[index] < start; index++)
                {
                    UpdateGroup(activeGroups[index], em, firstEvent, time, bp, triggerLead, ret);
                }
                for (int i = start; i < end; i++)
                {
                    UpdateGroup(i, em, firstEvent, time, bp, triggerLead, ret);
                }
                for (; index < activeGroups.Count; index++)
                {
                    if (activeGroups[index] >= end)
                    {
                        UpdateGroup(activeGroups[index], em, firstEvent, time, bp, triggerLead, ret);
                    }
                }
            }
            (activeGroups, nextActiveGroups) = (nextActiveGroups, activeGroups);
            fullUpdateRequired = false;
            lastUpdateTime = time;
            lastBp = bp;
            lastEvents = em;
            lastEventsVersion = em.EventsVersion;
            return ret;
        }

        // data2 の index 番目の、同じ時間のマークを更新します
        private void UpdateGroup(int index, EventManagerViewModel em, EventData firstEvent, float time, float bp, float triggerLead, bool[] ret)
        {
            UpdatedGroupCount++;
            var marks = data2.Values[index];
            var eventIndex = em.GetEventIndex(data2.Keys[index]);
            var ev = eventIndex >= 0 ? em.EventAt(eventIndex) : firstEvent;
            var active = false;
            for (int i = 0; i < marks.Count; i++)
            {
                var mk = marks[i];
                if (mk is ExMark exmk)
                {
                    ret[(int)mk.Type] |= exmk.ExUpdate(em.GetCorrectTime(time, mk.Time), bp,
                        ev.DisplayState, ev.NoteType, ev.SlideScale, em.ReleaseSound((int)mk.Type), marks.SameTimings, triggerLead) == 1;
                }
                else
                {
                    ret[(int)mk.Type] |= mk.Update(em.GetCorrectTime(time, mk.Time), bp,
                        ev.DisplayState, ev.NoteType, marks.SameTimings, triggerLead) == 1;
                }
                mk.GraphicUpdate();
                active |= mk.IsActive;
            }
            if (active)
            {
                nextActiveGroups.Add(index);
            }
        }

        /// <summary>
        /// マークを描きます。
        /// </summary>
        /// <remarks>
        /// 見えているマークがある時間（UpdateMark で更新が要るとした時間）と、範囲選択の中の時間だけを、時間の順に描く。
        /// ほかの時間のマークは見えていないので、以前もなにも描いていなかった。
        /// </remarks>
        public void DrawMark()
        {
            float minx = -1, maxx = -1;
            int areaStart = 0, areaEnd = 0;
            Array.Clear(areaRows);
            if (AreaSelectionEnabled && recstart.Y != -1 && recend.Y != -1)
            {
                var miny = Math.Min(recstart.Y, recend.Y);
                var maxy = Math.Max(recstart.Y, recend.Y);
                minx = Math.Min(recstart.X, recend.X);
                maxx = Math.Max(recstart.X, recend.X);
                var rows = GetVisibleRows();
                for (int i = miny; i < Math.Min(maxy + 1, rows.Length); i++)
                {
                    if (rows[i] >= 0 && rows[i] < areaRows.Length)
                    {
                        areaRows[rows[i]] = true;
                    }
                }
                areaStart = LowerBound(data2.Keys, minx);
                areaEnd = UpperBound(data2.Keys, maxx);
            }

            dataForColorDraw.Clear();
            var events = GetEvents();
            var last = events.GetEvent(0);
            int[] drawingOrder = last != null ? last.DrawingOrder : defaultDrawingOrder;
            if (AlwaysFullUpdate)
            {
                for (int i = 0; i < data2.Count; i++)
                {
                    DrawGroup(i);
                }
            }
            else
            {
                var index = 0;
                for (; index < activeGroups.Count && activeGroups[index] < areaStart; index++)
                {
                    DrawGroup(activeGroups[index]);
                }
                for (int i = areaStart; i < areaEnd; i++)
                {
                    DrawGroup(i);
                }
                for (; index < activeGroups.Count; index++)
                {
                    if (activeGroups[index] >= areaEnd)
                    {
                        DrawGroup(activeGroups[index]);
                    }
                }
            }
            foreach (Mark mk in dataForColorDraw)
            {
                if (mk is ExMark exmk)
                {
                    exmk.GageDraw();
                }
            }
            foreach (Mark mk in dataForColorDraw)
            {
                mk.ColorDraw();
            }

            void DrawGroup(int groupIndex)
            {
                var eventIndex = events.GetEventIndex(data2.Keys[groupIndex]);
                var current = eventIndex >= 0 ? events.EventAt(eventIndex) : null;
                if (last != current && current != null)
                {
                    drawingOrder = current.DrawingOrder;
                    last = current;
                }
                // 描く順番の大きい順に並べる（同じなら元の順。以前の OrderByDescending と同じ）
                var marks = data2.Values[groupIndex];
                var count = marks.Count;
                if (sortedMarks.Length < count)
                {
                    sortedMarks = new Mark[count];
                }
                for (int i = 0; i < count; i++)
                {
                    var mk = marks[i];
                    var order = drawingOrder[(int)mk.Type];
                    var j = i;
                    for (; j > 0 && drawingOrder[(int)sortedMarks[j - 1].Type] < order; j--)
                    {
                        sortedMarks[j] = sortedMarks[j - 1];
                    }
                    sortedMarks[j] = mk;
                }
                for (int i = 0; i < count; i++)
                {
                    var mk = sortedMarks[i];
                    sortedMarks[i] = null;
                    if (mk.Hidden)
                    {
                        if (areaRows[(int)mk.Type] && minx <= mk.Time && mk.Time <= maxx)
                        {
                            mk.DrawOnlyMark();
                        }
                    }
                    else
                    {
                        dataForColorDraw.Add(mk);
                        mk.Draw();
                    }
                }
            }
        }
        public Mark SelectedMark
        {
            get
            {
                Mark ret = null;
                if (focusedmark[0] >= 0 && focusedmark[0] < buttonnum)
                {
                    if (focusedmark[1] < 0 || focusedmark[1] >= data[focusedmark[0]].Count)
                    {
                        return ret;
                    }
                    if (data[focusedmark[0]].TryGetValue(data[focusedmark[0]].Keys[focusedmark[1]], out ret))
                    {
                        return ret;
                    }
                }
                return ret;
            }
        }
        public void MoveMark(Point pos, int mode, bool shiftKey, bool ctrlKey, bool altKey)
        {
            //0...pos
            //1...angle
            if (focusedmark[0] >= 0 && focusedmark[0] < 10)
            {
                if (data[focusedmark[0]].TryGetValue(data[focusedmark[0]].Keys[focusedmark[1]], out Mark mk))
                {
                    if (mode == 0)
                    {
                        if (pos.X <= 0) pos.X = 0;
                        if (pos.X >= 800) pos.X = 800;
                        if (pos.Y <= 0) pos.Y = 0;
                        if (pos.Y >= 450) pos.Y = 450;

                        if (commandManager.LastDoneCommand is not ChangeMarkPosOrAngleCommand command || command.Mark != mk || command.TType != ChangeMarkPosOrAngleCommand.TransType.Position)
                        {
                            command = new ChangeMarkPosOrAngleCommand(mk, ChangeMarkPosOrAngleCommand.TransType.Position, new Vector2(pos.X, pos.Y), 0);
                        }
                        else
                        {
                            command.Position = new Vector2(pos.X, pos.Y);
                        }
                        commandManager.AddCommand(command);
                    }
                    else if (mode == 1)
                    {
                        var rotation = GetNormalizedRotation(new Vector2(pos.X, pos.Y), mk.Position, shiftKey, ctrlKey, altKey);

                        if (commandManager.LastDoneCommand is not ChangeMarkPosOrAngleCommand command || command.Mark != mk || command.TType != ChangeMarkPosOrAngleCommand.TransType.Rotation)
                        {
                            command = new ChangeMarkPosOrAngleCommand(mk, ChangeMarkPosOrAngleCommand.TransType.Rotation, Vector2.Zero, rotation);
                        }
                        else
                        {
                            command.Rotation = rotation;
                        }
                        commandManager.AddCommand(command);
                    }
                }
            }
            else
            {
                var marks = GetAreaData();
                if (marks.Length > 0)
                {
                    var rotation = GetNormalizedRotation(new Vector2(pos.X, pos.Y), marks[0].Position, shiftKey, ctrlKey, altKey);
                    if (commandManager.LastDoneCommand is not ChangeMarksAngleCommand command || !CheckSameArray(command.Marks, marks))
                    {
                        command = new ChangeMarksAngleCommand(marks, rotation);
                    }
                    else
                    {
                        command.Angle = rotation;
                    }
                    commandManager.AddCommand(command);
                }
            }
        }

        private static bool CheckSameArray<T>(T[] array1, T[] array2) where T : class
        {
            if (array1.Length != array2.Length)
            {
                return false;
            }

            for (int i = 0; i < array1.Length; i++)
            {
                if (array1[i] != array2[i])
                {
                    return false;
                }
            }
            return true;
        }

        private static float GetNormalizedRotation(Vector2 pos1, Vector2 pos2, bool shiftKey, bool ctrlKey, bool altKey)
        {
            float rotation = 0;
            int restriction;
            if (shiftKey && ctrlKey && altKey)
            {
                restriction = PPDStaticSetting.Angles[7];
            }
            else if (shiftKey && ctrlKey)
            {
                restriction = PPDStaticSetting.Angles[4];
            }
            else if (shiftKey && altKey)
            {
                restriction = PPDStaticSetting.Angles[5];
            }
            else if (ctrlKey && altKey)
            {
                restriction = PPDStaticSetting.Angles[6];
            }
            else if (shiftKey)
            {
                restriction = PPDStaticSetting.Angles[1];
            }
            else if (ctrlKey)
            {
                restriction = PPDStaticSetting.Angles[2];
            }
            else if (altKey)
            {
                restriction = PPDStaticSetting.Angles[3];
            }
            else
            {
                restriction = PPDStaticSetting.Angles[0];
            }

            if (restriction == 0)
            {
                var length = (float)Math.Sqrt(Math.Pow(Math.Abs(pos1.X - pos2.X), 2) + Math.Pow(Math.Abs(pos1.Y - pos2.Y), 2));
                var d = (float)Math.Acos((pos1.X - pos2.X) / length);
                if (pos1.Y > pos2.Y)
                {
                    d = (float)(Math.PI * 2 - d);
                }
                rotation = d;
            }
            else
            {
                Vector2 vec = pos1 - pos2;
                var length = vec.Length();
                int anglebase;
                if (vec.X >= 0)
                {
                    if (vec.Y >= 0)
                    {
                        anglebase = 0;
                    }
                    else
                    {
                        anglebase = 270;
                    }
                }
                else
                {
                    if (vec.Y >= 0)
                    {
                        anglebase = 90;
                    }
                    else
                    {
                        anglebase = 180;
                    }
                }

                var poses = new List<Vector2>();
                int angleSplit = 90 / restriction;
                for (int i = 0; i <= angleSplit; i++)
                {
                    double angle = Math.PI * ((anglebase + 90 * ((double)i / angleSplit))) / 180;
                    poses.Add(new Vector2((float)(length * Math.Cos(angle)), (float)(length * Math.Sin(angle))));
                }
                int nearestindex = -1;
                float nearestlength = float.MaxValue;
                int index = 0;
                foreach (Vector2 vector in poses)
                {
                    Vector2 p = vector - pos1 + pos2;
                    length = p.Length();
                    if (length < nearestlength)
                    {
                        nearestlength = length;
                        nearestindex = index;
                    }
                    index++;
                }
                if (nearestindex >= 0)
                {
                    var d = (float)(Math.PI * ((anglebase + 90 * ((float)nearestindex / angleSplit))) / 180);
                    rotation = (float)(Math.PI * 2 - d);
                }
            }
            return rotation;
        }

        public void InterpolateAngle(bool clockwise)
        {
            var marks = GetAreaData();
            if (marks.Length < 2)
            {
                return;
            }

            float startAngle = marks[0].Rotation, endAngle = marks[^1].Rotation;
            float startTime = marks[0].Time, endTime = marks[^1].Time;
            if (startTime == endTime)
            {
                return;
            }
            if (clockwise)
            {
                endAngle -= (float)(Math.PI * 2);
            }
            StartGroupCommand();
            foreach (Mark mark in marks)
            {
                float angle = (startAngle * (endTime - mark.Time) + endAngle * (mark.Time - startTime)) / (endTime - startTime);
                angle = NormalizeAngle(angle);
                var command = new ChangeMarkPosOrAngleCommand(mark, ChangeMarkPosOrAngleCommand.TransType.Rotation, Vector2.Zero, angle);
                commandManager.AddCommand(command);
            }
            EndGroupCommand();
        }

        public void InterpolatePosition()
        {
            var marks = GetAreaData();
            if (marks.Length < 2)
            {
                return;
            }

            Vector2 startPosition = marks[0].Position, endPosition = marks[^1].Position;
            float startTime = marks[0].Time, endTime = marks[^1].Time;
            if (startTime == endTime)
            {
                return;
            }
            StartGroupCommand();
            foreach (Mark mark in marks)
            {
                var position = new Vector2((startPosition.X * (endTime - mark.Time) + endPosition.X * (mark.Time - startTime)) / (endTime - startTime),
                    (startPosition.Y * (endTime - mark.Time) + endPosition.Y * (mark.Time - startTime)) / (endTime - startTime));

                var command = new ChangeMarkPosOrAngleCommand(mark, ChangeMarkPosOrAngleCommand.TransType.Position, position, 0);
                commandManager.AddCommand(command);
            }
            EndGroupCommand();
        }

        private static float NormalizeAngle(float angle)
        {
            double div = angle / (Math.PI * 2);
            if (0 <= div && div <= 1)
            {

            }
            else
            {
                var temp = (int)Math.Floor(div);
                angle -= (float)(temp * Math.PI * 2);
            }
            return angle;
        }

        public Mark[] GetSortedData()
        {
            return Utility.GetSortedData<Mark>(data);
        }

        public MarkData[] GetSortedDataAsMarkData()
        {
            var mks = GetSortedData();
            MarkData[] ret = new MarkData[mks.Length];
            for (int i = 0; i < ret.Length; i++)
            {
                ret[i] = mks[i].Convert();
            }
            return ret;
        }

        public void MoveLine(int num, float dt)
        {
            if (commandManager.LastDoneCommand is not ShiftMarkLineTimeCommand command || command.Index != num)
            {
                command = new ShiftMarkLineTimeCommand(data, num, dt);
            }
            else
            {
                command.Dt += dt;
            }
            commandManager.AddCommand(command);
        }
        public bool SetData(Vector2[] positions, float[] angles, bool reverse, int mode, bool withangle)
        {
            if (mode == 0)
            {
                if (focusedmark[0] == -1) return false;
                var command = new SetDataFromSelectionCommand(data, positions, angles, reverse, withangle, data[focusedmark[0]].Values[focusedmark[1]]);
                commandManager.AddCommand(command);
            }
            else if (mode == 1)
            {
                var mks = GetAreaData();
                if (mks.Length == 0) return false;
                var command = new SetDataInSelectionCommand(mks, positions, angles, reverse, withangle);
                commandManager.AddCommand(command);
            }
            return true;
        }
        public bool GetSortedData(bool reverse, bool inAreaSelection, out Mark[] mks)
        {
            mks = null;
            //mode 0 is line 1 is area
            if (!inAreaSelection)
            {
                if (focusedmark[0] == -1)
                {
                    return false;
                }
                else
                {
                    if (!reverse)
                    {
                        int num = data[focusedmark[0]].Count - focusedmark[1];
                        mks = new Mark[num];
                        for (int i = 0; i < mks.Length; i++)
                        {
                            mks[i] = data[focusedmark[0]].Values[focusedmark[1] + i];
                        }
                        return true;
                    }
                    else
                    {
                        int num = focusedmark[1] + 1;
                        mks = new Mark[num];
                        for (int i = 0; i < mks.Length; i++)
                        {
                            mks[i] = data[focusedmark[0]].Values[focusedmark[1] - i];
                        }
                        return true;
                    }
                }

            }
            else
            {
                if (recstart.X == -1 || recstart.Y == -1)
                {
                    return false;
                }
                mks = GetAreaData();
                if (reverse)
                {
                    Array.Reverse(mks);
                }
                return true;
            }
        }
        public bool MoveMarkInSame(float time)
        {
            if (data[focusedmark[0]].ContainsKey(time))
            {
                return false;
            }
            if (data[focusedmark[0]].TryGetValue(data[focusedmark[0]].Keys[focusedmark[1]], out Mark mk))
            {
                MoveMarkInSame(mk, time);
                return true;
            }
            return false;
        }
        /// <summary>
        /// マークを同じ行の中で動かします。
        /// </summary>
        /// <returns>動かしたか、もともとその時間にあったときは true。ほかのマークがあって動かせなかったときは false。</returns>
        public bool MoveMarkInSame(Mark mk, float time)
        {
            if (mk.Time == time)
            {
                return true;
            }
            // マークの行で動かす（以前は選んでいる行を使っていて、選んでいないマークでは別の行を壊した）
            var row = data[(int)mk.Type];
            if (row.ContainsKey(time))
            {
                return false;
            }
            var selected = SelectedMark;
            var command = new ShiftMarkTimeCommand(data, (int)mk.Type, mk, time);
            commandManager.AddCommand(command);
            if (selected != null)
            {
                focusedmark[1] = data[focusedmark[0]].IndexOfValue(selected);
            }
            return true;
        }
        public bool CopyMarkInSame(float time)
        {
            Mark mk = SelectedMark;
            if (mk != null && !data[focusedmark[0]].ContainsKey(time))
            {
                if (mk is ExMark exmk)
                {
                    if (!Checklongmark(focusedmark[0], time))
                    {
                        var newexmk = CreateExMark(exmk.Position.X, exmk.Position.Y, (ButtonType)focusedmark[0], time, time + exmk.EndTime - exmk.Time, exmk.Rotation, GetCorrectID(mk));
                        newexmk.CopyParameters(exmk);
                        var command = new AddMarkCommand(data, newexmk);
                        commandManager.AddCommand(command);
                    }
                }
                else
                {
                    var newmk = CreateMark(mk.Position.X, mk.Position.Y, (ButtonType)focusedmark[0], time, mk.Rotation, GetCorrectID(mk));
                    newmk.CopyParameters(mk);
                    var command = new AddMarkCommand(data, newmk);
                    commandManager.AddCommand(command);
                    focusedmark[1] = data[focusedmark[0]].IndexOfKey(time);
                }
                return true;
            }
            return false;
        }
        public uint GetCorrectID(Mark mark)
        {
            // if id == 0 return 0
            // else getNextID
            if (mark.ID == 0)
            {
                return 0;
            }
            else
            {
                return NextID();
            }
        }
        public uint GetCorrectID(MarkData mark)
        {
            // if id == 0 return 0
            // else getNextID
            if (mark.ID == 0)
            {
                return 0;
            }
            else
            {
                return NextID();
            }
        }
        private bool Checklongmark(int num, float time)
        {
            foreach (Mark mk in data[num].Values)
            {
                if (mk is ExMark exmk && exmk.Time <= time && time <= exmk.EndTime)
                {
                    return true;
                }
            }
            return false;
        }
        public bool SelectMark(float time, int num, float dt)
        {
            bool ret = false;
            foreach (float f in data[num].Keys)
            {
                data[num].TryGetValue(f, out Mark mk);
                if (mk is ExMark exmk)
                {
                    if (f <= time && time <= f + exmk.EndTime - exmk.Time)
                    {
                        focusedmark[0] = num;
                        focusedmark[1] = data[num].IndexOfKey(f);
                        recstart.X = -1;
                        recstart.Y = -1;
                        ret = true;
                        break;
                    }
                }
                else
                {
                    if (f - dt <= time && time <= f + dt)
                    {
                        focusedmark[0] = num;
                        focusedmark[1] = data[num].IndexOfKey(f);
                        recstart.X = -1;
                        recstart.Y = -1;
                        ret = true;
                        break;
                    }
                }
            }
            return ret;
        }
        public bool ChangeMarkType(int num)
        {
            return ChangeMarkType(SelectedMark, num);
        }
        public bool ChangeMarkType(Mark mk, int num)
        {
            num = Utility.Clamp(num, 0, (int)ButtonType.L);
            if (mk != null)
            {
                if (!data[num].ContainsKey(mk.Time))
                {
                    var command = new ChangeMarkTypeCommand(data, mk, (ButtonType)num);
                    commandManager.AddCommand(command);
                    focusedmark[0] = num;
                    focusedmark[1] = data[num].IndexOfKey(mk.Time);
                    return true;
                }
            }
            return false;
        }
        public bool CopyMark(int num)
        {
            Mark mk = SelectedMark;
            if (SelectedMark != null)
            {
                if (!data[num].ContainsKey(mk.Time))
                {
                    if (mk is ExMark exmk)
                    {
                        var newexmk = CreateExMark(exmk.Position.X, exmk.Position.Y, (ButtonType)num, exmk.Time, exmk.EndTime, exmk.Rotation, GetCorrectID(mk));
                        newexmk.CopyParameters(exmk);
                        // ボタンを変えたコピーは自動配置のままではない
                        AutoPlacementFlag.Remove(newexmk);
                        var command = new AddMarkCommand(data, newexmk);
                        commandManager.AddCommand(command);
                        focusedmark[0] = num;
                        focusedmark[1] = data[num].IndexOfKey(newexmk.Time);
                    }
                    else
                    {
                        var newmk = CreateMark(mk.Position.X, mk.Position.Y, (ButtonType)num, mk.Time, mk.Rotation, GetCorrectID(mk));
                        newmk.CopyParameters(mk);
                        AutoPlacementFlag.Remove(newmk);
                        var command = new AddMarkCommand(data, newmk);
                        commandManager.AddCommand(command);
                        focusedmark[0] = num;
                        focusedmark[1] = data[num].IndexOfKey(newmk.Time);
                    }
                    return true;
                }
            }
            return false;
        }
        public bool DeleteSelectedMark()
        {
            if (focusedmark[0] >= 0 && focusedmark[0] < 10)
            {
                var command = new DeleteMarksCommand(data, [data[focusedmark[0]].Values[focusedmark[1]]]);
                commandManager.AddCommand(command);
                focusedmark[0] = -1;
                focusedmark[1] = -1;
                return true;
            }
            return false;
        }
        public bool DeleteSelectedMarks()
        {
            var mks = GetAreaData();
            if (mks.Length > 0)
            {
                var command = new DeleteMarksCommand(data, mks);
                commandManager.AddCommand(command);
                return true;
            }
            return false;
        }

        /// <summary>
        /// マーク（このレイヤーにあるもの）をまとめて消します。
        /// 選んでいるマークは並びの番号で持っているので、消したり足したりすると別のマークを指すことがある。そのため、選ぶのをやめる。
        /// </summary>
        public void DeleteMarks(Mark[] marks)
        {
            if (marks.Length == 0)
            {
                return;
            }
            focusedmark[0] = focusedmark[1] = -1;
            commandManager.AddCommand(new DeleteMarksCommand(data, marks));
        }
        public bool ShiftSelectedMark(int dn)
        {
            if (focusedmark[0] >= 0 && focusedmark[0] < 10)
            {
                if (dn > 0)
                {
                    if (focusedmark[1] < data[focusedmark[0]].Count - dn)
                    {
                        focusedmark[1] += dn;
                        return true;
                    }
                }
                else if (dn < 0)
                {
                    if (focusedmark[1] > -dn - 1)
                    {
                        focusedmark[1] += dn;
                        return true;
                    }
                }
            }
            return false;
        }
        public bool ShiftSelectedMarkInAll(int dn, ButtonType[] typeConverter)
        {
            if (focusedmark[0] < 0 || focusedmark[0] >= 10)
            {
                return false;
            }
            float time = data[focusedmark[0]].Keys[focusedmark[1]];
            var mark = data[focusedmark[0]][time];
            var list = data2[time];
            Mark next;
            if (dn > 0)
            {
                next = list.OrderBy(m => typeConverter[(int)m.Type]).FirstOrDefault(m => typeConverter[(int)m.Type] > typeConverter[(int)mark.Type]);
                if (next == null)
                {
                    // find from next time;
                    // （時間で探すと、見つからないときの 0 と 0 秒の時間が区別できないので、位置で探す）
                    var nextIndex = data2.IndexOfKey(time) + 1;
                    if (nextIndex < data2.Count)
                    {
                        list = data2.Values[nextIndex];
                        next = list.OrderBy(m => typeConverter[(int)m.Type]).First();
                    }
                }
            }
            else
            {
                next = list.OrderByDescending(m => typeConverter[(int)m.Type]).FirstOrDefault(m => typeConverter[(int)m.Type] < typeConverter[(int)mark.Type]);
                if (next == null)
                {
                    // find from next time;
                    var prevIndex = data2.IndexOfKey(time) - 1;
                    if (prevIndex >= 0)
                    {
                        list = data2.Values[prevIndex];
                        next = list.OrderByDescending(m => typeConverter[(int)m.Type]).First();
                    }
                }
            }
            if (next != null)
            {
                focusedmark[0] = (int)next.Type;
                focusedmark[1] = data[focusedmark[0]].IndexOfKey(next.Time);
                return true;
            }
            return false;
        }
        public bool CopyPreviousMarkAngle()
        {
            if (focusedmark[0] >= 0 && focusedmark[0] < 10 && focusedmark[1] > 0)
            {
                Mark beforemk = data[focusedmark[0]].Values[focusedmark[1] - 1];
                Mark mk = data[focusedmark[0]].Values[focusedmark[1]];
                if (commandManager.LastDoneCommand is not ChangeMarkPosOrAngleCommand command || command.TType != ChangeMarkPosOrAngleCommand.TransType.Rotation || command.Mark != mk)
                {
                    command = new ChangeMarkPosOrAngleCommand(mk, ChangeMarkPosOrAngleCommand.TransType.Rotation, Vector2.Zero, beforemk.Rotation);
                }
                else
                {
                    command.Rotation = beforemk.Rotation;
                }
                commandManager.AddCommand(command);
                return true;
            }
            return false;
        }
        public bool CopyPreviousMarkPosition()
        {
            if (focusedmark[0] >= 0 && focusedmark[0] < 10 && focusedmark[1] > 0)
            {
                Mark beforemk = data[focusedmark[0]].Values[focusedmark[1] - 1];
                Mark mk = data[focusedmark[0]].Values[focusedmark[1]];
                if (commandManager.LastDoneCommand is not ChangeMarkPosOrAngleCommand command || command.TType != ChangeMarkPosOrAngleCommand.TransType.Position || command.Mark != mk)
                {
                    command = new ChangeMarkPosOrAngleCommand(mk, ChangeMarkPosOrAngleCommand.TransType.Position, beforemk.Position, 0);
                }
                else
                {
                    command.Position = beforemk.Position;
                }
                commandManager.AddCommand(command);
                return true;
            }
            return false;
        }
        public bool FusionMarks()
        {
            if (recstart.X != -1 && recstart.Y != -1)
            {
                var mks = GetAreaData();
                if (mks.Length == 2 && mks[0].Type == mks[1].Type)
                {
                    //cast check
                    if (mks[0] is not ExMark && mks[1] is not ExMark)
                    {
                        var exmk = CreateExMark(mks[0].Position.X, mks[0].Position.Y, mks[0].Type, mks[0].Time, mks[1].Time, mks[0].Rotation, mks[0].ID);
                        exmk.CopyParameters(mks[0]);
                        // 長押しにしたので、自動配置の印は外す（元に戻すと元のマークに戻る）
                        AutoPlacementFlag.Remove(exmk);
                        var command = new FusionMarkCommand(data, mks[0], mks[1], exmk);
                        commandManager.AddCommand(command);
                        return true;
                    }
                }
            }
            return false;
        }
        public bool DeFusionExMark()
        {
            if (focusedmark[0] >= 0 && focusedmark[0] < 10)
            {
                Mark mk = data[focusedmark[0]].Values[focusedmark[1]];
                if (mk is ExMark exmk)
                {
                    var mk1 = CreateMark(exmk.Position.X, exmk.Position.Y, exmk.Type, exmk.Time, exmk.Rotation, exmk.ID);
                    mk1.CopyParameters(exmk);
                    AutoPlacementFlag.Remove(mk1);
                    var mk2 = CreateMark(exmk.Position.X, exmk.Position.Y, exmk.Type, exmk.EndTime, exmk.Rotation, 0);
                    var command = new DeFusionMarkCommand(data, mk1, mk2, exmk);
                    commandManager.AddCommand(command);
                    return true;
                }
            }
            return false;
        }
        public bool MoveMark(int dx, Direction dir)
        {
            Mark mk = SelectedMark;
            if (mk != null)
            {
                Vector2 newPos = Vector2.Zero;
                switch (dir)
                {
                    case Direction.Up:
                        newPos = new Vector2(mk.Position.X, (mk.Position.Y >= dx ? mk.Position.Y - dx : 0));
                        break;
                    case Direction.Left:
                        newPos = new Vector2((mk.Position.X >= dx ? mk.Position.X - dx : 0), mk.Position.Y);
                        break;
                    case Direction.Down:
                        newPos = new Vector2(mk.Position.X, (mk.Position.Y <= 450 - dx ? mk.Position.Y + dx : 450));
                        break;
                    case Direction.Right:
                        newPos = new Vector2((mk.Position.X <= 800 - dx ? mk.Position.X + dx : 800), mk.Position.Y);
                        break;
                }
                if (commandManager.LastDoneCommand is not ChangeMarkPosOrAngleCommand command || command.TType != ChangeMarkPosOrAngleCommand.TransType.Position || command.Mark != mk)
                {
                    command = new ChangeMarkPosOrAngleCommand(mk, ChangeMarkPosOrAngleCommand.TransType.Position, newPos, 0);
                }
                else
                {
                    command.Position = newPos;
                }
                commandManager.AddCommand(command);
                return true;
            }
            return false;
        }
        public bool MoveMark(Mark mark, Vector2 position)
        {
            if (mark != null)
            {
                position = MathCompat.ClampSharpDX(position, Vector2.Zero, new Vector2(800, 450));
                var command = new ChangeMarkPosOrAngleCommand(mark, ChangeMarkPosOrAngleCommand.TransType.Position, position, 0);
                commandManager.AddCommand(command);
                return true;
            }
            return false;
        }
        public bool MoveMarks(int dx, Direction dir)
        {
            if (recstart.X != -1 && recstart.Y != -1)
            {
                var mks = GetAreaData();
                commandManager.StartGroupCommand();
                for (int i = 0; i < mks.Length; i++)
                {
                    Mark mk = mks[i];
                    Vector2 newPos = Vector2.Zero;
                    switch (dir)
                    {
                        case Direction.Up:
                            newPos = new Vector2(mk.Position.X, (mk.Position.Y >= dx ? mk.Position.Y - dx : 0));
                            break;
                        case Direction.Left:
                            newPos = new Vector2((mk.Position.X >= dx ? mk.Position.X - dx : 0), mk.Position.Y);
                            break;
                        case Direction.Down:
                            newPos = new Vector2(mk.Position.X, (mk.Position.Y <= 450 - dx ? mk.Position.Y + dx : 450));
                            break;
                        case Direction.Right:
                            newPos = new Vector2((mk.Position.X <= 800 - dx ? mk.Position.X + dx : 800), mk.Position.Y);
                            break;
                    }
                    var command = new ChangeMarkPosOrAngleCommand(mk, ChangeMarkPosOrAngleCommand.TransType.Position, newPos, 0);
                    commandManager.AddCommand(command);
                }
                commandManager.EndGroupCommand();
                return true;
            }
            return false;
        }
        public bool RotateMark(Mark mark, float rotation)
        {
            if (mark != null)
            {
                rotation = NormalizeAngle(rotation);
                var command = new ChangeMarkPosOrAngleCommand(mark, ChangeMarkPosOrAngleCommand.TransType.Rotation, Vector2.Zero, rotation);
                commandManager.AddCommand(command);
                return true;
            }
            return false;
        }

        public void AssignID()
        {
            Mark[] marks;
            if (SelectedMark != null)
            {
                marks = [SelectedMark];
            }
            else
            {
                marks = GetAreaData();
            }

            if (marks == null || marks.Length == 0)
            {
                return;
            }

            commandManager.StartGroupCommand();
            foreach (Mark mk in marks)
            {
                AssignID(mk);
            }
            commandManager.EndGroupCommand();
        }

        public void AssignID(Mark mk)
        {
            var command = new AssignIDCommand(mk, NextID());
            commandManager.AddCommand(command);
        }

        /// <summary>
        /// マークの ID を決まった値にします（0 で ID をなくす。パラメーターは変えない）。
        /// </summary>
        public void SetID(Mark mk, uint id)
        {
            if (mk.ID != id)
            {
                commandManager.AddCommand(new AssignIDCommand(mk, id));
            }
        }

        public void UnassignID(Func<bool> removeParameterCallback)
        {
            Mark[] marks = null;
            if (SelectedMark != null)
            {
                marks = [SelectedMark];
            }
            else
            {
                marks = GetAreaData();
            }

            if (marks == null || marks.Length == 0)
            {
                return;
            }

            // 自動配置の印は見せていないので、印だけのときは聞かずに外す（ID がないと保存できない）
            var containsHasPatametersMark = marks.Any(m => AutoPlacementFlag.Visible(m.Parameters).Any());
            bool removeParameters = false;
            if (containsHasPatametersMark)
            {
                if (!removeParameterCallback())
                {
                    return;
                }

                removeParameters = true;
            }

            commandManager.StartGroupCommand();
            foreach (var mark in marks)
            {
                foreach (var parameter in mark.Parameters)
                {
                    if (removeParameters || AutoPlacementFlag.IsHidden(parameter.Key))
                    {
                        var command = new RemoveParameterCommand(mark, parameter.Key);
                        commandManager.AddCommand(command);
                    }
                }
            }
            foreach (Mark mk in marks)
            {
                var command = new AssignIDCommand(mk, 0);
                commandManager.AddCommand(command);
            }
            commandManager.EndGroupCommand();
        }

        public void DeleteMark(Mark mk)
        {
            // check selection
            Mark mark = null;
            if (focusedmark[0] >= 0 && focusedmark[0] < 10)
            {
                if (!data[focusedmark[0]].TryGetValue(data[focusedmark[0]].Keys[focusedmark[1]], out mark))
                {
                    mark = null;
                }
            }

            if (mark != null && mark == mk)
            {
                focusedmark[0] = focusedmark[1] = -1;
            }
            var command = new DeleteMarksCommand(data, [mk]);
            commandManager.AddCommand(command);
        }

        public void RemoveMark(Mark mark)
        {
            var found = data[(int)mark.Type].Select(p => p.Value).FirstOrDefault(m => m == mark);
            if (found != null)
            {
                var command = new DeleteMarksCommand(data, [mark]);
                commandManager.AddCommand(command);
            }
        }

        public void UnassignID(Mark mk)
        {
            foreach (var parameter in mk.Parameters)
            {
                var command = new RemoveParameterCommand(mk, parameter.Key);
                commandManager.AddCommand(command);
            }
            var unassignCommand = new AssignIDCommand(mk, 0);
            commandManager.AddCommand(unassignCommand);
        }

        public void ApplyTrans(Vector2[] poses, Vector2[] dirs, bool applyRotation)
        {
            var mks = GetAreaData();
            if (mks.Length > 0)
            {
                if (commandManager.LastDoneCommand is not ApplyTransCommand command || !command.CheckSameData(mks, applyRotation))
                {
                    command = new ApplyTransCommand(mks, poses, dirs, applyRotation);
                }
                else
                {
                    command.Poses = poses;
                    command.Dirs = dirs;
                }
                commandManager.AddCommand(command);
            }
        }

        public void DeleteData(int index)
        {
            var command = new DeleteDataCommand(data, index);
            commandManager.AddCommand(command);
        }

        /// <summary>
        /// 複数のマークを、それぞれ同じ行の中で動かします。動かす先にほかのマークがあるマークは動かしません。
        /// </summary>
        /// <param name="times">マークと、動かす先の [時間] か [時間, 終わりの時間]（ホールド）。</param>
        /// <returns>動かしたマークの数。</returns>
        public int ForceToNearBar(Dictionary<Mark, float[]> times)
        {
            var command = new ForceToNearBarCommand(data, times);
            if (command.Count == 0)
            {
                return 0;
            }
            commandManager.AddCommand(command);
            return command.Count;
        }

        public void ChangeParameter(string key, string value)
        {
            if (focusedmark[0] >= 0 && focusedmark[0] < 10)
            {
                if (data[focusedmark[0]].TryGetValue(data[focusedmark[0]].Keys[focusedmark[1]], out Mark mk))
                {
                    ChangeParameter(mk, key, value);
                }
            }
            else
            {
                var marks = GetAreaData();
                if (marks.Length > 0)
                {
                    foreach (var mk in marks)
                    {
                        ChangeParameter(mk, key, value);
                    }
                }
            }
        }

        public void ChangeParameter(Mark mk, string key, string value)
        {
            key ??= "";
            value ??= "";

            if (mk.ID == 0)
            {
                var assignCommand = new AssignIDCommand(mk, NextID());
                commandManager.AddCommand(assignCommand);
            }
            var command = new ChangeParameterCommand(mk, key, value);
            commandManager.AddCommand(command);
        }

        public void RemoveParameter(string key)
        {

            if (focusedmark[0] >= 0 && focusedmark[0] < 10)
            {
                if (data[focusedmark[0]].TryGetValue(data[focusedmark[0]].Keys[focusedmark[1]], out Mark mk))
                {
                    RemoveParameter(mk, key);
                }
            }
            else
            {
                var marks = GetAreaData();
                if (marks.Length > 0)
                {
                    foreach (var mk in marks)
                    {
                        RemoveParameter(mk, key);
                    }
                }
            }
        }

        public void RemoveParameter(Mark mk, string key)
        {
            var command = new RemoveParameterCommand(mk, key);
            commandManager.AddCommand(command);
        }

        public void ClearHistory()
        {
            commandManager.ClearAll();
        }

        public void StartGroupCommand()
        {
            commandManager.StartGroupCommand();
        }

        /// <summary>
        /// 名前を付けてグループを始めます。グループの途中では入れ子になります。
        /// </summary>
        public void StartGroupCommand(string label)
        {
            commandManager.StartGroupCommand(label);
        }

        public void EndGroupCommand()
        {
            commandManager.EndGroupCommand();
        }

        /// <summary>
        /// いちばん外側のグループを終えて、履歴に積んだグループを返します（ないときは null）。
        /// </summary>
        internal Command EndGroupCommandAndGet()
        {
            return commandManager.EndGroupCommand();
        }

        /// <summary>
        /// 途中のグループを取り消して捨てます。マークの変更は元に戻り、元に戻す履歴には何も残りません。
        /// </summary>
        public void RollbackGroupCommand()
        {
            var commandType = commandManager.RollbackGroupCommand();
            if ((commandType & CommandType.Time) == CommandType.Time)
            {
                // グループの中では描くためのデータを作り直していないが、念のため今のマークから作り直す
                ChangeDrawData();
            }
        }

        /// <summary>
        /// グループの途中かです。
        /// </summary>
        public bool IsGrouping
        {
            get
            {
                return commandManager.IsGrouping;
            }
        }

        /// <summary>
        /// 元に戻す履歴のいちばん上のコマンドです（グループの途中では、グループの中の最後のコマンド）。
        /// </summary>
        internal Command LastDoneCommand
        {
            get
            {
                return commandManager.LastDoneCommand;
            }
        }

        /// <summary>
        /// 元に戻せる回数です。
        /// </summary>
        public int UndoCount
        {
            get
            {
                return commandManager.DoneCommandNumber;
            }
        }

        /// <summary>
        /// やり直せる回数です。
        /// </summary>
        public int RedoCount
        {
            get
            {
                return commandManager.UndoneCommandNumber;
            }
        }

        /// <summary>
        /// やり直す履歴のいちばん上のコマンドです（ないときは null）。
        /// </summary>
        internal Command LastUndoneCommand
        {
            get
            {
                return commandManager.UndoneCommand.Count == 0 ? null : commandManager.UndoneCommand.Peek();
            }
        }

        private static Mark CreateMark(float x, float y, ButtonType type, float time, float angle, uint id)
        {
            return new Mark(Utility.Device, Utility.ResourceManager, PPDEditorSkin.Skin, type, x, y, time, angle, id);
        }
        private static ExMark CreateExMark(float x, float y, ButtonType type, float time, float endtime, float angle, uint id)
        {
            return new ExMark(Utility.Device, Utility.ResourceManager, PPDEditorSkin.Skin, type, x, y, time, endtime, angle, Utility.CirclePoints, id);
        }
    }
}
