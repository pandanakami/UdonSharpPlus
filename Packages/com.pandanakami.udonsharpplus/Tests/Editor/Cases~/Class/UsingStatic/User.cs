using UdonSharp;
using UnityEngine;

namespace UdonSharpPlusTests.ClassUsingStatic
{
    public class User : UdonSharpBehaviour
    {
        private void Start()
        {
            Debug.Log(Lang.Twice() + Lang.Wrap(4f));
        }
    }
}
