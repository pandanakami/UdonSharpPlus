using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// コルーチン・async を使わない UdonSharpBehaviour でも、Coroutine・IEnumerator・CancellationToken・CancellationTokenSource の型を
    /// 書き換える（#285）。書き換えないと、Udon にない型のまま UASM に残り、U# の組み立てが TypeResolverException で止まっていた
    /// （テスト用のコンパイラーも、本物と同じく UASM を組み立てる）
    /// </summary>
    public class UnusedHandleTypeTests
    {
        public static readonly object[] Cases =
        {
            new TestCaseData("using UdonSharp; using UnityEngine;\npublic class SUser : UdonSharpBehaviour { public Coroutine Running; private void Start() { Debug.Log(Running == null); } }").SetName("CoroutineField"),
            new TestCaseData("using System; using UdonSharp; using UnityEngine;\npublic class SUser : UdonSharpBehaviour { [VRC.Udon.Serialization.OdinSerializer.OdinSerialize] /* UdonSharp auto-upgrade: serialization */ public Action<int> OnValue; [VRC.Udon.Serialization.OdinSerializer.OdinSerialize] /* UdonSharp auto-upgrade: serialization */ public Coroutine Running; private void Start() { Debug.Log(OnValue == null); Debug.Log(Running == null); } }").SetName("CoroutineFieldUpgradedWithOdinSerialize"),
            new TestCaseData("using System.Collections; using UdonSharp; using UnityEngine;\npublic class SUser : UdonSharpBehaviour { private void Start() { IEnumerator e = null; Debug.Log(e == null); } }").SetName("EnumeratorLocal"),
            new TestCaseData("using UdonSharp; using UnityEngine;\npublic class SUser : UdonSharpBehaviour { public void Keep(Coroutine c) { Debug.Log(c == null); } }").SetName("CoroutineParameter"),
            new TestCaseData("using UdonSharp; using UnityEngine;\npublic class Holder { public Coroutine C; }\npublic class SUser : UdonSharpBehaviour { private void Start() { var h = new Holder(); Debug.Log(h.C == null); } }").SetName("CoroutineInPlainClass"),
            new TestCaseData("using System.Threading; using UdonSharp; using UnityEngine;\npublic class SUser : UdonSharpBehaviour { private CancellationTokenSource _cts; private void Start() { Debug.Log(_cts == null); } }").SetName("TokenSourceField"),
            new TestCaseData("using System.Threading; using UdonSharp; using UnityEngine;\npublic class SUser : UdonSharpBehaviour { private CancellationTokenSource _cts = new CancellationTokenSource(); private void Start() { _cts.Cancel(); Debug.Log(_cts.Token.IsCancellationRequested); } }").SetName("TokenSourceUse"),
            new TestCaseData("using System.Threading; using UdonSharp; using UnityEngine;\npublic class SUser : UdonSharpBehaviour { private CancellationToken _t; private void Start() { Debug.Log(_t.IsCancellationRequested); } }").SetName("TokenField"),
        };

        [TestCaseSource(nameof(Cases))]
        public void Compiles(string source)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("SUser.cs", source));
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
            Assert.That(r["SUser"].Uasm, Does.Not.Contain("UnityEngineCoroutine").And.Not.Contain("SystemCollectionsIEnumerator").And.Not.Contain("SystemThreadingCancellation"));
        }

        /// <summary>public の Coroutine の配列は、コルーチンを使わなくても、C#（Unity）と同じく null で始まる（coroutines.md）</summary>
        [Test]
        public void PublicCoroutineArrayStartsAsNull()
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("SUser.cs",
                "using UdonSharp; using UnityEngine;\npublic class SUser : UdonSharpBehaviour { public Coroutine[] Runs; private void Start() { Debug.Log(Runs == null); } }"));
            Assert.That(r.HasErrors, Is.False, string.Join("\n", r.Diagnostics));
            Assert.That(r["SUser"].HeapDefaults.ContainsKey("Runs"), Is.False, "空の配列の初期値がない（null で始まる）");
            Assert.That(r["SUser"].FieldValues["Runs"], Is.EqualTo("null"));
        }
    }
}
