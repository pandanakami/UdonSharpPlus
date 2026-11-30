using System;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// AssetImportWorker（Unity がプレビュー・検索の索引などのために起動する別プロセス）の中では、UdonSharp Plus の書き換えをしない（#259）。
    /// worker の中の U# のコンパイルは、U# のライブラリを見つけられずにエラーで終わり、結果も使われないので、書き換えは本体と CPU を取り合うだけ
    /// </summary>
    public class ImportWorkerTests
    {
        private const string Source =
            "using UdonSharp;\n" +
            "public interface IWkShape { int Area(); }\n" +
            "public class WkSquare : UdonSharpBehaviour, IWkShape { public int Area() { return 4; } }\n";

        private bool? _incremental;
        private bool _dump;
        private Action<string> _output;
        private Func<Notices.Rule, bool> _notice;

        [SetUp]
        public void SetUp()
        {
            _incremental = IncrementalLowering.EnabledOverride;
            _dump = InterfaceLowering.DumpEnabled;
            _output = Notices.Output;
            _notice = UdonSharpPlusSettings.NoticeOverride;
            IncrementalLowering.EnabledOverride = false;
            InterfaceLowering.DumpEnabled = false;
            Notices.Output = _ => { };
            UdonSharpPlusSettings.NoticeOverride = _ => false;
        }

        [TearDown]
        public void TearDown()
        {
            ImportWorker.Override = null;
            IncrementalLowering.EnabledOverride = _incremental;
            InterfaceLowering.DumpEnabled = _dump;
            Notices.Output = _output;
            UdonSharpPlusSettings.NoticeOverride = _notice;
        }

        /// <summary>書き換えの入口（LoadSyntaxTreesAndCreateModules の Postfix）を呼び、書き換えたあとのソースを返す</summary>
        private static string LowerThroughThePatch()
        {
            Array bindings = Array.CreateInstance(UdonSharpInternals.ModuleBinding, 1);
            object binding = Activator.CreateInstance(UdonSharpInternals.ModuleBinding);
            UdonSharpInternals.BindingTree.SetValue(binding, CSharpSyntaxTree.ParseText(Source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp9)));
            UdonSharpInternals.BindingSourceText.SetValue(binding, Source);
            UdonSharpInternals.BindingFilePath.SetValue(binding, "Assets/UdonSharpPlusTests/WkSquare.cs");
            bindings.SetValue(binding, 0);
            MethodInfo postfix = typeof(UdonSharpInterfacePatch).GetMethod("Postfix", BindingFlags.NonPublic | BindingFlags.Static);
            lock (InterfaceLowering.ProcessLock)
                postfix.Invoke(null, new object[] { null, bindings });
            return ((SyntaxTree)UdonSharpInternals.BindingTree.GetValue(bindings.GetValue(0))).ToString();
        }

        [Test]
        public void AnAssetImportWorkerDoesNotLower()
        {
            ImportWorker.Override = true;
            Assert.That(LowerThroughThePatch(), Is.EqualTo(Source), "worker の中では、ソースをそのまま U# に渡す");
        }

        /// <summary>上のテストが、書き換える形を使っていることの裏付け（本体では、インタフェースを書き換える）</summary>
        [Test]
        public void TheMainEditorLowers()
        {
            ImportWorker.Override = false;
            Assert.That(LowerThroughThePatch(), Is.Not.EqualTo(Source));
        }
    }
}
