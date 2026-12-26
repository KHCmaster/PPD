using FlowScriptEngine;

namespace FlowScriptEngineBasic.FlowSourceObjects.ContextScope
{
    [FlowScriptEngine.NodeVersion(2, typeof(InvokeEventFlowSourceObject.V2))]
    [ToolTipText("ContextScope_InvokeEvent_Summary")]
    public partial class InvokeEventFlowSourceObject : FlowSourceObjectBase
    {
        public override string Name
        {
            get { return "ContextScope.InvokeEvent"; }
        }

        [ToolTipText("ContextScope_InvokeEvent_EventName")]
        public string EventName
        {
            private get;
            set;
        }

        [ToolTipText("ContextScope_InvokeEvent_Arg")]
        public object Arg
        {
            private get;
            set;
        }

        [ToolTipText("ContextScope_InvokeEvent_In")]
        public virtual void In(FlowEventArgs e)
        {
            SetValue(nameof(EventName));
            SetValue(nameof(Arg));
            ContextScope.InvokeLegacyEvent(EventName, Arg);
        }

        internal sealed class V2 : InvokeEventFlowSourceObject
        {
            public override void In(FlowEventArgs e)
            {
                SetValue(nameof(EventName));
                SetValue(nameof(Arg));
                ContextScope.InvokeEvent(EventName, Arg);
            }
        }
    }
}
