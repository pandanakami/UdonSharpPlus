using System.Collections.Generic;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace UdonSharpPlus
{
    /// <summary>
    /// 生成したコード（汎用クラスのコピー）の位置を、元のソースの位置に戻すための対応表（Redmine #52）。
    ///
    /// コピーの各文の前に "/*cus@12*/" という印のコメントを置き、番号 → 元の位置 をここに記録する。
    /// コメントはパースし直しても、後の書き換え（インタフェースの段）を通っても残り、1 行に収まるので行番号もずらさない。
    /// 対応表は U# のコンパイル 1 回分（LoadSyntaxTreesAndCreateModules の Postfix で作り直す）。
    ///
    /// tree はファイルパスではなく binding の番号で識別する。U# は tree をパスなしでパースし
    /// （SyntaxTree.FilePath は空）、ファイル名は ModuleBinding.filePath にだけ持っているため。
    /// 書き換えの各段の tree は、binding と同じ並びで作るので、番号で対応がとれる。
    /// </summary>
    internal static class SourceMap
    {
        internal sealed class Entry
        {
            public int TreeIndex;   // binding の番号（この実行の中だけ有効）
            public string FileKey;  // ファイルのパス（実行をまたいで同じ。印の番号の元になる。#204）
            public int Line;        // 0 始まり
            public int Character;   // 0 始まり
            public string ClassName;
            public string MemberName;
            /// <summary>
            /// 元のメソッドの中に置いた印（コピーではない。switch の条件など、まとめて置いた式の元の位置。#205）。
            /// デバッグ情報は、この印のあるメソッドをコピーとは扱わず、印の中のノードだけを印の位置にする
            /// </summary>
            public bool InPlace;
        }

        private static readonly Regex MarkerPattern = new Regex(@"^/\*cus@(\d+)\*/$", RegexOptions.Compiled);
        private static readonly object Gate = new object();
        private static Dictionary<long, Entry> _entries = new Dictionary<long, Entry>();
        private static IReadOnlyList<string> _fileKeys = new string[0];
        private static Dictionary<SyntaxTree, int> _treeIndex = new Dictionary<SyntaxTree, int>();

        /// <summary>
        /// 置き換えた式（replacement）の行数が、元の式（original。複数行の初期化子・LINQ・ラムダなど）より少ないとき、
        /// 足りない改行を式のうしろに足して、うしろの行をずらさない（#103）。
        /// 式の途中に改行があっても C# としては問題ない。元の式の最後の行にあったもの（「;」や行末のコメント）は、元の行に来る
        /// </summary>
        public static TNode KeepLineCount<TNode>(TNode replacement, SyntaxNode original) where TNode : SyntaxNode
        {
            if (original.SyntaxTree == null)
                return replacement;
            FileLinePositionSpan span = original.SyntaxTree.GetLineSpan(original.Span);
            int originalBreaks = span.EndLinePosition.Line - span.StartLinePosition.Line;
            int replacementBreaks = CountLineBreaks(replacement.ToString());   // 前後の trivia は数えない
            if (replacementBreaks >= originalBreaks)
                return replacement;

            // 足した行は、元の行と同じ長さの空白で埋める。印から元の位置に戻すとき（ToLocation）は、元の行・列を
            // 書き換え後の同じ行に当てはめ、列は行の長さで切るので、空の行だと列が 0 になってしまう
            var lines = original.SyntaxTree.GetText().Lines;
            var trailing = new List<SyntaxTrivia>();
            for (int i = replacementBreaks; i < originalBreaks; i++)
            {
                trailing.Add(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.EndOfLine("\n"));
                int width = lines[span.StartLinePosition.Line + i + 1].Span.Length;
                // 前の段で書き換えた行は、書き換える前の行より短いことがある。列を切らないよう、長いほうにする（#287）
                int index = IndexOf(original.SyntaxTree);
                Microsoft.CodeAnalysis.Text.SourceText source;
                lock (Gate)
                    source = index >= 0 && index < _sources.Count ? _sources[index] : null;
                if (source != null && span.StartLinePosition.Line + i + 1 < source.Lines.Count)
                    width = System.Math.Max(width, source.Lines[span.StartLinePosition.Line + i + 1].Span.Length);
                if (width > 0)
                    trailing.Add(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Whitespace(new string(' ', width)));
            }
            trailing.AddRange(replacement.GetTrailingTrivia());
            return replacement.WithTrailingTrivia(trailing);
        }

        /// <summary>
        /// 改行の数。Roslyn の行の数え方（\r\n・\r・\n のほか、U+0085・U+2028・U+2029 も改行）に合わせる。
        /// 逐語的文字列やブロックコメントの中の U+2028 なども、Roslyn では行を進める（#276）
        /// </summary>
        private static int CountLineBreaks(string text)
        {
            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r')
                {
                    count++;
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                        i++;
                }
                else if (c == '\n' || c == '\u0085' || c == '\u2028' || c == '\u2029')
                    count++;
            }
            return count;
        }

        public static void Clear()
        {
            lock (Gate)
            {
                _entries = new Dictionary<long, Entry>();
                _fileKeys = new string[0];
                _treeIndex = new Dictionary<SyntaxTree, int>();
                _sources = new Microsoft.CodeAnalysis.Text.SourceText[0];
            }
        }

        private static IReadOnlyList<Microsoft.CodeAnalysis.Text.SourceText> _sources = new Microsoft.CodeAnalysis.Text.SourceText[0];

        /// <summary>書き換える前の tree（binding の並び）。印に記録する列を、書き換える前の列にするため（#287）</summary>
        public static void SetSources(IReadOnlyList<SyntaxTree> trees)
        {
            var texts = new Microsoft.CodeAnalysis.Text.SourceText[trees.Count];
            for (int i = 0; i < texts.Length; i++)
                texts[i] = trees[i].GetText();
            lock (Gate)
                _sources = texts;
        }

        /// <summary>
        /// tree（書き換えの途中の段の tree）の position の、書き換える前のソースの列。書き換えでは行数を変えないので行は同じで、
        /// 前の段で書き換えた行（List の初期化子・タプルと同じ行など）なら、行のトークンを突き合わせて列を戻す（#287）。
        /// 戻さないと、あとの段の写し（普通のクラス）の印が、書き換えたあとの行の列を指していた
        /// </summary>
        internal static int SourceCharacter(SyntaxTree tree, int position)
        {
            var text = tree.GetText();
            var line = text.Lines.GetLineFromPosition(position);
            int character = position - line.Start;
            int index = IndexOf(tree);
            Microsoft.CodeAnalysis.Text.SourceText source;
            lock (Gate)
                source = index >= 0 && index < _sources.Count ? _sources[index] : null;
            if (source == null || ReferenceEquals(source, text) || line.LineNumber >= source.Lines.Count)
                return character;
            var sourceLine = source.Lines[line.LineNumber];
            if (text.ToString(line.Span) == source.ToString(sourceLine.Span))
                return character;
            int mapped = ColumnAlignment.Map(text, line.Start, line.End, position, source, sourceLine.Start, sourceLine.End);
            return mapped < 0 ? character : mapped - sourceLine.Start;
        }

        /// <summary>書き換えの各段の tree を、binding の番号と結び付ける</summary>
        public static void RegisterTrees(IReadOnlyList<SyntaxTree> trees)
        {
            lock (Gate)
                for (int i = 0; i < trees.Count; i++)
                    _treeIndex[trees[i]] = i;
        }

        /// <summary>tree の binding の番号（登録されていなければ -1）</summary>
        public static int TreeIndex(SyntaxTree tree)
        {
            lock (Gate)
                return tree != null && _treeIndex.TryGetValue(tree, out int index) ? index : -1;
        }

        /// <summary>元の位置を記録し、生成コードに置く印のコメントを返す</summary>
        public static string Marker(SyntaxNode original, string className, string memberName)
        {
            // 元のノードが前の段のコピーの中（ジェネリクスのコピー、#59）なら、その元の位置と名前を引き継ぐ
            Entry inCopy = Find(original.GetLocation());
            if (inCopy != null)
            {
                return Add(new Entry
                {
                    TreeIndex = inCopy.TreeIndex,
                    FileKey = inCopy.FileKey,
                    Line = inCopy.Line,
                    Character = inCopy.Character,
                    ClassName = inCopy.ClassName ?? className,
                    MemberName = inCopy.MemberName ?? memberName,
                });
            }

            FileLinePositionSpan span = original.GetLocation().GetLineSpan();
            return Add(new Entry
            {
                TreeIndex = IndexOf(original.SyntaxTree),
                FileKey = KeyOf(original.SyntaxTree),
                Line = span.StartLinePosition.Line,
                Character = CharacterOf(original, span),
                ClassName = className,
                MemberName = memberName,
            });
        }

        /// <summary>
        /// 印に記録する列。生成したクラス（名前が __ で始まる型。デリゲートの呼び出し・匿名型・タプルなど）の中は、その型の先頭からの位置にする（#241）。
        /// 生成したクラスは、ファイルの閉じ括弧の行にほかの生成したクラスと並べて置くので、行の先頭からの列は、同じ行のほかのクラスの中身でずれる
        /// （変更分だけの書き換えでは、ほかのクラスの中身が違うことがあり、印の番号が全部のときと変わっていた）。利用者のソースの位置ではないので、列はどちらでもよい
        /// </summary>
        private static int CharacterOf(SyntaxNode original, FileLinePositionSpan span)
        {
            foreach (SyntaxNode node in original.AncestorsAndSelf())
                if (node is Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax type
                    && type.Identifier.ValueText.StartsWith("__", System.StringComparison.Ordinal))
                    return original.SpanStart - type.SpanStart;
            return original.SyntaxTree != null ? SourceCharacter(original.SyntaxTree, original.SpanStart) : span.StartLinePosition.Character;
        }

        /// <summary>
        /// 生成メソッド（ラムダの本体など、#57）に置く印を返す。
        /// 元のノードが汎用クラスのコピーの中なら、そのコピーの元の位置を引き継ぐ
        /// </summary>
        public static string MarkerFor(SyntaxNode original)
        {
            Entry inCopy = Find(original.GetLocation());
            if (inCopy == null)
                return Marker(original, null, null);
            return Add(new Entry
            {
                TreeIndex = inCopy.TreeIndex,
                FileKey = inCopy.FileKey,
                Line = inCopy.Line,
                Character = inCopy.Character,
                ClassName = inCopy.ClassName,
                MemberName = inCopy.MemberName,
            });
        }

        /// <summary>
        /// 元のメソッドの中で、式を別の場所にまとめて置くときの印（#205。InPlace）。その式の中の実行時例外・エラーを、original の位置に出す
        /// </summary>
        public static string InPlaceMarker(SyntaxNode original)
        {
            FileLinePositionSpan span = original.GetLocation().GetLineSpan();
            return Add(new Entry
            {
                TreeIndex = IndexOf(original.SyntaxTree),
                FileKey = KeyOf(original.SyntaxTree),
                Line = span.StartLinePosition.Line,
                Character = original.SyntaxTree != null ? SourceCharacter(original.SyntaxTree, original.SpanStart) : span.StartLinePosition.Character,
                InPlace = true,
            });
        }

        private static int IndexOf(SyntaxTree tree)
        {
            lock (Gate)
                return tree != null && _treeIndex.TryGetValue(tree, out int index) ? index : -1;
        }

        private static string KeyOf(SyntaxTree tree)
        {
            int index = IndexOf(tree);
            lock (Gate)
                return index >= 0 && index < _fileKeys.Count ? _fileKeys[index] : null;
        }

        /// <summary>
        /// ファイルのパス（binding の並びと同じ）。印の番号は、通し番号ではなく、パス・位置・名前から決める（#204）。
        /// 通し番号だと、1 つのファイルを書き換え直しただけで、あとのファイルの印の番号がすべて変わってしまう
        /// </summary>
        public static void SetFileKeys(IReadOnlyList<string> paths)
        {
            lock (Gate)
                _fileKeys = paths ?? new string[0];
        }

        /// <summary>
        /// 生成する名前に入れる、ファイルの識別（binding の番号の代わり。#204）。番号は、ほかのファイルの増減で変わるが、
        /// パスから決める数は、そのファイルだけで決まる
        /// </summary>
        public static string FileTag(int treeIndex)
        {
            string key;
            lock (Gate)
                key = treeIndex >= 0 && treeIndex < _fileKeys.Count ? _fileKeys[treeIndex] : null;
            if (key == null)
                return treeIndex.ToString();
            uint h = 2166136261;
            foreach (char c in key)
                h = (h ^ c) * 16777619;
            return (h % 1000000000u).ToString();
        }

        /// <summary>表に加え、印のコメントを返す。同じ内容なら同じ番号（並びや、ほかのファイルによらない）</summary>
        private static string Add(Entry entry)
        {
            long id = IdOf(entry);
            lock (Gate)
            {
                // 40 ビットのハッシュなので、ぶつかるのは現実にはほぼない。ぶつかったら、空くまで次の番号を使う
                while (_entries.TryGetValue(id, out Entry existing) && !SameContent(existing, entry))
                    id = (id + 1) & IdMask;
                _entries[id] = entry;
                return $"/*cus@{id}*/";
            }
        }

        private const long IdMask = (1L << 40) - 1;

        private static bool SameContent(Entry a, Entry b) =>
            a.FileKey == b.FileKey && a.Line == b.Line && a.Character == b.Character
            && a.ClassName == b.ClassName && a.MemberName == b.MemberName && a.InPlace == b.InPlace;

        private static long IdOf(Entry e)
        {
            // FNV-1a（64 ビット）。string.GetHashCode は実行ごとに変わるので使わない
            ulong h = 14695981039346656037UL;
            void Mix(string text)
            {
                if (text != null)
                    foreach (char c in text)
                    {
                        h ^= c;
                        h *= 1099511628211UL;
                    }
                h ^= 0xFF;
                h *= 1099511628211UL;
            }
            Mix(e.FileKey);
            Mix(e.Line + ":" + e.Character);
            Mix(e.ClassName);
            Mix(e.MemberName);
            Mix(e.InPlace ? "i" : "c");
            return (long)(h & (ulong)IdMask);
        }

        /// <summary>ノードの中に、元のメソッドの中に置いた印（InPlace）があるか</summary>
        public static bool HasInPlace(SyntaxNode node)
        {
            foreach (SyntaxTrivia trivia in node.DescendantTrivia())
            {
                if (!IsMarker(trivia))
                    continue;
                Entry entry = EntryOf(long.Parse(MarkerPattern.Match(trivia.ToString()).Groups[1].Value));
                if (entry != null && entry.InPlace)
                    return true;
            }
            return false;
        }

        /// <summary>エラーメッセージに付ける補足：「（汎用クラス Saver のメソッド Exists の中）」</summary>
        public static string Describe(Entry entry)
        {
            if (entry?.ClassName == null)
                return "";
            if (string.IsNullOrEmpty(entry.MemberName))
                return Loc.T($"（クラス {entry.ClassName} の中）", $" (in class {entry.ClassName})");
            // 「メソッド Exists の中」「演算子 + の中」（#105）のように、英数字・記号（ASCII）で終わるときだけ空白を入れる
            char last = entry.MemberName[entry.MemberName.Length - 1];
            string gap = last < 0x80 && !char.IsWhiteSpace(last) ? " " : "";
            return Loc.T($"（クラス {entry.ClassName} の{entry.MemberName}{gap}の中）", $" (in {entry.MemberName} of class {entry.ClassName})");
        }

        public static bool IsMarker(SyntaxTrivia trivia) =>
            trivia.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.MultiLineCommentTrivia) && MarkerPattern.IsMatch(trivia.ToString());

        /// <summary>生成コードの中の位置なら、元の位置。そうでなければ null</summary>
        public static Entry Find(Location location) => Find(location, out _);

        /// <summary>生成コードの中の位置なら、元の位置。anchor は、印の付いたノードの先頭（location と同じ tree の位置）</summary>
        public static Entry Find(Location location, out int anchor)
        {
            anchor = -1;
            if (location == null || !location.IsInSource)
                return null;

            SyntaxNode root = location.SourceTree.GetRoot();
            int position = location.SourceSpan.Start;
            if (position >= root.FullSpan.End)
                return null;

            // 位置を含むノードから親へたどり、そのノードの直前にある印を探す。
            // 生成コードは 1 行なので、印のコメントは次のトークンの先頭ではなく、直前のトークンの末尾のトリビアになる
            Dictionary<int, TokenMarkers> markers = MarkersOf(location.SourceTree);
            for (SyntaxNode node = root.FindToken(position).Parent; node != null; node = node.Parent)
            {
                // 最初のトークンは、ふつう node.SpanStart から始まる。幅 0 のトークン（書きかけのコードの、足りないトークン）で
                // 始まるノードだけは、最初のトークンの位置が違うので引き直す（そういうノードは ContainsDiagnostics が立つ）。
                // 幅 0 のトークンしかないノードには、最初のトークンがない
                if (node.Span.Length == 0)
                    continue;
                if (!markers.TryGetValue(node.SpanStart, out TokenMarkers found)
                    && !(node.ContainsDiagnostics && markers.TryGetValue(node.GetFirstToken().SpanStart, out found)))
                    continue;
                Entry entry = EntryOf(found.Leading) ?? EntryOf(found.PreviousTrailing);
                if (entry != null)
                {
                    anchor = node.SpanStart;
                    return entry;
                }
            }
            return null;
        }

        /// <summary>トークンの直前にある印の番号（なければ -1）</summary>
        private struct TokenMarkers
        {
            public long Leading;            // トークンの先頭のトリビアの最後の印
            public long PreviousTrailing;   // 直前のトークン（GetPreviousToken）の末尾のトリビアの最後の印
        }

        /// <summary>
        /// tree の、トークンの位置 → そのトークンの直前の印。どちらの印もないトークンは入れない。
        /// Find は U# のデバッグ情報（コピーのメソッドの中のノードごと）から何十万回も呼ばれ、ノードから根までの
        /// 各ノードで、最初のトークンと直前のトークンのトリビアを読み直していたので、tree ごとに 1 回だけ作る（Redmine #165）。
        /// tree は変わらないので、表も変わらない。印の番号 → 位置は Find のたびに引く（_entries は書き換えのたびに作り直す）
        /// </summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SyntaxTree, Dictionary<int, TokenMarkers>> Markers =
            new System.Runtime.CompilerServices.ConditionalWeakTable<SyntaxTree, Dictionary<int, TokenMarkers>>();

        private static Dictionary<int, TokenMarkers> MarkersOf(SyntaxTree tree) => Markers.GetValue(tree, BuildMarkers);

        private static Dictionary<int, TokenMarkers> BuildMarkers(SyntaxTree tree)
        {
            var map = new Dictionary<int, TokenMarkers>();
            long previousTrailing = -1;
            foreach (SyntaxToken token in tree.GetRoot().DescendantTokens())
            {
                // GetFirstToken・GetPreviousToken は幅 0 のトークンを飛ばすので、ここでも飛ばす
                if (token.Span.Length == 0)
                    continue;
                long leading = LastMarkerId(token.LeadingTrivia);
                if (leading >= 0 || previousTrailing >= 0)
                    map[token.SpanStart] = new TokenMarkers { Leading = leading, PreviousTrailing = previousTrailing };
                previousTrailing = LastMarkerId(token.TrailingTrivia);
            }
            return map;
        }

        /// <summary>番号の印の元の位置（表にない番号なら null）</summary>
        internal static Entry EntryOf(long id)
        {
            if (id < 0)
                return null;
            lock (Gate)
                return _entries.TryGetValue(id, out Entry found) ? found : null;
        }


        // ---- 変更分だけの書き換え用（#204）：キャッシュした出力の印の表を、保存・復元する ----

        /// <summary>テキストの中の印（重複なし）と、その元の位置</summary>
        internal static List<KeyValuePair<long, Entry>> EntriesIn(string text)
        {
            var result = new List<KeyValuePair<long, Entry>>();
            var seen = new HashSet<long>();
            foreach (Match m in AnyMarker.Matches(text))
            {
                long id = long.Parse(m.Groups[1].Value);
                if (!seen.Add(id))
                    continue;
                Entry entry = EntryOf(id);
                if (entry != null)
                    result.Add(new KeyValuePair<long, Entry>(id, entry));
            }
            return result;
        }

        private static readonly Regex AnyMarker = new Regex(@"/\*cus@(\d+)\*/", RegexOptions.Compiled);

        /// <summary>キャッシュから戻した印を、表に足す（同じ番号が先にあれば、そのまま）</summary>
        internal static void AddRestored(long id, Entry entry)
        {
            lock (Gate)
                if (!_entries.ContainsKey(id))
                    _entries[id] = entry;
        }

        /// <summary>表のすべての印の、binding の番号を、ファイルのパス（FileKey）から引き直す。一部のファイルだけで書き換えたあとに使う</summary>
        internal static void RemapTreeIndices(System.Func<string, int> indexOf)
        {
            lock (Gate)
                foreach (Entry entry in _entries.Values)
                    entry.TreeIndex = entry.FileKey != null ? indexOf(entry.FileKey) : -1;
        }

        /// <summary>ノードの中の最初の印（生成コードでなければ null）。元のメソッドの中に置いた印（InPlace）は数えない</summary>
        public static Entry FirstIn(SyntaxNode node)
        {
            foreach (SyntaxTrivia trivia in node.DescendantTrivia())
            {
                if (!IsMarker(trivia))
                    continue;
                long id = long.Parse(MarkerPattern.Match(trivia.ToString()).Groups[1].Value);
                Entry entry = EntryOf(id);
                if (entry != null && entry.InPlace)
                    continue;
                return entry;
            }
            return null;
        }

        private static long LastMarkerId(SyntaxTriviaList trivia)
        {
            for (int i = trivia.Count - 1; i >= 0; i--)
            {
                if (IsMarker(trivia[i]))
                    return long.Parse(MarkerPattern.Match(trivia[i].ToString()).Groups[1].Value);
            }
            return -1;
        }

        /// <summary>元の位置を、同じファイルの tree（U# が持っているもの）の Location にする</summary>
        public static Location ToLocation(Entry entry, SyntaxTree tree) => ToLocation(entry, tree, null, -1);

        /// <summary>
        /// 元の位置を、同じファイルの tree の Location にする。from（生成コードの中の位置）と anchor（印の付いたノードの先頭。Find が返す）を渡すと、
        /// 印の位置（文の頭）ではなく、文の中の from に当たる元の位置にする（#287）。元のソースと突き合わせられなければ、印の位置
        /// </summary>
        public static Location ToLocation(Entry entry, SyntaxTree tree, Location from, int anchor)
        {
            var lines = tree.GetText().Lines;
            if (entry.Line >= lines.Count)
                return null;
            int line = entry.Line, character = entry.Character;
            if (from != null && from.IsInSource && anchor >= 0 && anchor <= from.SourceSpan.Start)
            {
                Microsoft.CodeAnalysis.Text.SourceText original = OriginalText(tree);
                if (entry.Line < original.Lines.Count)
                {
                    var originalLine = original.Lines[entry.Line];
                    int originalStart = originalLine.Start + System.Math.Min(entry.Character, originalLine.End - originalLine.Start);
                    Microsoft.CodeAnalysis.Text.SourceText copy = from.SourceTree.GetText();
                    // 写しは、文ごとに印を置く。次の印までが、この文
                    int copyEnd = copy.ToString().IndexOf("/*cus@", from.SourceSpan.Start, System.StringComparison.Ordinal);
                    int copyLineEnd = copy.Lines.GetLineFromPosition(from.SourceSpan.Start).End;
                    if (copyEnd < 0 || copyEnd > copyLineEnd)
                        copyEnd = copyLineEnd;
                    int originalEnd = System.Math.Min(original.Length, originalStart + 2 * (copyEnd - anchor) + 64);
                    int mapped = ColumnAlignment.Map(copy, anchor, copyEnd, from.SourceSpan.Start, original, originalStart, originalEnd);
                    if (mapped >= 0)
                    {
                        var at = original.Lines.GetLinePosition(mapped);
                        line = at.Line;
                        character = at.Character;
                    }
                }
            }
            if (line >= lines.Count)
                return null;
            var target = lines[line];
            int position = target.Start + System.Math.Min(character, target.End - target.Start);
            return Location.Create(tree, new Microsoft.CodeAnalysis.Text.TextSpan(position, 0));
        }

        // ---- 書き換える前のソース（#287）：U# の位置（書き換えたあとの tree）の列を、元の行の列に戻すため ----

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SyntaxTree, Microsoft.CodeAnalysis.Text.SourceText> Originals =
            new System.Runtime.CompilerServices.ConditionalWeakTable<SyntaxTree, Microsoft.CodeAnalysis.Text.SourceText>();

        /// <summary>書き換えたあとの tree（U# に渡すもの）に、書き換える前のソースを結び付ける</summary>
        public static void RegisterOriginal(SyntaxTree lowered, Microsoft.CodeAnalysis.Text.SourceText original)
        {
            if (lowered == null || original == null)
                return;
            lock (Gate)
            {
                Originals.Remove(lowered);
                Originals.Add(lowered, original);
            }
        }

        /// <summary>tree の、書き換える前のソース（結び付けていなければ、tree のソース）</summary>
        public static Microsoft.CodeAnalysis.Text.SourceText OriginalText(SyntaxTree tree)
        {
            lock (Gate)
                return Originals.TryGetValue(tree, out var original) ? original : tree.GetText();
        }

        /// <summary>
        /// 書き換えたあとの tree（印のない位置）の位置を、書き換える前のソースの同じ行の位置にする（#287）。
        /// 書き換えでは行数を変えないので行は同じで、列だけを、行のトークンを突き合わせて戻す。元のソースがない・行が同じ・突き合わせられないときは null
        /// </summary>
        public static Location ToOriginalColumn(Location location)
        {
            if (location == null || !location.IsInSource)
                return null;
            SyntaxTree tree = location.SourceTree;
            Microsoft.CodeAnalysis.Text.SourceText original;
            lock (Gate)
                if (!Originals.TryGetValue(tree, out original))
                    return null;
            var text = tree.GetText();
            var line = text.Lines.GetLineFromPosition(location.SourceSpan.Start);
            if (line.LineNumber >= original.Lines.Count)
                return null;
            var originalLine = original.Lines[line.LineNumber];
            if (text.ToString(line.Span) == original.ToString(originalLine.Span))
                return null;
            int mapped = ColumnAlignment.Map(text, line.Start, line.End, location.SourceSpan.Start, original, originalLine.Start, originalLine.End);
            if (mapped < 0)
                return null;
            int position = line.Start + System.Math.Min(mapped - originalLine.Start, line.End - line.Start);
            return Location.Create(tree, new Microsoft.CodeAnalysis.Text.TextSpan(position, 0));
        }
    }
}
