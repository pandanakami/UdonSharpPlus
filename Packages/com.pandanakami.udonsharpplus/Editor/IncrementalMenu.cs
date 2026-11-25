using UnityEditor;
using UnityEngine;

namespace UdonSharpPlus
{
    /// <summary>変更分だけの書き換え（#204）のメニュー</summary>
    internal static class IncrementalMenu
    {
        private const string CompileAllPath = "Tools/UdonSharpPlus/Compile All (U# full compile)";

        private const string LogPath = "Tools/UdonSharpPlus/Log Incremental Compile";

        [MenuItem(LogPath)]
        private static void ToggleLog() => IncrementalLowering.SetLog(!IncrementalLowering.LogEnabled);

        [MenuItem(LogPath, true)]
        private static bool ToggleLogCheck()
        {
            Menu.SetChecked(LogPath, IncrementalLowering.LogEnabled);
            return true;
        }

        /// <summary>キャッシュを消し、U# のすべてのプログラムを全部コンパイルし直す（変更分だけの設定がオンでも、全部書き換える）</summary>
        [MenuItem(CompileAllPath)]
        private static void CompileAll()
        {
            IncrementalLowering.Clear();
            Debug.Log(Loc.T("[UdonSharpPlus] キャッシュを消して、U# を全部コンパイルします", "[UdonSharpPlus] Cleared the cache and compiling all U# programs"));
            IncrementalLowering.CompileAll();
        }
    }
}
