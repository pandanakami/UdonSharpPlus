using System.Linq;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// [Serializable] の普通のクラス（とその配列）の型の、UdonSharpBehaviour の public のフィールド（#286）。
    /// C# の側では Unity がシリアライズするので Inspector に出て編集できるが、Udon の側は object[] で、Inspector の値は使われないので、エラーにする。
    /// [NonSerialized]・[HideInInspector]・private のフィールドと、[Serializable] でないクラスは通る。public の List・Dictionary は、型によらずこれまでの別のエラー
    /// </summary>
    public class SerializablePlainClassFieldTests
    {
        private const string Head = @"using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
[Serializable] public class TData { public int V = 1; }
[Serializable] public class TBox<T> { public T V; }
public class TPlain { public int V = 1; }
public class TUser : UdonSharpBehaviour
{
";

        private const string Tail = @"
    private void Start()
    {
        Debug.Log(1);
    }
}
";

        private static CompileResult Compile(string field) => UdonSharpTestCompiler.Compile(new TestSource("TUser.cs", Head + "    " + field + Tail));

        [TestCase("public TData _d = new TData();", "'_d' : [Serializable] の普通のクラス TData の型の public フィールドは")]
        [TestCase("public TData _d;", "'_d' : [Serializable] の普通のクラス TData")]
        [TestCase("public TData[] _d = new TData[] { new TData() };", "'_d' : [Serializable] の普通のクラス TData")]
        [TestCase("public List<TData> _d = new List<TData>();", "'_d' : List / Dictionary 型のフィールドはシリアライズ・同期できません")]
        [TestCase("public Dictionary<string, TData> _d = new Dictionary<string, TData>();", "'_d' : List / Dictionary 型のフィールドはシリアライズ・同期できません")]
        [TestCase("public TBox<int> _d = new TBox<int>();", "'_d' : [Serializable] の普通のクラス TBox")]
        [TestCase("public TData _d, _e;", "'_d, _e' : [Serializable] の普通のクラス TData")]
        [TestCase("[UnityEngine.Serialization.FormerlySerializedAs(\"x\")] public TData _d;", "'_d' : [Serializable] の普通のクラス TData")]
        [TestCase("[Tooltip(\"t\")] public TData _d;", "'_d' : [Serializable] の普通のクラス TData")]
        public void IsAnError(string field, string message)
        {
            CompileResult r = Compile(field);
            var errors = r.Diagnostics.Where(d => d.StartsWith("Error")).ToList();
            Assert.That(errors.Count, Is.EqualTo(1), string.Join("\n", r.Diagnostics));
            Assert.That(errors[0], Does.Contain(message));
            Assert.That(errors[0], Does.Contain(message.Contains("[Serializable]") ? "TUser.cs(10,5)" : "TUser.cs(10,"), "フィールドの宣言を指す");
        }

        [TestCase("[NonSerialized] public TData _d = new TData();")]
        [TestCase("[System.NonSerialized] public TData[] _d;")]
        [TestCase("[HideInInspector] public TData _d = new TData();")]
        [TestCase("private TData _d = new TData();")]
        [TestCase("internal TData _d = new TData();")]
        [TestCase("protected TData _d = new TData();")]
        [TestCase("public TPlain _d = new TPlain();")]
        [TestCase("public TPlain[] _d;")]
        [TestCase("private List<TData> _d = new List<TData>();")]
        public void Compiles(string field)
        {
            CompileResult r = Compile(field);
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }

        /// <summary>[SerializeField] は、[Serializable] かどうかによらず、普通のクラスの型ではこれまでどおりのエラー</summary>
        [Test]
        public void SerializeFieldKeepsItsError()
        {
            CompileResult r = Compile("[SerializeField] private TData _d;");
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")).ToList(), Has.Exactly(1).Contains("[SerializeField] / [UdonSynced] は付けられません"));
        }
    }
}
