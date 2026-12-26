using FlowScriptEngine;
using System;

namespace FlowScriptEnginePPDEditor.FlowSourceObjects
{
    [ToolTipText("TemplateIsType_Summary")]
    public abstract class TemplateIsTypeFlowSourceObject<T> : FlowSourceObjectBase
    {
        [ToolTipText("TemplateIsType_Target")]
        public object Target
        {
            private get;
            set;
        }

        protected bool IsInstance()
        {
            SetValue(nameof(Target));
            return Target is T;
        }

        [ToolTipText("TemplateIsType_Value")]
        public virtual bool Value
        {
            get
            {
                SetValue(nameof(Target));
                if (Target == null)
                {
                    return false;
                }
                Type type = typeof(T);
                var targetType = Target.GetType();
                return targetType.IsSubclassOf(type) || targetType == type;
            }
        }
    }
}
