using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// コンパイルの種類・シンボルごとの網羅（#273）。同じソースを、エディタでのコンパイル（UNITY_EDITOR・COMPILER_UDONSHARP）と
    /// アップロード用のビルド（COMPILER_UDONSHARP だけ。U# は UNITY_EDITOR で始まるシンボルを外す）の両方で書き換え・コンパイルし、どちらも通ることを確かめる。
    /// メソッドの中・閉じ括弧の前・ラムダの中などの #if は、Cases~/Preprocessor のゴールデン（#91・#96）で確かめている
    /// </summary>
    public class CompileVariantTests
    {
        public static readonly string[] Editor = UdonSharpTestCompiler.EditorDefines;
        public static readonly string[] UploadBuild = { "COMPILER_UDONSHARP" };

        private static readonly Dictionary<string, TestSource[]> Cases = new Dictionary<string, TestSource[]>
        {
            // #if UNITY_EDITOR で囲んだエディタ用クラス（CustomEditor・PropertyDrawer・EditorWindow と MenuItem）だけのファイル。中で U# でも使うインタフェース・普通のクラスを使う（#249 の手順のファイル）
            ["EditorClassesInTheirOwnFile"] = new[]
            {
                new TestSource("PlusEditorProbe.cs", @"#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(Transform))]
public class PlusEditorProbe : Editor
{
    public event System.Action OnChanged;

    public override void OnInspectorGUI()
    {
        base.OnInspectorGUI();
        System.Func<int, int> f = x => x + 1;
        OnChanged?.Invoke();
        var l = new List<int> { 1, 2 };
        var t = (a: 1, b: 2); t.a = 3;
        IDShape s = new DSquare(); Debug.Log(f(1) + l.Where(x => x > 0).Count() + t.a + s.Area());
    }
}

[CustomPropertyDrawer(typeof(RangeAttribute))]
public class PlusDrawerProbe : PropertyDrawer { }

public class PlusWindowProbe : EditorWindow
{
    [MenuItem(""Tools/PlusWindowProbe"")] static void Open() { GetWindow<PlusWindowProbe>(); }
    void OnGUI() { System.Action a = () => { }; a(); }
}
#endif
"),
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
public interface IDShape { int Area(); }
public class DSquare : IDShape { public int Area() { return 4; } }
public class DUser : UdonSharpBehaviour { private void Start() { IDShape s = new DSquare(); Debug.Log(s.Area()); } }
"),
            },
            // UdonSharpBehaviour と同じファイルの、#if UNITY_EDITOR で囲んだ CustomEditor
            ["EditorClassInTheSameFile"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif
public interface IDShape { int Area(); }
public class DSquare : IDShape { public int Area() { return 4; } }
public class DUser : UdonSharpBehaviour { public int n; private void Start() { IDShape s = new DSquare(); Debug.Log(s.Area() + n); } }
#if UNITY_EDITOR
[CustomEditor(typeof(DUser))]
public class DUserEditor : Editor
{
    public override void OnInspectorGUI() { var u = (DUser)target; System.Func<int, int> f = x => x; IDShape s = new DSquare(); var t = (1, 2); EditorGUILayout.LabelField((f(u.n) + s.Area() + t.Item1).ToString()); }
}
#endif
"),
            },
            // 同じく #if !COMPILER_UDONSHARP && UNITY_EDITOR で囲む（U# のよくある書き方）
            ["EditorClassInTheSameFileHiddenFromUdonSharp"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
#if !COMPILER_UDONSHARP && UNITY_EDITOR
using UnityEditor;
#endif
public class DUser : UdonSharpBehaviour { public int n; private void Start() { Debug.Log(n); } }
#if !COMPILER_UDONSHARP && UNITY_EDITOR
[CustomEditor(typeof(DUser))]
public class DUserEditor : Editor
{
    public override void OnInspectorGUI() { var u = (DUser)target; System.Func<int, int> f = x => x; EditorGUILayout.LabelField(f(u.n).ToString()); }
}
#endif
"),
            },
            // UdonSharpBehaviour のフィールド・メソッドを #if UNITY_EDITOR で囲み、中でタプル・インタフェース・ラムダを使う
            ["BehaviourMembersOnlyInTheEditor"] = new[]
            {
                new TestSource("DUser.cs", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public interface IDShape { int Area(); }
public class DSquare : IDShape { public int Area() { return 4; } }
public class DUser : UdonSharpBehaviour
{
    private List<int> _l = new List<int>();
#if UNITY_EDITOR
    private (int, int) _editorPair = (1, 2);
    private IDShape _editorShape;
    private int EditorOnly() { _editorShape = new DSquare(); System.Func<int, int> f = x => x * 2; return f(_editorShape.Area()) + _editorPair.Item1; }
#endif
    private void Start()
    {
        _l.Add(1);
#if UNITY_EDITOR
        Debug.Log(EditorOnly());
#else
        Debug.Log(_l.Count);
#endif
    }
}
"),
            },
            // 普通のクラスの基底の一覧（インタフェース）を #if UNITY_EDITOR で囲む
            ["PlainClassImplementsAnInterfaceOnlyInTheEditor"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
public interface IDShape { int Area(); }
public class DSquare
#if UNITY_EDITOR
    : IDShape
#endif
{
    public int Area() { return 4; }
}
public class DCircle : IDShape { public int Area() { return 3; } }
public class DUser : UdonSharpBehaviour
{
    private void Start()
    {
        IDShape c = new DCircle();
        var s = new DSquare();
#if UNITY_EDITOR
        IDShape e = s; Debug.Log(e.Area());
#endif
        Debug.Log(c.Area() + s.Area());
    }
}
"),
            },
            // 普通のクラス・ジェネリッククラスの宣言ごと #if UNITY_EDITOR で囲む
            ["PlainAndGenericClassesOnlyInTheEditor"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
#if UNITY_EDITOR
public class DEditorHelper { public int Get() { return new DBox<int>(2).Val; } }
public class DBox<T> { public T Val; public DBox(T v) { Val = v; } }
#endif
public class DUser : UdonSharpBehaviour
{
    private void Start()
    {
#if UNITY_EDITOR
        Debug.Log(new DEditorHelper().Get());
#endif
        Debug.Log(1);
    }
}
"),
            },
            // タプル・デリゲート・匿名型を最初に使う場所が #if UNITY_EDITOR の中（生成するクラスの置き場所）
            ["GeneratedClassesFirstUsedInsideIf"] = new[]
            {
                new TestSource("DA.cs", @"using UdonSharp; using UnityEngine;
public class DA : UdonSharpBehaviour
{
    private void Start()
    {
#if UNITY_EDITOR
        var t = (1, ""a""); System.Func<int, int> f = x => x + 1; var a = new { X = 1 };
        Debug.Log(t.Item2 + f(1) + a.X);
#endif
        Debug.Log(0);
    }
}
"),
                new TestSource("DB.cs", @"using UdonSharp; using UnityEngine;
public class DB : UdonSharpBehaviour
{
    private void Start() { var t = (2, ""b""); System.Func<int, int> f = x => x * 2; var a = new { X = 2 }; Debug.Log(t.Item2 + f(2) + a.X); }
}
"),
            },
            // Scripting Define Symbols の独自のシンボル
            ["CustomDefineSymbol"] = new[]
            {
                new TestSource("DUser.cs", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class DUser : UdonSharpBehaviour
{
    private List<int> _l = new List<int>();
    private void Start()
    {
#if MY_FEATURE
        var t = (1, 2); _l.Add(t.Item1);
#else
        _l.Add(5);
#endif
        Debug.Log(_l.Count);
    }
}
"),
            },
            // #if !COMPILER_UDONSHARP の中の、U# では未対応の書き方（event・static フィールド・インデクサー・struct）
            ["NotCompilerUdonSharpHidesUnsupportedCode"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
public class DUser : UdonSharpBehaviour
{
#if !COMPILER_UDONSHARP
    public event System.Action OnX;
    public static int Counter;
    public int this[int i] => i;
    private struct Inner { public int A; }
#endif
    private void Start()
    {
#if COMPILER_UDONSHARP
        Debug.Log(1);
#else
        OnX?.Invoke(); Counter++; Debug.Log(this[0] + new Inner().A);
#endif
    }
}
"),
            },
            // ファイルの頭の #define・#undef
            ["DefineAndUndefInTheFile"] = new[]
            {
                new TestSource("DUser.cs", @"#define LOCAL_FEATURE
#undef UNITY_EDITOR
using UdonSharp; using UnityEngine;
public class DUser : UdonSharpBehaviour
{
    private void Start()
    {
#if LOCAL_FEATURE && !UNITY_EDITOR
        var t = (1, 2); Debug.Log(t.Item1);
#else
        this.DoesNotExist();
#endif
    }
}
"),
            },
            // partial の UdonSharpBehaviour の別のファイルの部分の中の #if・#else
            ["PartialBehaviourPartOnlyInTheEditor"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
public partial class DUser : UdonSharpBehaviour { private void Start() { Debug.Log(Extra()); } }
"),
                new TestSource("DUserPart.cs", @"using UdonSharp; using UnityEngine;
public partial class DUser
{
#if UNITY_EDITOR
    private int Extra() { var t = (3, 4); return t.Item1; }
#else
    private int Extra() { return 0; }
#endif
}
"),
            },
            // MonoBehaviour・ScriptableObject の #if UNITY_EDITOR の中のメンバー（ContextMenu・OnValidate・event）
            ["MonoBehaviourAndScriptableObjectEditorMembers"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif
public class DMono : MonoBehaviour
{
#if UNITY_EDITOR
    [ContextMenu(""Do"")] void Do() { System.Func<int, int> f = x => x; Undo.RecordObject(this, ""x""); Debug.Log(f(1)); }
    void OnValidate() { var t = (1, 2); t.Item1 = 3; }
#endif
}
public class DSo : ScriptableObject
{
#if UNITY_EDITOR
    public event System.Action Changed;
    void OnValidate() { Changed?.Invoke(); }
#endif
}
public class DUser : UdonSharpBehaviour { private void Start() { Debug.Log(1); } }
"),
            },
            // [Conditional("UNITY_EDITOR")] と、属性を囲む #if
            ["ConditionalAttributeAndIfAroundAttributes"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
public class DUser : UdonSharpBehaviour
{
#if UNITY_EDITOR
    [Header(""editor"")]
#endif
    public int n;
    [System.Diagnostics.Conditional(""UNITY_EDITOR"")] private void Log(string s) { Debug.Log(s); }
    private void Start() { Log(""x""); Debug.Log(n); }
}
"),
            },
            // UdonSharpBehaviour の基底の一覧の途中のインタフェースを #if で囲み、別のインタフェースが続く
            ["BehaviourImplementsAnInterfaceOnlyInTheEditor"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
public interface IDShape { int Area(); }
public interface IDName { string Name(); }
public class DUser : UdonSharpBehaviour
#if UNITY_EDITOR
    , IDShape
#endif
    , IDName
{
    public int Area() { return 1; }
    public string Name() { return ""u""; }
    private void Start()
    {
        IDName n = this;
#if UNITY_EDITOR
        IDShape s = this; Debug.Log(s.Area());
#endif
        Debug.Log(n.Name());
    }
}
"),
            },
            // 普通のクラスの 2 つ目のインタフェースだけ #if で囲む
            ["PlainClassWithTwoInterfacesOneOnlyInTheEditor"] = new[]
            {
                new TestSource("DUser.cs", @"using UdonSharp; using UnityEngine;
public interface IDShape { int Area(); }
public interface IDName { string Name(); }
public class DSquare : IDName
#if UNITY_EDITOR
    , IDShape
#endif
{
    public int Area() { return 4; }
    public string Name() { return ""sq""; }
}
public class DUser : UdonSharpBehaviour
{
    private void Start()
    {
        IDName n = new DSquare();
#if UNITY_EDITOR
        IDShape s = new DSquare(); Debug.Log(s.Area());
#endif
        Debug.Log(n.Name());
    }
}
"),
            },
        };

        private static void AssertCompiles(string[] defines, TestSource[] sources)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(defines, sources);
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join(", ", defines) + "\n" + string.Join("\n", r.Diagnostics));
        }

        public static IEnumerable<TestCaseData> Variants()
        {
            foreach (string name in Cases.Keys)
            {
                yield return new TestCaseData(name, "Editor").SetName(name + "_Editor");
                yield return new TestCaseData(name, "UploadBuild").SetName(name + "_UploadBuild");
            }
            // 独自のシンボルを足したとき
            yield return new TestCaseData("CustomDefineSymbol", "Editor+MY_FEATURE").SetName("CustomDefineSymbol_EditorWithTheSymbol");
            yield return new TestCaseData("CustomDefineSymbol", "UploadBuild+MY_FEATURE").SetName("CustomDefineSymbol_UploadBuildWithTheSymbol");
        }

        [TestCaseSource(nameof(Variants))]
        public void CompilesInTheEditorAndInTheUploadBuild(string name, string variant)
        {
            string[] defines = variant.StartsWith("Editor") ? Editor : UploadBuild;
            int plus = variant.IndexOf('+');
            if (plus >= 0)
                defines = defines.Concat(new[] { variant.Substring(plus + 1) }).ToArray();
            AssertCompiles(defines, Cases[name]);
        }

        /// <summary>ソースを返す（ほかのテストから使う）</summary>
        internal static TestSource[] Sources(string name) => Cases[name];
    }
}
