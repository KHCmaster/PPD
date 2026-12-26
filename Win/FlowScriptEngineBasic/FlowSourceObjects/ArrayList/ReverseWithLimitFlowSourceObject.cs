using FlowScriptEngine;

namespace FlowScriptEngineBasic.FlowSourceObjects.ArrayList
{
    [FlowScriptEngine.NodeVersion(2, typeof(ReverseWithLimitFlowSourceObject.V2))]
    [ToolTipText("ArrayList_Reverse_Summary")]
    public partial class ReverseWithLimitFlowSourceObject : ArrayListFlowSourceObjectBase
    {
        public override string Name
        {
            get { return "ArrayList.Reverse"; }
        }

        [ToolTipText("ArrayList_Reverse_StartIndex")]
        public int StartIndex
        {
            private get;
            set;
        }

        [ToolTipText("ArrayList_Reverse_Count")]
        public int Count
        {
            private get;
            set;
        }

        public override void In(FlowEventArgs e)
        {
            SetArrayList();
            SetValue(nameof(StartIndex));
            SetValue(nameof(Count));
            ArrayList?.Reverse(StartIndex, Count);
        }

        internal sealed class V2 : ReverseWithLimitFlowSourceObject
        {
            public override void In(FlowEventArgs e)
            {
                SetArrayList();
                SetValue(nameof(StartIndex));
                SetValue(nameof(Count));
                if (ArrayList != null)
                {
                    ArrayList.Reverse(StartIndex, Count);
                    OnSuccess();
                }
                else
                {
                    // 以前は Success も Failed も出さなかったので、後につないだ処理が動かなかった
                    OnFailed();
                }
            }
        }
    }
}
