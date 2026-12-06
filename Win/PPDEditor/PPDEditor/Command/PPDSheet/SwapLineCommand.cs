using PPDFramework;
using System.Collections.Generic;

namespace PPDEditor.Command.PPDSheet
{
    class SwapLineCommand(SortedList<float, Mark>[] data, ButtonType first, ButtonType second) : Command
    {
        private readonly SortedList<float, Mark>[] data = data;
        private readonly ButtonType first = first;
        private readonly ButtonType second = second;
        // ボタンが変わるので、入れ替えたマークの自動配置の印を外す
        private readonly AutoPlacementFlag.Removal flags = new();

        public override void Execute()
        {
            var swap = new SortedList<float, Mark>(data[(int)first].Count);
            foreach (Mark mk in this.data[(int)first].Values)
            {
                mk.Type = second;
                flags.Remove(mk);
                swap.Add(mk.Time, mk);
            }
            this.data[(int)first].Clear();
            foreach (Mark mk in this.data[(int)second].Values)
            {
                mk.Type = first;
                flags.Remove(mk);
                this.data[(int)first].Add(mk.Time, mk);
            }
            this.data[(int)second].Clear();
            foreach (Mark mk in swap.Values)
            {
                this.data[(int)second].Add(mk.Time, mk);
            }
        }

        public override void Undo()
        {
            var swap = new SortedList<float, Mark>(data[(int)first].Count);
            foreach (Mark mk in this.data[(int)first].Values)
            {
                mk.Type = second;
                swap.Add(mk.Time, mk);
            }
            this.data[(int)first].Clear();
            foreach (Mark mk in this.data[(int)second].Values)
            {
                mk.Type = first;
                this.data[(int)first].Add(mk.Time, mk);
            }
            this.data[(int)second].Clear();
            foreach (Mark mk in swap.Values)
            {
                this.data[(int)second].Add(mk.Time, mk);
            }
            flags.Restore();
        }

        public override CommandType CommandType
        {
            get { return CommandType.Time; }
        }
    }
}
