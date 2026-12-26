using FlowScriptEngine;
using System.Collections.Generic;
using System.Linq;

namespace FlowScriptEngineBasic.FlowSourceObjects.Enumerable
{
    [FlowScriptEngine.NodeVersion(2, typeof(SingleOrDefaultWithPredicateFlowSourceObject.V2))]
    [ToolTipText("Enumerable_SingleOrDefaultWithPredicate_Summary")]
    public partial class SingleOrDefaultWithPredicateFlowSourceObject : FlowSourceObjectBase
    {
        [ToolTipText("Enumerable_SingleOrDefaultWithPredicate_Predicate")]
        public event FlowEventHandler Predicate;

        public override string Name
        {
            get { return "Enumerable.SingleOrDefault"; }
        }

        [ToolTipText("Enumerable_SingleOrDefault_Enumerable")]
        public IEnumerable<object> Enumerable
        {
            private get;
            set;
        }

        [ToolTipText("Enumerable_SingleOrDefault_Default")]
        public object Default
        {
            private get;
            set;
        }

        [ToolTipText("Enumerable_SingleOrDefault_Single")]
        public virtual object Single
        {
            get
            {
                SetValue(nameof(Enumerable));
                SetValue(nameof(Default));
                if (Enumerable == null)
                {
                    return null;
                }
                try
                {
                    return Enumerable.SingleOrDefault(Matches);
                }
                catch
                {
                    return Default;
                }
            }
        }

        private bool Matches(object obj)
        {
            Value = obj;
            FireEvent(Predicate, true);
            ProcessChildEvent();
            SetValue(nameof(Result));
            return Result;
        }

        [ToolTipText("Enumerable_SingleOrDefaultWithPredicate_Value")]
        public object Value
        {
            get;
            private set;
        }

        [ToolTipText("Enumerable_SingleOrDefaultWithPredicate_Result")]
        public bool Result
        {
            private get;
            set;
        }

        internal sealed class V2 : SingleOrDefaultWithPredicateFlowSourceObject
        {
            public override object Single
            {
                get
                {
                    SetValue(nameof(Enumerable));
                    SetValue(nameof(Default));
                    if (Enumerable == null)
                    {
                        return Default;
                    }
                    try
                    {
                        return Enumerable.Single(Matches);
                    }
                    catch
                    {
                        return Default;
                    }
                }
            }
        }
    }
}
