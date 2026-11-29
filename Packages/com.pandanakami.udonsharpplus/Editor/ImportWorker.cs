using System;

namespace UdonSharpPlus
{
    /// <summary>
    /// アセットの読み込みを手伝う別プロセス（AssetImportWorker。Unity.exe -batchMode -name AssetImportWorkerN）か（Redmine #258）。
    /// AssetImportWorker もエディターのコードを読み込み、U# のコンパイル（UdonSharpEditorManager.RunPostAssemblyBuildRefresh から）を走らせる。
    /// 本体とはファイルの組・プリプロセッサのシンボルが違うのに、Library の下のファイル（変更分だけの書き換えのキャッシュ・書き換えの結果の書き出し・
    /// プログラムの指紋の控え）は同じものを使うので、そちらでは読まない・書かない・消さない（本体の次のコンパイルが全部になるため）。
    /// U# のコンパイルはワーカースレッドで動くので、Unity の API（AssetDatabase.IsAssetImportWorkerProcess）ではなく、コマンドラインで見分ける
    /// </summary>
    internal static class ImportWorker
    {
        /// <summary>このプロセスが AssetImportWorker か</summary>
        internal static readonly bool IsCurrent = Detect(Environment.GetCommandLineArgs());

        /// <summary>テストで差し替える（null なら IsCurrent）</summary>
        internal static bool? Override;

        internal static bool Active => Override ?? IsCurrent;

        /// <summary>コマンドラインに「-name AssetImportWorker…」があるか</summary>
        internal static bool Detect(string[] args)
        {
            if (args == null)
                return false;
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], "-name", StringComparison.OrdinalIgnoreCase)
                    && args[i + 1] != null && args[i + 1].StartsWith("AssetImportWorker", StringComparison.Ordinal))
                    return true;
            return false;
        }
    }
}
