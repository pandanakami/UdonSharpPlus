using static UnityEngine.Mathf;
using static VRC.SDKBase.VRCPlayerApi;

namespace UdonSharpPlusTests.ClassUsingStatic
{
    // using static で取り込んだメンバー（型を付けずに書いたもの）は、呼ぶ側のファイルに移すときに型を付ける（#324）
    public static class Lang
    {
        public static string Current() => GetCurrentLanguage();

        public static float Wrap(float value) => Repeat(value, PI) + Epsilon;

        // 自分のクラスのメンバーは、そのままコピーのメソッドの呼び出しになる
        public static string Twice() => Current() + Current();
    }
}
