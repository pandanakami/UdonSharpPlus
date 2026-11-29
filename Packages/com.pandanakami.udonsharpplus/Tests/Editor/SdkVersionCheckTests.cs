using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// VRChat SDK のバージョンが、動作を確かめた範囲（package.json の vpmDependencies）の中かを比べる処理（Redmine #95）。
    /// 範囲外のときに警告が出る流れは、package.json の範囲を一時的に書き換えて手で確かめる（DEVELOPMENT.md）
    /// </summary>
    public class SdkVersionCheckTests
    {
        [TestCase("3.10.6", "~3.10.6", true)]
        [TestCase("3.10.9", "~3.10.6", true)]
        [TestCase("3.10.5", "~3.10.6", false)]
        [TestCase("3.11.0", "~3.10.6", false)]
        [TestCase("3.10.7-beta.1", "~3.10.6", true)]
        [TestCase("3.11.0", "^3.10.6", true)]
        [TestCase("4.0.0", "^3.10.6", false)]
        [TestCase("0.2.5", "^0.2.3", true)]
        [TestCase("0.3.0", "^0.2.3", false)]
        [TestCase("3.10.6", ">=3.10.0 <3.11.0", true)]
        [TestCase("3.11.0", ">=3.10.0 <3.11.0", false)]
        [TestCase("3.10.6", "3.10.6", true)]
        [TestCase("3.10.7", "3.10.6", false)]
        [TestCase("3.10.7", "3.10.x", true)]
        [TestCase("3.11.0", "3.10.x", false)]
        [TestCase("3.12.0", "~3.10.0 || ~3.12.0", true)]
        [TestCase("3.11.0", "~3.10.0 || ~3.12.0", false)]
        [TestCase("不明", "~3.10.6", false)]
        public void InRange(string version, string range, bool expected)
        {
            Assert.That(SdkVersionCheck.InRange(version, range), Is.EqualTo(expected), $"{version} / {range}");
        }

        /// <summary>期待値は本パッケージの package.json から読める</summary>
        [Test]
        public void ExpectedRangeIsReadFromPackageJson()
        {
            Assert.That(SdkVersionCheck.ExpectedRange(), Is.Not.Null.And.Not.Empty);
        }

        /// <summary>
        /// 版は、asmdef の場所から上へたどった package.json を直接読む（#257。PackageInfo.FindForAssembly は、読み込みの直後に null を返すことがある）。
        /// SDK（UdonSharp の入ったアセンブリ）と本パッケージの、どちらも取れ、パッケージマネージャーの版と同じ
        /// </summary>
        [Test]
        public void PackageVersionsAreReadFromPackageJson()
        {
            System.Reflection.Assembly sdk = System.Linq.Enumerable.First(System.AppDomain.CurrentDomain.GetAssemblies(), a => a.GetName().Name == "UdonSharp.Editor");
            foreach (System.Reflection.Assembly assembly in new[] { sdk, typeof(SdkVersionCheck).Assembly })
            {
                string path = PackageJson.PathOf(assembly);
                Assert.That(path, Does.EndWith("package.json"), assembly.GetName().Name);
                Assert.That(PackageJson.VersionOf(assembly), Is.EqualTo(UnityEditor.PackageManager.PackageInfo.FindForAssembly(assembly)?.version), assembly.GetName().Name);
            }
            Assert.That(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(PackageJson.PathOf(sdk))),
                Does.StartWith(SdkVersionCheck.SdkPackage), "Packages/com.vrchat.worlds（PackageCache なら com.vrchat.worlds@版）");
        }

        /// <summary>今のプロジェクトの SDK は、動作を確かめた範囲の中（範囲外なら、package.json の更新を忘れている）</summary>
        [Test]
        public void CurrentSdkIsInRange()
        {
            string version = UdonSharpInterfacePatch.SdkVersion();
            string range = SdkVersionCheck.ExpectedRange();
            Assert.That(SdkVersionCheck.InRange(version, range), Is.True, $"SDK {version} は {range} の外です");
        }
    }
}
