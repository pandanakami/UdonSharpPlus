using System;
using System.Reflection;
using HarmonyLib;

namespace UdonSharpPlus
{
    /// <summary>
    /// UdonSharp Plus の書き換えの間も、エディターの右下の進捗バー（U# Compile）を進める（Redmine #256）。
    ///
    /// 書き換えは U# のコンパイルの Task（別スレッド）の中、Setup の段で動く。バーは、メインのスレッドで U# の TickCompile が毎フレーム
    /// UdonSharpUtils.ShowAsyncProgressBar(文字, 割合) で出すので、そこにパッチを当て、書き換えの間だけ、文字と割合をこちらのものにする。
    /// 書き換えが終わったら差し替えをやめ、U# の表示（Setup 0%）に戻る。
    /// 割合は、段ごとの時間（144 ファイルの全部の書き換えで測ったもの）を重みにし、段の中は、下準備（Prebind）と書き換えるファイルの数で進める。
    /// 再生の開始・アップロードのビルドのように、U# がメインのスレッドで終わりを待つときは、画面が更新されないのでバーは動かない（U# と同じ）
    /// </summary>
    internal static class LoweringProgress
    {
        /// <summary>書き換えの段（並びは InterfaceLowering.ProcessCore の順）</summary>
        internal enum Stage
        {
            Notices, Switch, AnonymousBefore, Generics, AnonymousAfter, Async, Tuples, Operators, CoroutinePrepare,
            Delegates, Interfaces, Classes, Collections, Coroutines, HelperNames, Finish, Count,
        }

        // 段の重み：2026-11-29、FeatureTests の入ったプロジェクト（144 ファイル）の全部の書き換え（45.5 秒）で測った ms。
        // 動かない段（使っていない機能）は、すぐ次へ進む
        private static readonly float[] Weights =
        {
            4177, 138, 1648, 3066, 440, 2071, 2532, 1803, 1010,
            4594, 3210, 7698, 8980, 2991, 183, 826,
        };

        private static readonly float TotalWeight = Sum(Weights);

        private static float Sum(float[] values)
        {
            float s = 0;
            foreach (float v in values)
                s += v;
            return s;
        }

        private static readonly object Gate = new object();
        private static volatile bool _active;
        private static volatile string _text;
        private static volatile float _progress;
        private static string _pass;
        private static int _rounds;     // 変更分だけの書き換えの回数
        private static Stage _stage;
        private static float _before;   // 今の段より前の段の重みの合計
        private static long _holdUntil; // 終わったあと、100% を少しだけ見せる（Stopwatch のタイムスタンプ）

        /// <summary>段の中で、下準備（Prebind）が占める割合の見込み（割合が動けばよいので、測らずに半分とする）</summary>
        private const float PrebindShare = 0.5f;

        /// <summary>段の表示の名前</summary>
        private static string NameOf(Stage stage)
        {
            switch (stage)
            {
                case Stage.Notices: return Loc.T("注意を探す", "Notices");
                case Stage.Switch: return Loc.T("switch", "Switch");
                case Stage.AnonymousBefore:
                case Stage.AnonymousAfter: return Loc.T("匿名型", "Anonymous types");
                case Stage.Generics: return Loc.T("ジェネリクス", "Generics");
                case Stage.Async: return "async";
                case Stage.Tuples: return Loc.T("タプル", "Tuples");
                case Stage.Operators: return Loc.T("演算子", "Operators");
                case Stage.CoroutinePrepare:
                case Stage.Coroutines: return Loc.T("コルーチン", "Coroutines");
                case Stage.Delegates: return Loc.T("デリゲート", "Delegates");
                case Stage.Interfaces: return Loc.T("インタフェース", "Interfaces");
                case Stage.Classes: return Loc.T("クラス", "Classes");
                case Stage.Collections: return Loc.T("コレクション", "Collections");
                case Stage.HelperNames: return Loc.T("名前の調整", "Helper names");
                default: return Loc.T("仕上げ", "Finishing");
            }
        }

        /// <summary>書き換えを始める（InterfaceLowering.Process の始め）</summary>
        internal static void Begin()
        {
            lock (Gate)
            {
                _pass = null;
                _rounds = 0;
                _before = 0;
                _stage = Stage.Notices;
                _holdUntil = 0;
                Show(Loc.T("書き換えを始めます", "Starting"), 0f);
                _active = true;
            }
        }

        /// <summary>書き換えを終える。100% を少しだけ見せてから、U# の表示に戻す</summary>
        internal static void End()
        {
            lock (Gate)
            {
                Show(Loc.T("書き換えが終わりました", "Done"), 1f);
                _holdUntil = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 4;
                _active = false;
            }
        }

        /// <summary>変更分だけの書き換えの準備（変わったファイルを調べる・書き換える範囲を決める）</summary>
        internal static void Checking()
        {
            lock (Gate)
            {
                _pass = null;
                _before = 0;
                Show(Loc.T("変わったファイルを調べています", "Checking changed files"), 0f);
            }
        }

        /// <summary>段を通す 1 回（全部の書き換え、または変更分だけの n 回目）を始める。割合は 0 から数え直す</summary>
        internal static void Pass(bool subset, int files)
        {
            lock (Gate)
            {
                int round = subset ? ++_rounds : 0;
                _pass = subset
                    ? Loc.T($"変更分だけ（{round} 回目、{files} ファイル）", $"Incremental (round {round}, {files} files)")
                    : Loc.T($"全部（{files} ファイル）", $"Full ({files} files)");
                _before = 0;
                _stage = Stage.Notices;
                Update(0f, null);
            }
        }

        /// <summary>段を始める（前の段は終わったものとする。動かない段も、呼んでおけば重みの分だけ進む）</summary>
        internal static void Enter(Stage stage)
        {
            lock (Gate)
            {
                _before = 0;
                for (int i = 0; i < (int)stage; i++)
                    _before += Weights[i];
                _stage = stage;
                Update(0f, null);
            }
        }

        /// <summary>下準備（Prebind）の進み。並列の各スレッドから呼ばれる</summary>
        internal static void Prebinding(int done, int total)
        {
            if (!_active || total <= 0)
                return;
            lock (Gate)
                Update(PrebindShare * done / total, null);
        }

        /// <summary>
        /// 段の中で、扱ったファイルの数（長い段だけ）。ファイルを何回かたどる段は、part 回目（0 から）／ parts 回として、割合を分ける
        /// </summary>
        internal static void Files(int done, int total, int part = 0, int parts = 1)
        {
            if (!_active || total <= 0)
                return;
            lock (Gate)
                Update(PrebindShare + (1f - PrebindShare) * (part + (float)done / total) / parts, $"{done}/{total}");
        }

        private static void Update(float inStage, string count)
        {
            float progress = (_before + Weights[(int)_stage] * Math.Max(0f, Math.Min(1f, inStage))) / TotalWeight;
            string stage = NameOf(_stage) + (count != null ? " " + count : "");
            Show(_pass != null ? _pass + " · " + stage : stage, progress);
        }

        private static void Show(string text, float progress)
        {
            _text = "U# Plus: " + text;
            _progress = progress;
        }

        // ---- U# の進捗バー ----------------------------------------------------------------

        /// <summary>
        /// U# の UdonSharpUtils.ShowAsyncProgressBar に当てる。見つからなくても、ほかの機能は止めない（バーが進まないだけ）
        /// </summary>
        internal static void Apply(Harmony harmony)
        {
            try
            {
                Type utils = AccessTools.TypeByName("UdonSharp.UdonSharpUtils");
                MethodInfo show = utils == null ? null : AccessTools.Method(utils, "ShowAsyncProgressBar", new[] { typeof(string), typeof(float) });
                if (show != null)
                    harmony.Patch(show, prefix: new HarmonyMethod(typeof(LoweringProgress), nameof(PrefixShow)));
            }
            catch (Exception)
            {
                // 進捗の表示だけなので、当てられなくても進める
            }
        }

        private static void PrefixShow(ref string text, ref float progress)
        {
            if (!_active && System.Diagnostics.Stopwatch.GetTimestamp() >= _holdUntil)
                return;
            text = _text;
            progress = _progress;
        }
    }
}
