namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// 多くのマスを 1 回でまとめてコンパイルするための補助（#297）。1 回のコンパイルは 1〜2 秒かかるので、
    /// マスごとのソースを namespace で包んで別のファイルにし、まとめて 1 回でコンパイルする
    /// </summary>
    internal static class TestBatching
    {
        /// <summary>先頭の using の行のあとを namespace で包む（マスごとに同じ名前の型を書くので）</summary>
        public static string InNamespace(string source, string ns)
        {
            string[] lines = source.Split('\n');
            int head = 0;
            while (head < lines.Length && (lines[head].Trim() == "" || (lines[head].StartsWith("using ") && lines[head].TrimEnd().EndsWith(";"))))
                head++;
            return string.Join("\n", lines, 0, head) + "\nnamespace " + ns + "\n{\n" + string.Join("\n", lines, head, lines.Length - head) + "\n}\n";
        }
    }
}
