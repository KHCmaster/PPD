using FlowScriptEngine;

namespace FlowScriptEngineBasic.FlowSourceObjects.Hashtable
{
    [FlowScriptEngine.NodeVersion(2, typeof(ContainsValueFlowSourceObject.V2))]
    [ToolTipText("Hashtable_ContainsValue_Summary")]
    public partial class ContainsValueFlowSourceObject : HashtableFlowSourceBase
    {
        public override string Name
        {
            get { return "Hashtable.ContainsValue"; }
        }

        [ToolTipText("Hashtable_ContainsValue_Value")]
        public object Value
        {
            private get;
            set;
        }

        [ToolTipText("Hashtable_ContainsValue_Contains")]
        public bool Contains
        {
            get;
            private set;
        }

        public override void In(FlowEventArgs e)
        {
            SetHashtable();
            if (Hashtable != null)
            {
                SetValue(nameof(Value));
                Value = Hashtable.ContainsValue(Value);
                OnSuccess();
            }
            else
            {
                OnFailed();
            }
        }

        internal sealed class V2 : ContainsValueFlowSourceObject
        {
            public override void In(FlowEventArgs e)
            {
                SetHashtable();
                if (Hashtable != null)
                {
                    SetValue(nameof(Value));
                    // 元は結果を Value に入れていて、Contains がいつも false だった
                    Contains = Hashtable.ContainsValue(Value);
                    OnSuccess();
                }
                else
                {
                    OnFailed();
                }
            }
        }
    }
}
