namespace UdonSharpPlusTests.NonBehaviourImplementation
{
    public interface IDamageable
    {
        void Damage(int amount);
    }

    // UdonSharpBehaviour と普通のクラス以外（MonoBehaviour など）がインタフェースを実装しても、手を入れない（エラーにもしない。#261）。
    // UdonSharp からは使えないクラスなので、Udon の呼び出しの振り分けにも入らない
    public class Plain : UnityEngine.MonoBehaviour, IDamageable
    {
        public void Damage(int amount)
        {
        }
    }

    // UdonSharp から使わないインタフェースも同じ
    public interface IMonoOnly
    {
        int Value();
    }

    public class MonoOnly : UnityEngine.MonoBehaviour, IMonoOnly
    {
        public int Value() { return 1; }

        private void Start()
        {
            IMonoOnly m = this;
            IDamageable d = GetComponent<Plain>();
            d.Damage(m.Value());
        }
    }
}
