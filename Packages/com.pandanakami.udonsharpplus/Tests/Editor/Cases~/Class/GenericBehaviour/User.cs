using UdonSharp;
using UnityEngine;

namespace UdonSharpPlusTests.ClassGenericBehaviour
{
    public class User : UdonSharpBehaviour
    {
        private TypedList<int> _numbers;

        private void Start()
        {
            _numbers = TypedList<int>.New();
            _numbers.Add(1);
            TypedList<string> names = TypedList<string>.New("a", "b");
            Debug.Log(_numbers.Count() + names.Count());
        }
    }
}
