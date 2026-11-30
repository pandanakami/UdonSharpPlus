using UdonSharp;

namespace UdonSharpPlusTests.NonBehaviourImplementation
{
    // 同じインタフェースを UdonSharpBehaviour も実装し、使う（こちらはこれまでどおり書き換える）
    public class Enemy : UdonSharpBehaviour, IDamageable
    {
        public int hp;

        public void Damage(int amount)
        {
            hp -= amount;
        }

        private void Start()
        {
            IDamageable d = this;
            d.Damage(1);
        }
    }
}
