using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DevTools
{
    /// <summary>
    /// 開発中だけ、確認用のフォルダ（FeatureTests と、ローカルの計測用のフォルダ）の中身を Unity に読ませないようにする（Redmine #242）。
    ///
    /// 出すときは、フォルダの中身（.meta も一緒に）を、その中の「Parked~」に移す（Unity は「~」で終わるフォルダを読まない）。
    /// フォルダそのものの名前は変えない（ほかのプロセスがフォルダをつかんでいると、Windows が名前の変更を止めるため）。
    /// U# のコンパイル・自動の比べが扱うスクリプトが減り、試行が速くなる。Editor のテストは FeatureTests を使わないので、そのまま動く。
    ///
    /// 一部だけ戻すときは、要るフォルダ（と .meta、Editor）を手で Parked~ から Assets/FeatureTests/ に戻し、その中の prefab を
    /// コミットしない開発用のシーンに置く。FeatureTests.unity は出したままにする（ほかのパネルへの参照が切れるため）。
    /// 「戻す」は、Parked~ に残っているものを全部戻す。
    ///
    /// コミットの前に、必ず戻す（.git/hooks/pre-commit が、出したままのコミットを止める）。
    /// </summary>
    internal static class FeatureTestsParking
    {
        private static readonly string[] Folders = { "Assets/FeatureTests", "Assets/GcProbe", "Assets/TimingProbe" };
        private const string Parked = "Parked~";
        private const string ParkedScene = "Assets/Scenes/VRCDefaultWorldScene.unity";
        private const string FeatureScene = "Assets/FeatureTests/FeatureTests.unity";

        internal static bool IsParked => Directory.Exists(Path.Combine(Folders[0], Parked));

        [MenuItem("Tools/UdonSharpPlus/Dev/確認用のフォルダを外に出す", false, 100)]
        private static void Park()
        {
            if (!CanPark() || !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;
            EditorSceneManager.OpenScene(ParkedScene);
            foreach (string folder in Folders)
            {
                if (!Directory.Exists(folder))
                    continue;
                string parked = Path.Combine(folder, Parked);
                Directory.CreateDirectory(parked);
                foreach (string dir in Directory.GetDirectories(folder))
                    if (Path.GetFileName(dir) != Parked)
                        Directory.Move(dir, Path.Combine(parked, Path.GetFileName(dir)));
                foreach (string file in Directory.GetFiles(folder))
                    File.Move(file, Path.Combine(parked, Path.GetFileName(file)));
            }
            AssetDatabase.Refresh();
            Debug.Log("[DevTools] 確認用のフォルダの中身を外に出しました。コミットの前に「戻す」を実行してください");
        }

        [MenuItem("Tools/UdonSharpPlus/Dev/確認用のフォルダを戻す", false, 101)]
        private static void Unpark()
        {
            if (!CanUnpark())
                return;
            foreach (string folder in Folders)
            {
                string parked = Path.Combine(folder, Parked);
                if (!Directory.Exists(parked))
                    continue;
                foreach (string dir in Directory.GetDirectories(parked))
                {
                    string to = Path.Combine(folder, Path.GetFileName(dir));
                    if (Directory.Exists(to))
                        Debug.LogError($"[DevTools] {to} は戻してあるので、{dir} は残します。中身を確かめて、手で 1 つにしてください");
                    else
                        Directory.Move(dir, to);
                }
                foreach (string file in Directory.GetFiles(parked))
                {
                    string to = Path.Combine(folder, Path.GetFileName(file));
                    if (File.Exists(to))
                        Debug.LogError($"[DevTools] {to} は戻してあるので、{file} は残します。中身を確かめて、手で 1 つにしてください");
                    else
                        File.Move(file, to);
                }
                if (Directory.GetFileSystemEntries(parked).Length == 0)
                    Directory.Delete(parked);
            }
            AssetDatabase.Refresh();
            if (File.Exists(FeatureScene))
                EditorSceneManager.OpenScene(FeatureScene);
            Debug.Log("[DevTools] 確認用のフォルダを戻しました");
        }

        [MenuItem("Tools/UdonSharpPlus/Dev/確認用のフォルダを外に出す", true)]
        private static bool CanPark() => !EditorApplication.isPlaying && !IsParked;

        [MenuItem("Tools/UdonSharpPlus/Dev/確認用のフォルダを戻す", true)]
        private static bool CanUnpark() => !EditorApplication.isPlaying && IsParked;
    }
}
