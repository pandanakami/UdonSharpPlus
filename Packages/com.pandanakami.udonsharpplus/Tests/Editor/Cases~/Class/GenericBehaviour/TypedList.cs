using UdonSharp;
using VRC.SDK3.Data;

namespace UdonSharpPlusTests.ClassGenericBehaviour
{
    // 型の名前としてだけ使うジェネリックな UdonSharpBehaviour（型付きの DataList として使う DataList<T> の形。#324）。
    // 型引数ごとのコピー（TypedList__int など）になり、static メソッドの中では型引数が決まる
    public class TypedList<T> : UdonSharpBehaviour
    {
        public static TypedList<T> New() => (TypedList<T>)(object)new DataList();

        public static TypedList<T> New(params T[] items)
        {
            DataList list = new DataList();
            foreach (T item in items)
                list.Add(Tokens.Of(item));
            return (TypedList<T>)(object)list;
        }
    }

    public static class TypedListExt
    {
        public static int Count<T>(this TypedList<T> list) => ((DataList)(object)list).Count;

        public static void Add<T>(this TypedList<T> list, T item) => ((DataList)(object)list).Add(Tokens.Of(item));
    }

    public static class Tokens
    {
        public static DataToken Of<T>(T value)
        {
            if (value.GetType() == typeof(int))
                return new DataToken((int)(object)value);
            return new DataToken((string)(object)value);
        }
    }
}
