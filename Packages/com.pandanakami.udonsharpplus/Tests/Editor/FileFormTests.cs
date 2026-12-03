using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// ファイルの形ごとの網羅（#276）。書き換えは行で位置を対応させ、行数を変えない（SourceMap）ので、改行コード（CRLF・LF・CR・混在・
    /// 最後の改行なし）・全角とサロゲートペア（絵文字）・タブ・とても長い行・空のファイル・宣言だけのファイル・#region・日本語と空白のパス・
    /// 別のフォルダーの同じファイル名・U+2028 などの改行（ブロックコメント・逐語的文字列の中）で、通ること・Udon のプログラムとデバッグ情報が
    /// 改行コードで変わらないこと・U# のエラーが元の行に出ることを確かめる。
    /// ケースの &lt;LS&gt;・&lt;PS&gt;・&lt;NEL&gt; は U+2028・U+2029・U+0085 に、/*ERR*/ はエラーになる式の前の印。
    /// BOM は U# が File.ReadAllText で読むときに外すので、ここでは扱わない
    /// </summary>
    public class FileFormTests
    {
        private static readonly string[] Modes = { "lf", "crlf", "cr", "mixed", "nofinal" };
        private static readonly string[] ErrorModes = { "lf", "crlf", "cr", "mixed" };

        private static string Apply(string source, string mode)
        {
            string s = source.Replace("\r\n", "\n").Replace("<LS>", "\u2028").Replace("<PS>", "\u2029").Replace("<NEL>", "\u0085");
            switch (mode)
            {
                case "crlf": return s.Replace("\n", "\r\n");
                case "cr": return s.Replace("\n", "\r");
                case "mixed":
                {
                    string[] lines = s.Split('\n');
                    var b = new StringBuilder();
                    for (int i = 0; i < lines.Length; i++)
                        b.Append(lines[i]).Append(i == lines.Length - 1 ? "" : i % 2 == 0 ? "\r\n" : "\n");
                    return b.ToString();
                }
                case "nofinal": return s.TrimEnd('\n');
                default: return s;
            }
        }

        /// <summary>「--- パス」の行で区切った、複数のファイルのケース</summary>
        private static TestSource[] Files(string spec, string mode) =>
            ("\n" + spec.Replace("\r\n", "\n")).Split(new[] { "\n--- " }, System.StringSplitOptions.RemoveEmptyEntries)
                .Select(part =>
                {
                    int nl = part.IndexOf('\n');
                    return nl < 0 ? new TestSource(part.Trim(), "") : new TestSource(part.Substring(0, nl).Trim(), Apply(part.Substring(nl + 1), mode));
                })
                .ToArray();

        private static readonly (string Key, string Spec)[] Bases =
        {
            ("B1_ManyLoweringsWithJapaneseAndEmoji", @"--- FUser.cs
using System.Collections.Generic;
using System.Linq;
using UdonSharp;
using UnityEngine;

// 日本語のコメント 😀 と全角の　空白
public interface IShape { int Area(); }
public class Square : IShape { public int S = 2; public int Area() { return S * S; } }
public class Box<T> { public T V; public Box(T v) { V = v; } public T Get() { return V; } }
public delegate int Calc(int x);

public class FUser : UdonSharpBehaviour
{
	private List<int> _list = new List<int>
	{
		1,
		2,
		3,
	};
	private Dictionary<string, int> _dict = new Dictionary<string, int>();

	private (int a, string b) Pair() { return (1, ""あ😀""); }

	private void Start()
	{
		IShape s = new Square(); // 全角　コメント
		var box = new Box<string>(""値😀𠮷"");
		Calc c = x => x + 1;
		var t = Pair();
		foreach (var v in _list) Debug.Log($""値は{v}、😀{t.b}"");
		_dict[""キー😀""] = 3;
		int sum = _list
			.Where(x => x > 1)
			.Select(x => x * 2)
			.Sum();
		var anon = new { 名前 = ""テスト😀"", 数 = 1 };
		switch (box.Get())
		{
			case ""値😀𠮷"": Debug.Log(""一致""); break;
			default: break;
		}
		Debug.Log(s.Area() + c(sum) + anon.数 + t.a + _dict[""キー😀""]);
	}
}
"),
            ("B2_JapaneseIdentifiers", @"--- FUser.cs
using UdonSharp;
using UnityEngine;

public interface I図形 { int 面積(); }
public class 正方形 : I図形 { public int 辺 = 2; public int 面積() { return 辺 * 辺; } }

public class FUser : UdonSharpBehaviour
{
	private string 名前 = ""𠮷田"";
	private void Start()
	{
		I図形 図 = new 正方形();
		Debug.Log(図.面積() + 名前);
	}
}
"),
            ("B3_VeryLongLineWithManyStatementsAndTypesOnOneLine", @"--- FUser.cs
using System.Collections.Generic; using UdonSharp; using UnityEngine; public interface IA { int F(); } public class PA : IA { public int F() { return 1; } } public class PB : IA { public int F() { return 2; } } public class FUser : UdonSharpBehaviour { private List<int> _l = new List<int> { 1, 2, 3 }; private void Start() { IA a = new PA(); IA b = new PB(); int s = 0; foreach (var v in _l) s += v; var t = (x: 1, y: ""あ""); Debug.Log(a.F() + b.F() + s + t.x + t.y + ""😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀""); } }
"),
            ("B4_EmptyFileAndCommentOnlyFileAndDeclarationsOnlyFiles", @"--- FUser.cs
using UdonSharp;
using UnityEngine;
public class FUser : UdonSharpBehaviour
{
	private void Start() { IOnly s = new OnlyImpl(); Debug.Log(s.Get() + (int)OnlyEnum.B + new OnlyDelegate(x => x)(1)); }
}
public class OnlyImpl : IOnly { public int Get() { return 1; } }
--- Empty.cs
--- CommentOnly.cs
// コメントだけ 😀
/* ブロック
   コメント */
--- UsingOnly.cs
using System;
using UnityEngine;
--- IOnly.cs
public interface IOnly { int Get(); }
--- OnlyEnum.cs
public enum OnlyEnum { A, B }
--- OnlyDelegate.cs
public delegate int OnlyDelegate(int x);
--- WhitespaceOnly.cs


"),
            ("B5_RegionAndPragmaAndLineDirectives", @"--- FUser.cs
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
#region 型
public interface IShape { int Area(); }
public class Square : IShape { public int Area() { return 4; } }
#endregion
public class FUser : UdonSharpBehaviour
{
#pragma warning disable CS0414
	private int _unused = 1;
#pragma warning restore CS0414
	private List<int> _l = new List<int>();
	private void Start()
	{
		#region 中
		IShape s = new Square();
		foreach (var v in _l) Debug.Log(v);
		#endregion
		Debug.Log(s.Area());
	}
}
"),
            ("B6_PathsWithJapaneseAndSpacesAndSameFileNameInTwoFolders", @"--- Assets/日本 語/FUser.cs
using UdonSharp;
using UnityEngine;
public class FUser : UdonSharpBehaviour
{
	private void Start() { A.IShape a = new A.Square(); B.IShape b = new B.Square(); Debug.Log(a.Area() + b.Area() + new A.Helper().Get() + new B.Helper().Get()); }
}
--- Assets/A/Shapes.cs
namespace A { public interface IShape { int Area(); } public class Square : IShape { public int Area() { return 1; } } public class Helper { public int Get() { var t = (1, 2); return t.Item1; } } }
--- Assets/B/Shapes.cs
namespace B { public interface IShape { int Area(); } public class Square : IShape { public int Area() { return 2; } } public class Helper { public int Get() { var t = (3, 4); return t.Item2; } } }
"),
            ("B7_UnicodeLineSeparatorsInComments", @"--- FUser.cs
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public interface IShape { int Area(); }
public class Square : IShape { public int Area() { return 4; } }
/* 行区切り<LS>ここから次の行 段落区切り<PS>ここも NEL<NEL>終わり */
public class FUser : UdonSharpBehaviour
{
	private List<int> _l = new List<int> { 1, /* <LS> */ 2 };
	private string _v = @""a<LS>b<PS>c<NEL>d"";
	private void Start()
	{
		IShape s = new Square();
		foreach (var v in _l) Debug.Log(v);
		Debug.Log(s.Area());
	}
}
"),
        };

        private static readonly (string Key, string Spec)[] Errors =
        {
            ("E1_ErrorInACopiedPlainClassMethodAfterTabsFullwidthAndEmoji", @"--- FUser.cs
using UdonSharp;
using UnityEngine;
public class Helper
{
	public int Get()
	{
		string s = ""日本語😀𠮷"";	int x = /*ERR*/System.IO.Path.GetTempPath().Length;
		return x + s.Length;
	}
}
public class FUser : UdonSharpBehaviour
{
	private void Start() { Debug.Log(new Helper().Get()); }
}
"),
            ("E2_ErrorInABehaviourAfterMultiLineInitializerAndLinq", @"--- FUser.cs
using System.Collections.Generic;
using System.Linq;
using UdonSharp;
using UnityEngine;
public class FUser : UdonSharpBehaviour
{
	private List<int> _list = new List<int>
	{
		1,
		2,
	};
	private void Start()
	{
		int sum = _list
			.Where(x => x > 1)
			.Select(x => x * 2)
			.Sum();
		foreach (var v in _list) Debug.Log(v);
		Debug.Log(""😀全角"" + sum + /*ERR*/System.IO.Path.GetTempPath().Length);
	}
}
"),
            ("E3_ErrorInAGenericClassMethod", @"--- FUser.cs
using UdonSharp;
using UnityEngine;
public class Box<T>
{
	public T V;
	public Box(T v) { V = v; }
	public T Get() { string 名 = ""😀""; Debug.Log(名 + /*ERR*/System.IO.Path.GetTempPath().Length); return V; }
}
public class FUser : UdonSharpBehaviour
{
	private void Start() { Debug.Log(new Box<int>(1).Get()); }
}
"),
            ("E4_ErrorInAnInterfaceImplementer", @"--- FUser.cs
using UdonSharp;
using UnityEngine;
public interface IShape { int Area(); }
public class Square : IShape
{
	public int Area()
	{
		var t = (a: 1, b: ""😀"");	return t.a + /*ERR*/System.IO.Path.GetTempPath().Length;
	}
}
public class FUser : UdonSharpBehaviour
{
	private void Start() { IShape s = new Square(); Debug.Log(s.Area()); }
}
"),
            ("E5_ErrorInALambdaInAPlainClass", @"--- FUser.cs
using UdonSharp;
using UnityEngine;
public delegate int Calc(int x);
public class Helper
{
	public int Get()
	{
		Calc c = x =>
			x + /*ERR*/System.IO.Path.GetTempPath().Length;
		return c(1);
	}
}
public class FUser : UdonSharpBehaviour
{
	private void Start() { Debug.Log(new Helper().Get()); }
}
"),
            ("E6_ErrorAfterUnicodeLineSeparatorsInComments", @"--- FUser.cs
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class Helper
{
	/* 行区切り<LS>次の行<PS>次の行<NEL>次の行 */
	public int Get() { var l = new List<string> { ""a"", /* <LS> */ @""b<LS>c"" }; return l.Count + /*ERR*/System.IO.Path.GetTempPath().Length; }
}
public class FUser : UdonSharpBehaviour
{
	private List<int> _l = new List<int> { 1, /* <LS> */ 2 };
	private void Start() { Debug.Log(new Helper().Get() + _l.Count); }
}
"),
            ("E7_ErrorFarRightOnALongLineWithEmoji", @"--- FUser.cs
using UdonSharp; using UnityEngine; public interface IA { int F(); } public class PA : IA { public int F() { string e = ""😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀""; return e.Length + /*ERR*/System.IO.Path.GetTempPath().Length; } } public class FUser : UdonSharpBehaviour { private void Start() { IA a = new PA(); Debug.Log(a.F()); } }
"),
            ("E8_UdonsharpErrorInACopiedPlainClassMethod", @"--- FUser.cs
using UdonSharp;
using UnityEngine;
public class Helper
{
	public int Get()
	{
		int x = 1;	/*ERR*/try { x = 2; } catch { x = 3; }
		return x;
	}
}
public class FUser : UdonSharpBehaviour
{
	private void Start() { Debug.Log(new Helper().Get()); }
}
"),
            ("E9_ErrorAfterALoweredSwitchInABehaviour", @"--- FUser.cs
using UdonSharp;
using UnityEngine;
public class FUser : UdonSharpBehaviour
{
	private string _s = ""あ"";
	private void Start()
	{
		switch (_s)
		{
			case ""あ😀"": Debug.Log(1); break;
			default: break;
		}
		Debug.Log(/*ERR*/System.IO.Path.GetTempPath().Length);
	}
}
"),
            ("E10_ErrorInABehaviourInAJapanesePath", @"--- Assets/日本 語/FUser.cs
using UdonSharp;
using UnityEngine;
public class FUser : UdonSharpBehaviour
{
	private void Start() { var t = (1, ""全角""); Debug.Log(t.Item2 + /*ERR*/System.IO.Path.GetTempPath().Length); }
}
"),
            ("E11_ErrorAfterAMultiLineInitializerHoldingLineSeparatorsInAVerbatimString", @"--- FUser.cs
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
public class FUser : UdonSharpBehaviour
{
	private List<string> _l = new List<string>
	{
		@""a<LS>b"",
		/* <PS> */ ""c"",
	};
	private void Start()
	{
		foreach (var v in _l) Debug.Log(v + /*ERR*/System.IO.Path.GetTempPath().Length);
	}
}
"),
            ("E12_UdonsharpErrorInACopiedMethodOfAGenericClassInACrowdedLine", @"--- FUser.cs
using UdonSharp;
using UnityEngine;
public class Box<T> { public T V; public Box(T v) { V = v; } public T Get() { int x = 0;	/*ERR*/try { x = 1; } catch { } Debug.Log(""😀"" + x); return V; } }
public class FUser : UdonSharpBehaviour { private void Start() { Debug.Log(new Box<int>(1).Get()); } }
"),
        };

        public static IEnumerable<TestCaseData> CompileCases =>
            from b in Bases from m in Modes select new TestCaseData(b.Spec, m).SetName($"{b.Key}_{m}");

        public static IEnumerable<TestCaseData> BaseCases => Bases.Select(b => new TestCaseData(b.Spec).SetName(b.Key));

        public static IEnumerable<TestCaseData> ErrorCases =>
            from e in Errors from m in ErrorModes select new TestCaseData(e.Spec, m).SetName($"{e.Key}_{m}");

        [TestCaseSource(nameof(CompileCases))]
        public void Compiles(string spec, string mode)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(Files(spec, mode));
            Assert.That(r.Diagnostics.Where(d => d.StartsWith("Error")), Is.Empty, string.Join("\n", r.Diagnostics));
        }

        /// <summary>改行コードを変えても、Udon のプログラムとデバッグ情報（行・列）は同じ</summary>
        [TestCaseSource(nameof(BaseCases))]
        public void ProgramsDoNotDependOnLineEndings(string spec)
        {
            string Programs(string mode)
            {
                CompileResult r = UdonSharpTestCompiler.Compile(Files(spec, mode));
                Assert.That(r.HasErrors, Is.False, mode + "\n" + string.Join("\n", r.Diagnostics));
                return string.Join("\n", r.Programs.OrderBy(p => p.TypeName, System.StringComparer.Ordinal)
                    .Select(p => p.TypeName + "\n" + p.Uasm + "\n" + string.Join("\n", p.DebugMethods)));
            }

            string lf = Programs("lf");
            foreach (string mode in Modes.Skip(1))
                Assert.That(Programs(mode), Is.EqualTo(lf), mode);
        }

        /// <summary>
        /// U# のエラーが、元のファイルの /*ERR*/ のある行に出る（行区切りの文字を含む複数行の式を書き換えても、行がずれない）。
        /// 列は書き換えた文の中では文の頭などになるので、ここでは見ない（#279）
        /// </summary>
        [TestCaseSource(nameof(ErrorCases))]
        public void ErrorIsOnTheOriginalLine(string spec, string mode)
        {
            TestSource[] files = Files(spec, mode);
            TestSource marked = files.Single(f => f.Text.Contains("/*ERR*/"));
            int line = SourceText.From(marked.Text).Lines.GetLinePosition(marked.Text.IndexOf("/*ERR*/")).Line + 1;

            CompileResult r = UdonSharpTestCompiler.Compile(files);
            List<string> errors = r.Diagnostics.Where(d => d.StartsWith("Error")).ToList();
            Assert.That(errors.Count, Is.EqualTo(1), string.Join("\n", r.Diagnostics));
            Match at = Regex.Match(errors[0], @"([^/\s]+\.cs)\((\d+),\d+\)");
            Assert.That(at.Success, errors[0]);
            Assert.That(at.Groups[1].Value + ":" + at.Groups[2].Value, Is.EqualTo(System.IO.Path.GetFileName(marked.FileName) + ":" + line), errors[0]);
        }
    }
}
