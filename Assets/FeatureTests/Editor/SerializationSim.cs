using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.Udon;
using VRC.Udon.Common;

namespace FeatureTests.EditorTools
{
    /// <summary>
    /// #294 のパネル（SerializationRunner）のための、エディタの Play のときだけの仕掛け。
    /// ClientSim は、プレイヤーオブジェクトでない UdonBehaviour の OnPreSerialization・OnPostSerialization を呼ばない
    /// （RequestSerialization しても同期のイベントが来ない）ので、SerializationRunner の UdonBehaviour が RequestSerialization したら
    /// （UdonBehaviour.RequestSerializationHook）、VRChat と同じく、次のフレームに 1 回の同期（OnPreSerialization のあとに OnPostSerialization）にまとめて呼ぶ。
    /// 呼ぶのは UdonBehaviour の public のメソッドで、VRChat が同期のあとに呼ぶものと同じ（引数は Udon の変数 result に入る）。
    /// シーンには何も置かない（EditorOnly のタグの GameObject は、Play に入るときに消える）。
    /// #301 のパネル（MixedWaitRunner・LifecycleWaitRunner の WaitWorker）も同じ。holdSync が true の間に頼んだ同期は捨てる（完了が来ない同期として、止める形を確かめる）
    /// </summary>
    [InitializeOnLoad]
    internal static class SerializationSim
    {
        private static readonly HashSet<string> Programs = new HashSet<string> { "SerializationRunner", "MixedWaitRunner", "WaitWorker" };

        private static readonly List<UdonBehaviour> Pending = new List<UdonBehaviour>();
        private static int _requestedFrame = -1;

        static SerializationSim()
        {
            EditorApplication.playModeStateChanged += OnPlayMode;
            if (EditorApplication.isPlaying)
                Start();
        }

        private static void OnPlayMode(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
                Start();
            else if (change == PlayModeStateChange.ExitingPlayMode)
                Stop();
        }

        private static void Start()
        {
            Stop();
            UdonBehaviour.RequestSerializationHook += OnRequest;
            EditorApplication.update += Tick;
        }

        private static void Stop()
        {
            UdonBehaviour.RequestSerializationHook -= OnRequest;
            EditorApplication.update -= Tick;
            Pending.Clear();
        }

        private static void OnRequest(UdonBehaviour behaviour)
        {
            if (behaviour == null || behaviour.programSource == null || !Programs.Contains(behaviour.programSource.name) || Pending.Contains(behaviour))
                return;
            if (behaviour.GetProgramVariable("holdSync") is bool hold && hold)
                return;
            Pending.Add(behaviour);
            _requestedFrame = Time.frameCount;
        }

        private static void Tick()
        {
            if (Pending.Count == 0 || Time.frameCount <= _requestedFrame)
                return;
            UdonBehaviour[] now = Pending.ToArray();
            Pending.Clear();
            foreach (UdonBehaviour b in now)
            {
                if (b == null)
                    continue;
                b.OnPreSerialization();
                b.OnPostSerialization(new SerializationResult(true, 4));
            }
        }
    }
}
