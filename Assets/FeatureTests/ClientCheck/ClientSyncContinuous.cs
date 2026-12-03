using System.Collections.Generic;
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

namespace FeatureTests.ClientCheck
{
    // #284：連続の同期で、同期するフィールド（int・float・string）と書き換えるフィールド（List・タプル・普通のクラス）が同じビヘイビアにあるとき。
    // ボタン 20 で、押した側がオーナーになり、0.5 秒ごとに n を 1〜5 にする。受け取った側は、n が変わったときだけ行を出す
    [UdonBehaviourSyncMode(BehaviourSyncMode.Continuous)]
    public class ClientSyncContinuous : UdonSharpBehaviour
    {
        public ClientCheck owner;

        [UdonSynced] private int _n;
        [UdonSynced] private float _f;
        [UdonSynced] private string _s = "";

        private List<int> _seen = new List<int>();
        private (int n, float f) _last = (-1, 0f);
        private SyncNote _note = new SyncNote();
        private int _step;

        public void Begin()
        {
            Networking.SetOwner(Networking.LocalPlayer, gameObject);
            _step = 0;
            owner.Add("E3 Continuous begin  expect: the other client logs 'E3 Continuous recv' n=1..5 in order (some may be skipped), seen growing");
            SendCustomEventDelayedSeconds(nameof(Step), 0.5f);
        }

        public void Step()
        {
            _step++;
            _n = _step;
            _f = _step * 0.25f;
            _s = "c" + _step;
            owner.Add("E3 Continuous set n=" + _n);
            if (_step < 5)
                SendCustomEventDelayedSeconds(nameof(Step), 0.5f);
        }

        public override void OnDeserialization()
        {
            if (_n == _last.n)
                return;
            _seen.Add(_n);
            _last = (_n, _f);
            _note.count++;
            _note.last = _s;
            owner.Add("E3 Continuous recv n=" + _n + " f=" + _f + " s=" + _s + " seen=" + string.Join(",", _seen) + " last=" + _last.n + "/" + _last.f + " note=" + _note.count + _note.last);
        }
    }
}
