using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace UdonSharpPlus
{
    /// <summary>
    /// 書き換えたあとのコードの位置を、書き換える前のコードの位置にする（#287）。両方の範囲をトークンに分け、
    /// トークンの文字列の最長共通部分列で突き合わせて、位置のあるトークンが対応する元のトークンの位置を返す。
    /// 書き換えでできたトークン（__this・(object[]) など）は対応しないので、そのうしろの最初の対応するトークン（なければ前の）の位置にする。
    /// コメント（位置の印）・空白はトークンに入らないので、比べない
    /// </summary>
    internal static class ColumnAlignment
    {
        // トークンの数がこれより多い範囲は突き合わせない（表が大きくなりすぎる）
        private const int MaxTokens = 1500;

        /// <summary>from の [fromStart, fromEnd) の中の position に当たる、to の [toStart, toEnd) の中の位置。突き合わせられなければ -1</summary>
        public static int Map(SourceText from, int fromStart, int fromEnd, int position, SourceText to, int toStart, int toEnd)
        {
            if (position < fromStart || position > fromEnd || fromEnd <= fromStart || toEnd <= toStart)
                return -1;
            List<(int Start, int End, string Text)> a = Tokens(from.ToString(TextSpan.FromBounds(fromStart, fromEnd)));
            List<(int Start, int End, string Text)> b = Tokens(to.ToString(TextSpan.FromBounds(toStart, toEnd)));
            if (a.Count == 0 || b.Count == 0 || a.Count > MaxTokens || b.Count > MaxTokens)
                return -1;

            int[] match = Lcs(a, b);
            int rel = position - fromStart;
            int k = a.FindIndex(t => t.End > rel);
            if (k < 0)
                k = a.Count - 1;
            if (match[k] >= 0)
            {
                var t = b[match[k]];
                return toStart + t.Start + Math.Min(Math.Max(rel - a[k].Start, 0), t.End - t.Start);
            }
            // 対応しない（書き換えでできた）トークン：前の対応するトークンの直後（空白は飛ばす）。書き換えでできた式は、元の式と
            // 同じ所に置くので（path → ((string)(__this)[2]) など）、前のトークンのうしろが元の式の頭になる。前になければ、うしろの対応するトークン
            for (int i = k - 1; i >= 0; i--)
                if (match[i] >= 0)
                {
                    int j = match[i];
                    return toStart + (j + 1 < b.Count ? b[j + 1].Start : b[j].End);
                }
            for (int i = k + 1; i < a.Count; i++)
                if (match[i] >= 0)
                    return toStart + b[match[i]].Start;
            return -1;
        }

        private static List<(int Start, int End, string Text)> Tokens(string text)
        {
            var result = new List<(int Start, int End, string Text)>();
            foreach (SyntaxToken token in SyntaxFactory.ParseTokens(text))
            {
                if (token.IsKind(SyntaxKind.EndOfFileToken) || token.Span.Length == 0)
                    continue;
                result.Add((token.SpanStart, token.Span.End, token.Text));
            }
            return result;
        }

        /// <summary>a の各トークンが対応する b のトークンの番号（対応しなければ -1）</summary>
        private static int[] Lcs(List<(int Start, int End, string Text)> a, List<(int Start, int End, string Text)> b)
        {
            int n = a.Count, m = b.Count;
            var table = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    table[i, j] = a[i].Text == b[j].Text ? table[i + 1, j + 1] + 1 : Math.Max(table[i + 1, j], table[i, j + 1]);
            var match = new int[n];
            for (int i = 0; i < n; i++)
                match[i] = -1;
            for (int i = 0, j = 0; i < n && j < m;)
            {
                if (a[i].Text == b[j].Text)
                {
                    match[i] = j;
                    i++;
                    j++;
                }
                else if (table[i + 1, j] >= table[i, j + 1])
                    i++;
                else
                    j++;
            }
            return match;
        }
    }
}
