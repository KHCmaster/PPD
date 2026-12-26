using FlowScriptEngine;

namespace FlowScriptEngineBasic.FlowSourceObjects.ArrayList
{
    [FlowScriptEngine.NodeVersion(2, typeof(ClearFlowSourceObject.V2))]
    [ToolTipText("ArrayList_Clear_Summary")]
    public partial class ClearFlowSourceObject : ArrayListFlowSourceObjectBase
    {
        public override string Name
        {
            get { return "ArrayList.Clear"; }
        }

        public override void In(FlowEventArgs e)
        {
            SetArrayList();
            ArrayList?.Clear();
        }

        internal sealed class V2 : ClearFlowSourceObject
        {
            public override void In(FlowEventArgs e)
            {
                SetArrayList();
                if (ArrayList != null)
                {
                    ArrayList.Clear();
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
