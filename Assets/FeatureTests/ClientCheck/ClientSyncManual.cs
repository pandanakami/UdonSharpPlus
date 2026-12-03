using System;
using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

namespace FeatureTests.ClientCheck
{
    public class SyncNote
    {
        public int count;
        public string last = "";
    }

    // #284：同期するフィールド（int・string・int[]・Vector3）と、書き換えるフィールド（List・Dictionary・タプル・普通のクラス・デリゲート）が
    // 同じビヘイビアにあるときの手動の同期。OnDeserialization の中で、書き換えるフィールドを使う。ボタン 19 が Send を呼ぶ
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
    public class ClientSyncManual : UdonSharpBehaviour
    {
        public ClientCheck owner;

        [UdonSynced] private int _n;
        [UdonSynced] private string _s = "";
        [UdonSynced] private int[] _arr = new int[3];
        [UdonSynced] private Vector3 _v;

        private List<int> _history = new List<int>();
        private Dictionary<string, int> _seen = new Dictionary<string, int>();
        private (int n, string s) _last = (0, "");
        private SyncNote _note = new SyncNote();
        private Action<int> _onValue;
        private int _sum;

        private void Start()
        {
            _onValue = x => _sum += x;
        }

        public void Send()
        {
            Networking.SetOwner(Networking.LocalPlayer, gameObject);
            _n++;
            _s = "s" + _n;
            _arr = new[] { _n, _n * 2, _n * 3 };
            _v = new Vector3(_n, 0.5f, -_n);
            Use("E2 Manual sent");
            RequestSerialization();
            owner.Add("     expect: the other client logs 'E2 Manual recv' with the same n/s/arr/v, and hist/seen/note/sum counting its own receives");
        }

        public override void OnDeserialization()
        {
            Use("E2 Manual recv");
        }

        private void Use(string head)
        {
            _history.Add(_n);
            _seen[_s] = _n;
            _last = (_n, _s);
            _note.count++;
            _note.last = _s;
            if (_onValue != null)
                _onValue(_n);
            owner.Add(head + " n=" + _n + " s=" + _s + " arr=" + string.Join(",", _arr) + " v=" + _v + " hist=" + string.Join(",", _history) + " seen=" + _seen.Count + " last=" + _last.n + _last.s + " note=" + _note.count + _note.last + " sum=" + _sum);
        }
    }
}
