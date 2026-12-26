using FlowScriptEngine;

namespace FlowScriptEngineBasic.FlowSourceObjects.ArrayList
{
    [FlowScriptEngine.NodeVersion(2, typeof(ReverseFlowSourceObject.V2))]
    [ToolTipText("ArrayList_Reverse_Summary")]
    public partial class ReverseFlowSourceObject : ArrayListFlowSourceObjectBase
    {
        public override string Name
        {
            get { return "ArrayList.Reverse"; }
        }

        public override void In(FlowEventArgs e)
        {
            SetArrayList();
            ArrayList?.Reverse();
        }

        internal sealed class V2 : ReverseFlowSourceObject
        {
            public override void In(FlowEventArgs e)
            {
                SetArrayList();
                if (ArrayList != null)
                {
                    ArrayList.Reverse();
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
