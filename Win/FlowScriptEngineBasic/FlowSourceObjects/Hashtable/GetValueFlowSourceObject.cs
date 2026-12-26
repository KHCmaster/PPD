namespace FlowScriptEngineBasic.FlowSourceObjects.Hashtable
{
    [FlowScriptEngine.NodeVersion(2, typeof(GetValueFlowSourceObject.V2))]
    [ToolTipText("Hashtable_GetValue_Summary")]
    public partial class GetValueFlowSourceObject : HashtableFlowSourceBase
    {
        public override string Name
        {
            get { return "Hashtable.GetValue"; }
        }

        [ToolTipText("Hashtable_GetValue_Key")]
        public object Key
        {
            private get;
            set;
        }

        [ToolTipText("Hashtable_GetValue_Value")]
        public virtual object Value
        {
            get
            {
                SetHashtable();
                if (Hashtable != null)
                {
                    SetValue(nameof(Key));
                    return Hashtable[Key];
                }
                return null;
            }
        }

        internal sealed class V2 : GetValueFlowSourceObject
        {
            public override object Value
            {
                get
                {
                    SetHashtable();
                    if (Hashtable != null)
                    {
                        SetValue(nameof(Key));
                        // ない鍵は null にする（以前は値を読んだときにエラーになっていた）
                        return Key != null && Hashtable.TryGetValue(Key, out var value) ? value : null;
                    }
                    return null;
                }
            }

            public override void In(FlowScriptEngine.FlowEventArgs e)
            {
                SetHashtable();
                if (Hashtable != null)
                {
                    SetValue(nameof(Key));
                    if (Key != null && Hashtable.ContainsKey(Key))
                    {
                        OnSuccess();
                        return;
                    }
                }
                OnFailed();
            }
        }
    }
}
