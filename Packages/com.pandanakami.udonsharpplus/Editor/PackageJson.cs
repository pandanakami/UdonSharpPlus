using System;
using System.IO;
using Assembly = System.Reflection.Assembly;
using UnityEditor.Compilation;
using UnityEngine;

namespace UdonSharpPlus
{
    /// <summary>
    /// アセンブリを含むパッケージの package.json（場所と版）。
    /// asmdef の場所（CompilationPipeline）から上へたどって package.json を探し、直接読む。
    /// PackageManager.PackageInfo.FindForAssembly は、スクリプトを読み込んだ直後に null を返すことがあり、
    /// 版が「不明」になって、変更分だけのコンパイルが全部になっていた（Redmine #257）。見つからなかったときだけ、それを使う
    /// </summary>
    internal static class PackageJson
    {
        [Serializable]
        private sealed class Fields
        {
            public string version;
        }

        /// <summary>アセンブリを含むパッケージの package.json のパス。分からなければ null</summary>
        internal static string PathOf(Assembly assembly)
        {
            try
            {
                string asmdef = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.GetName().Name);
                if (!string.IsNullOrEmpty(asmdef))
                    for (string dir = Path.GetDirectoryName(Path.GetFullPath(asmdef)); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                    {
                        string path = Path.Combine(dir, "package.json");
                        if (File.Exists(path))
                            return path;
                    }
            }
            catch (Exception)
            {
                // 下の取り方を試す
            }
            try
            {
                string root = UnityEditor.PackageManager.PackageInfo.FindForAssembly(assembly)?.resolvedPath;
                string path = root == null ? null : Path.Combine(root, "package.json");
                return path != null && File.Exists(path) ? path : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>アセンブリを含むパッケージの版。分からなければ null</summary>
        internal static string VersionOf(Assembly assembly)
        {
            try
            {
                string path = PathOf(assembly);
                string version = path == null ? null : JsonUtility.FromJson<Fields>(File.ReadAllText(path))?.version;
                return string.IsNullOrEmpty(version) ? null : version;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
