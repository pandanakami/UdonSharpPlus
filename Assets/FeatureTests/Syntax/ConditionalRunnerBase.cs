using System.Diagnostics;
using UdonSharp;

namespace FeatureTests.Syntax
{
    // #307：ConditionalRunner の基底。[Conditional] の virtual メソッドを派生で override し、override の呼び出しも元のメソッドの [Conditional] で消えるのを見る
    public abstract class ConditionalRunnerBase : UdonSharpBehaviour
    {
        protected int _virtualBody;

        [Conditional("UNITY_EDITOR")] protected virtual void EditorVirtual(int v) { _virtualBody += 100; }
    }
}
