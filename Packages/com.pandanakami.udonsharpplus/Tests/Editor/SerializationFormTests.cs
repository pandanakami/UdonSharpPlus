using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace UdonSharpPlus.Tests
{
    /// <summary>
    /// シリアライズ・フィールドの初期化子の網羅（#277）。書き換えでフィールドの型が変わるもの（List・Dictionary・普通のクラス・ジェネリック・
    /// インタフェース・デリゲート・タプルと、その配列）を、修飾子・属性（public・[SerializeField]・[NonSerialized]・[HideInInspector]・
    /// [UdonSynced]・protected・internal・readonly）ごとに、初期化子のあり・なしで確かめる。
    /// 本物の U# と同じく、書き換え後の C# のクラスを作ってフィールドの初期化子を C# として走らせ（ProgramResult.FieldValues）、
    /// その値と、U# のヒープの初期値（シリアライズするフィールドの配列は空の配列で始まる）を見る。
    /// 期待は「エラーの文言の頭」か「フィールド名=型: 値 [heap 初期値]」。タプルのクラスの名前の番号は __Tuple_N にそろえる
    /// </summary>
    public class SerializationFormTests
    {
        private const string Prelude = @"using System;
using System.Collections.Generic;
using System.Linq;
using UdonSharp;
using UnityEngine;
using VRC.Udon;
public interface IShape { int Area(); }
public class Square : IShape { public int S = 2; public int Area() { return S * S; } }
public class Thing { public int V; public Thing(int v) { V = v; } }
public class Box<T> { public T V; public Box(T v) { V = v; } }
public delegate int Calc(int x);
public enum Mode { A, B }
";

        private static readonly (string Key, string Type, string Init, string Use)[] Types =
        {
            ("List", @"List<int>", @"new List<int> { 1, 2 }", @"_f.Count"),
            ("Dict", @"Dictionary<string, int>", @"new Dictionary<string, int> { { ""a"", 1 } }", @"_f.Count"),
            ("Plain", @"Thing", @"new Thing(3)", @"_f.V"),
            ("Generic", @"Box<int>", @"new Box<int>(2)", @"_f.V"),
            ("Interface", @"IShape", @"new Square()", @"_f.Area()"),
            ("Delegate", @"Calc", @"x => x + 1", @"_f(1)"),
            ("Action", @"Action<int>", @"x => Debug.Log(x)", @"0"),
            ("Tuple", @"(int, string)", @"(1, ""a"")", @"_f.Item1"),
            ("PlainArray", @"Thing[]", @"new Thing[] { new Thing(1) }", @"_f.Length"),
            ("InterfaceArray", @"IShape[]", @"new IShape[] { new Square() }", @"_f.Length"),
            ("ListArray", @"List<int>[]", @"new List<int>[2]", @"_f.Length"),
            ("DelegateArray", @"Calc[]", @"new Calc[] { x => x }", @"_f.Length"),
            ("TupleArray", @"(int, int)[]", @"new (int, int)[] { (1, 2) }", @"_f.Length"),
            ("ListOfPlain", @"List<Thing>", @"new List<Thing> { new Thing(1) }", @"_f.Count"),
            ("DictOfList", @"Dictionary<string, List<int>>", @"new Dictionary<string, List<int>>()", @"_f.Count"),
            ("Enum", @"Mode", @"Mode.B", @"(int)_f"),
            ("IntArray", @"int[]", @"new int[] { 1 }", @"_f.Length"),
        };

        private static readonly (string Key, string Modifiers)[] Modifiers =
        {
            ("private", @"private"),
            ("public", @"public"),
            ("SerializeField", @"[SerializeField] private"),
            ("NonSerializedPublic", @"[NonSerialized] public"),
            ("HideInInspector", @"[HideInInspector] public"),
            ("SyncedPrivate", @"[UdonSynced] private"),
            ("SyncedPublic", @"[UdonSynced] public"),
            ("protected", @"protected"),
            ("internal", @"internal"),
            ("readonly", @"private readonly"),
            ("SerializeFieldHide", @"[SerializeField, HideInInspector] private"),
        };

        /// <summary>ケースの名前 → 期待</summary>
        private static readonly Dictionary<string, string> Expected = new Dictionary<string, string>
        {
            ["List_private_init"] = @"_f=DataList: Count=2",
            ["List_private_noinit"] = @"_f=null",
            ["List_public_init"] = @"ERR:List / Dictionary 型のフィール",
            ["List_public_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["List_SerializeField_init"] = @"ERR:List / Dictionary 型のフィール",
            ["List_SerializeField_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["List_NonSerializedPublic_init"] = @"_f=DataList: Count=2",
            ["List_NonSerializedPublic_noinit"] = @"_f=null",
            ["List_HideInInspector_init"] = @"ERR:List / Dictionary 型のフィール",
            ["List_HideInInspector_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["List_SyncedPrivate_init"] = @"ERR:List / Dictionary 型のフィール",
            ["List_SyncedPrivate_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["List_SyncedPublic_init"] = @"ERR:List / Dictionary 型のフィール",
            ["List_SyncedPublic_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["List_protected_init"] = @"_f=DataList: Count=2",
            ["List_protected_noinit"] = @"_f=null",
            ["List_internal_init"] = @"_f=DataList: Count=2",
            ["List_internal_noinit"] = @"_f=null",
            ["List_readonly_init"] = @"_f=DataList: Count=2",
            ["List_readonly_noinit"] = @"_f=null",
            ["List_SerializeFieldHide_init"] = @"ERR:List / Dictionary 型のフィール",
            ["List_SerializeFieldHide_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_private_init"] = @"_f=DataDictionary: Count=1",
            ["Dict_private_noinit"] = @"_f=null",
            ["Dict_public_init"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_public_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_SerializeField_init"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_SerializeField_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_NonSerializedPublic_init"] = @"_f=DataDictionary: Count=1",
            ["Dict_NonSerializedPublic_noinit"] = @"_f=null",
            ["Dict_HideInInspector_init"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_HideInInspector_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_SyncedPrivate_init"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_SyncedPrivate_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_SyncedPublic_init"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_SyncedPublic_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_protected_init"] = @"_f=DataDictionary: Count=1",
            ["Dict_protected_noinit"] = @"_f=null",
            ["Dict_internal_init"] = @"_f=DataDictionary: Count=1",
            ["Dict_internal_noinit"] = @"_f=null",
            ["Dict_readonly_init"] = @"_f=DataDictionary: Count=1",
            ["Dict_readonly_noinit"] = @"_f=null",
            ["Dict_SerializeFieldHide_init"] = @"ERR:List / Dictionary 型のフィール",
            ["Dict_SerializeFieldHide_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["Plain_private_init"] = @"_f=Object[]: [""Thing"", 0, 3]",
            ["Plain_private_noinit"] = @"_f=null",
            ["Plain_public_init"] = @"_f=Object[]: [""Thing"", 0, 3]",
            ["Plain_public_noinit"] = @"_f=null",
            ["Plain_SerializeField_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Plain_SerializeField_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Plain_NonSerializedPublic_init"] = @"_f=Object[]: [""Thing"", 0, 3]",
            ["Plain_NonSerializedPublic_noinit"] = @"_f=null",
            ["Plain_HideInInspector_init"] = @"_f=Object[]: [""Thing"", 0, 3]",
            ["Plain_HideInInspector_noinit"] = @"_f=null",
            ["Plain_SyncedPrivate_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Plain_SyncedPrivate_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Plain_SyncedPublic_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Plain_SyncedPublic_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Plain_protected_init"] = @"_f=Object[]: [""Thing"", 0, 3]",
            ["Plain_protected_noinit"] = @"_f=null",
            ["Plain_internal_init"] = @"_f=Object[]: [""Thing"", 0, 3]",
            ["Plain_internal_noinit"] = @"_f=null",
            ["Plain_readonly_init"] = @"_f=Object[]: [""Thing"", 0, 3]",
            ["Plain_readonly_noinit"] = @"_f=null",
            ["Plain_SerializeFieldHide_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Plain_SerializeFieldHide_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Generic_private_init"] = @"_f=Object[]: [""Box__int"", 0, 2]",
            ["Generic_private_noinit"] = @"_f=null",
            ["Generic_public_init"] = @"_f=Object[]: [""Box__int"", 0, 2]",
            ["Generic_public_noinit"] = @"_f=null",
            ["Generic_SerializeField_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Generic_SerializeField_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Generic_NonSerializedPublic_init"] = @"_f=Object[]: [""Box__int"", 0, 2]",
            ["Generic_NonSerializedPublic_noinit"] = @"_f=null",
            ["Generic_HideInInspector_init"] = @"_f=Object[]: [""Box__int"", 0, 2]",
            ["Generic_HideInInspector_noinit"] = @"_f=null",
            ["Generic_SyncedPrivate_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Generic_SyncedPrivate_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Generic_SyncedPublic_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Generic_SyncedPublic_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Generic_protected_init"] = @"_f=Object[]: [""Box__int"", 0, 2]",
            ["Generic_protected_noinit"] = @"_f=null",
            ["Generic_internal_init"] = @"_f=Object[]: [""Box__int"", 0, 2]",
            ["Generic_internal_noinit"] = @"_f=null",
            ["Generic_readonly_init"] = @"_f=Object[]: [""Box__int"", 0, 2]",
            ["Generic_readonly_noinit"] = @"_f=null",
            ["Generic_SerializeFieldHide_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Generic_SerializeFieldHide_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Interface_private_init"] = @"_f=Object[]: [""Square"", 0, 2]",
            ["Interface_private_noinit"] = @"_f=null",
            ["Interface_public_init"] = @"_f=Object[]: [""Square"", 0, 2]",
            ["Interface_public_noinit"] = @"_f=null",
            ["Interface_SerializeField_init"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["Interface_SerializeField_noinit"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["Interface_NonSerializedPublic_init"] = @"_f=Object[]: [""Square"", 0, 2]",
            ["Interface_NonSerializedPublic_noinit"] = @"_f=null",
            ["Interface_HideInInspector_init"] = @"_f=Object[]: [""Square"", 0, 2]",
            ["Interface_HideInInspector_noinit"] = @"_f=null",
            ["Interface_SyncedPrivate_init"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["Interface_SyncedPrivate_noinit"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["Interface_SyncedPublic_init"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["Interface_SyncedPublic_noinit"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["Interface_protected_init"] = @"_f=Object[]: [""Square"", 0, 2]",
            ["Interface_protected_noinit"] = @"_f=null",
            ["Interface_internal_init"] = @"_f=Object[]: [""Square"", 0, 2]",
            ["Interface_internal_noinit"] = @"_f=null",
            ["Interface_readonly_init"] = @"_f=Object[]: [""Square"", 0, 2]",
            ["Interface_readonly_noinit"] = @"_f=null",
            ["Interface_SerializeFieldHide_init"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["Interface_SerializeFieldHide_noinit"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["Delegate_private_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Delegate_private_noinit"] = @"_f=null",
            ["Delegate_public_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Delegate_public_noinit"] = @"_f=null",
            ["Delegate_SerializeField_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Delegate_SerializeField_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Delegate_NonSerializedPublic_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Delegate_NonSerializedPublic_noinit"] = @"_f=null",
            ["Delegate_HideInInspector_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Delegate_HideInInspector_noinit"] = @"_f=null",
            ["Delegate_SyncedPrivate_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Delegate_SyncedPrivate_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Delegate_SyncedPublic_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Delegate_SyncedPublic_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Delegate_protected_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Delegate_protected_noinit"] = @"_f=null",
            ["Delegate_internal_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Delegate_internal_noinit"] = @"_f=null",
            ["Delegate_readonly_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Delegate_readonly_noinit"] = @"_f=null",
            ["Delegate_SerializeFieldHide_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Delegate_SerializeFieldHide_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Action_private_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Action_private_noinit"] = @"_f=null",
            ["Action_public_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Action_public_noinit"] = @"_f=null",
            ["Action_SerializeField_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Action_SerializeField_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Action_NonSerializedPublic_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Action_NonSerializedPublic_noinit"] = @"_f=null",
            ["Action_HideInInspector_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Action_HideInInspector_noinit"] = @"_f=null",
            ["Action_SyncedPrivate_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Action_SyncedPrivate_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Action_SyncedPublic_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Action_SyncedPublic_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Action_protected_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Action_protected_noinit"] = @"_f=null",
            ["Action_internal_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Action_internal_noinit"] = @"_f=null",
            ["Action_readonly_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["Action_readonly_noinit"] = @"_f=null",
            ["Action_SerializeFieldHide_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Action_SerializeFieldHide_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["Tuple_private_init"] = @"_f=Object[]: [""__Tuple_N"", 0, 1, ""a""]",
            ["Tuple_private_noinit"] = @"_f=Object[]: [""__Tuple_N"", 0, 0, null]",
            ["Tuple_public_init"] = @"_f=Object[]: [""__Tuple_N"", 0, 1, ""a""]",
            ["Tuple_public_noinit"] = @"_f=Object[]: [""__Tuple_N"", 0, 0, null]",
            ["Tuple_SerializeField_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Tuple_SerializeField_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Tuple_NonSerializedPublic_init"] = @"_f=Object[]: [""__Tuple_N"", 0, 1, ""a""]",
            ["Tuple_NonSerializedPublic_noinit"] = @"_f=Object[]: [""__Tuple_N"", 0, 0, null]",
            ["Tuple_HideInInspector_init"] = @"_f=Object[]: [""__Tuple_N"", 0, 1, ""a""]",
            ["Tuple_HideInInspector_noinit"] = @"_f=Object[]: [""__Tuple_N"", 0, 0, null]",
            ["Tuple_SyncedPrivate_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Tuple_SyncedPrivate_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Tuple_SyncedPublic_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Tuple_SyncedPublic_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Tuple_protected_init"] = @"_f=Object[]: [""__Tuple_N"", 0, 1, ""a""]",
            ["Tuple_protected_noinit"] = @"_f=Object[]: [""__Tuple_N"", 0, 0, null]",
            ["Tuple_internal_init"] = @"_f=Object[]: [""__Tuple_N"", 0, 1, ""a""]",
            ["Tuple_internal_noinit"] = @"_f=Object[]: [""__Tuple_N"", 0, 0, null]",
            ["Tuple_readonly_init"] = @"_f=Object[]: [""__Tuple_N"", 0, 1, ""a""]",
            ["Tuple_readonly_noinit"] = @"_f=Object[]: [""__Tuple_N"", 0, 0, null]",
            ["Tuple_SerializeFieldHide_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["Tuple_SerializeFieldHide_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["PlainArray_private_init"] = @"_f=Object[][]: [[""Thing"", 0, 1]]",
            ["PlainArray_private_noinit"] = @"_f=null",
            ["PlainArray_public_init"] = @"_f=Object[][]: [[""Thing"", 0, 1]]",
            ["PlainArray_public_noinit"] = @"_f=null",
            ["PlainArray_SerializeField_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["PlainArray_SerializeField_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["PlainArray_NonSerializedPublic_init"] = @"_f=Object[][]: [[""Thing"", 0, 1]]",
            ["PlainArray_NonSerializedPublic_noinit"] = @"_f=null",
            ["PlainArray_HideInInspector_init"] = @"_f=Object[][]: [[""Thing"", 0, 1]]",
            ["PlainArray_HideInInspector_noinit"] = @"_f=null",
            ["PlainArray_SyncedPrivate_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["PlainArray_SyncedPrivate_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["PlainArray_SyncedPublic_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["PlainArray_SyncedPublic_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["PlainArray_protected_init"] = @"_f=Object[][]: [[""Thing"", 0, 1]]",
            ["PlainArray_protected_noinit"] = @"_f=null",
            ["PlainArray_internal_init"] = @"_f=Object[][]: [[""Thing"", 0, 1]]",
            ["PlainArray_internal_noinit"] = @"_f=null",
            ["PlainArray_readonly_init"] = @"_f=Object[][]: [[""Thing"", 0, 1]]",
            ["PlainArray_readonly_noinit"] = @"_f=null",
            ["PlainArray_SerializeFieldHide_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["PlainArray_SerializeFieldHide_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["InterfaceArray_private_init"] = @"_f=Object[]: [[""Square"", 0, 2]]",
            ["InterfaceArray_private_noinit"] = @"_f=null",
            ["InterfaceArray_public_init"] = @"_f=Object[]: [[""Square"", 0, 2]]",
            ["InterfaceArray_public_noinit"] = @"_f=null",
            ["InterfaceArray_SerializeField_init"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["InterfaceArray_SerializeField_noinit"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["InterfaceArray_NonSerializedPublic_init"] = @"_f=Object[]: [[""Square"", 0, 2]]",
            ["InterfaceArray_NonSerializedPublic_noinit"] = @"_f=null",
            ["InterfaceArray_HideInInspector_init"] = @"_f=Object[]: [[""Square"", 0, 2]]",
            ["InterfaceArray_HideInInspector_noinit"] = @"_f=null",
            ["InterfaceArray_SyncedPrivate_init"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["InterfaceArray_SyncedPrivate_noinit"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["InterfaceArray_SyncedPublic_init"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["InterfaceArray_SyncedPublic_noinit"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["InterfaceArray_protected_init"] = @"_f=Object[]: [[""Square"", 0, 2]]",
            ["InterfaceArray_protected_noinit"] = @"_f=null",
            ["InterfaceArray_internal_init"] = @"_f=Object[]: [[""Square"", 0, 2]]",
            ["InterfaceArray_internal_noinit"] = @"_f=null",
            ["InterfaceArray_readonly_init"] = @"_f=Object[]: [[""Square"", 0, 2]]",
            ["InterfaceArray_readonly_noinit"] = @"_f=null",
            ["InterfaceArray_SerializeFieldHide_init"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["InterfaceArray_SerializeFieldHide_noinit"] = @"ERR:インタフェース型のフィールドは、シリアライズ・同",
            ["ListArray_private_init"] = @"_f=DataList[]: [null, null]",
            ["ListArray_private_noinit"] = @"_f=null",
            ["ListArray_public_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_public_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_SerializeField_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_SerializeField_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_NonSerializedPublic_init"] = @"_f=DataList[]: [null, null]",
            ["ListArray_NonSerializedPublic_noinit"] = @"_f=null",
            ["ListArray_HideInInspector_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_HideInInspector_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_SyncedPrivate_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_SyncedPrivate_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_SyncedPublic_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_SyncedPublic_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_protected_init"] = @"_f=DataList[]: [null, null]",
            ["ListArray_protected_noinit"] = @"_f=null",
            ["ListArray_internal_init"] = @"_f=DataList[]: [null, null]",
            ["ListArray_internal_noinit"] = @"_f=null",
            ["ListArray_readonly_init"] = @"_f=DataList[]: [null, null]",
            ["ListArray_readonly_noinit"] = @"_f=null",
            ["ListArray_SerializeFieldHide_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListArray_SerializeFieldHide_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["DelegateArray_private_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["DelegateArray_private_noinit"] = @"_f=null",
            ["DelegateArray_public_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["DelegateArray_public_noinit"] = @"_f=null",
            ["DelegateArray_SerializeField_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["DelegateArray_SerializeField_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["DelegateArray_NonSerializedPublic_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["DelegateArray_NonSerializedPublic_noinit"] = @"_f=null",
            ["DelegateArray_HideInInspector_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["DelegateArray_HideInInspector_noinit"] = @"_f=null",
            ["DelegateArray_SyncedPrivate_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["DelegateArray_SyncedPrivate_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["DelegateArray_SyncedPublic_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["DelegateArray_SyncedPublic_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["DelegateArray_protected_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["DelegateArray_protected_noinit"] = @"_f=null",
            ["DelegateArray_internal_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["DelegateArray_internal_noinit"] = @"_f=null",
            ["DelegateArray_readonly_init"] = @"ERR:フィールドの初期化子の中でラムダをデリゲートに入",
            ["DelegateArray_readonly_noinit"] = @"_f=null",
            ["DelegateArray_SerializeFieldHide_init"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["DelegateArray_SerializeFieldHide_noinit"] = @"ERR:デリゲート型のフィールドは、シリアライズ・同期で",
            ["TupleArray_private_init"] = @"_f=Object[][]: [[""__Tuple_N"", 0, 1, 2]]",
            ["TupleArray_private_noinit"] = @"_f=null",
            ["TupleArray_public_init"] = @"_f=Object[][]: [[""__Tuple_N"", 0, 1, 2]]",
            ["TupleArray_public_noinit"] = @"_f=null",
            ["TupleArray_SerializeField_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["TupleArray_SerializeField_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["TupleArray_NonSerializedPublic_init"] = @"_f=Object[][]: [[""__Tuple_N"", 0, 1, 2]]",
            ["TupleArray_NonSerializedPublic_noinit"] = @"_f=null",
            ["TupleArray_HideInInspector_init"] = @"_f=Object[][]: [[""__Tuple_N"", 0, 1, 2]]",
            ["TupleArray_HideInInspector_noinit"] = @"_f=null",
            ["TupleArray_SyncedPrivate_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["TupleArray_SyncedPrivate_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["TupleArray_SyncedPublic_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["TupleArray_SyncedPublic_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["TupleArray_protected_init"] = @"_f=Object[][]: [[""__Tuple_N"", 0, 1, 2]]",
            ["TupleArray_protected_noinit"] = @"_f=null",
            ["TupleArray_internal_init"] = @"_f=Object[][]: [[""__Tuple_N"", 0, 1, 2]]",
            ["TupleArray_internal_noinit"] = @"_f=null",
            ["TupleArray_readonly_init"] = @"_f=Object[][]: [[""__Tuple_N"", 0, 1, 2]]",
            ["TupleArray_readonly_noinit"] = @"_f=null",
            ["TupleArray_SerializeFieldHide_init"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["TupleArray_SerializeFieldHide_noinit"] = @"ERR:普通のクラスの型のフィールドは、シリアライズ・同",
            ["ListOfPlain_private_init"] = @"_f=DataList: Count=1",
            ["ListOfPlain_private_noinit"] = @"_f=null",
            ["ListOfPlain_public_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_public_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_SerializeField_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_SerializeField_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_NonSerializedPublic_init"] = @"_f=DataList: Count=1",
            ["ListOfPlain_NonSerializedPublic_noinit"] = @"_f=null",
            ["ListOfPlain_HideInInspector_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_HideInInspector_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_SyncedPrivate_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_SyncedPrivate_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_SyncedPublic_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_SyncedPublic_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_protected_init"] = @"_f=DataList: Count=1",
            ["ListOfPlain_protected_noinit"] = @"_f=null",
            ["ListOfPlain_internal_init"] = @"_f=DataList: Count=1",
            ["ListOfPlain_internal_noinit"] = @"_f=null",
            ["ListOfPlain_readonly_init"] = @"_f=DataList: Count=1",
            ["ListOfPlain_readonly_noinit"] = @"_f=null",
            ["ListOfPlain_SerializeFieldHide_init"] = @"ERR:List / Dictionary 型のフィール",
            ["ListOfPlain_SerializeFieldHide_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_private_init"] = @"_f=DataDictionary: Count=0",
            ["DictOfList_private_noinit"] = @"_f=null",
            ["DictOfList_public_init"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_public_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_SerializeField_init"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_SerializeField_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_NonSerializedPublic_init"] = @"_f=DataDictionary: Count=0",
            ["DictOfList_NonSerializedPublic_noinit"] = @"_f=null",
            ["DictOfList_HideInInspector_init"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_HideInInspector_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_SyncedPrivate_init"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_SyncedPrivate_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_SyncedPublic_init"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_SyncedPublic_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_protected_init"] = @"_f=DataDictionary: Count=0",
            ["DictOfList_protected_noinit"] = @"_f=null",
            ["DictOfList_internal_init"] = @"_f=DataDictionary: Count=0",
            ["DictOfList_internal_noinit"] = @"_f=null",
            ["DictOfList_readonly_init"] = @"_f=DataDictionary: Count=0",
            ["DictOfList_readonly_noinit"] = @"_f=null",
            ["DictOfList_SerializeFieldHide_init"] = @"ERR:List / Dictionary 型のフィール",
            ["DictOfList_SerializeFieldHide_noinit"] = @"ERR:List / Dictionary 型のフィール",
            ["Enum_private_init"] = @"_f=Mode: B",
            ["Enum_private_noinit"] = @"_f=Mode: A",
            ["Enum_public_init"] = @"_f=Mode: B",
            ["Enum_public_noinit"] = @"_f=Mode: A",
            ["Enum_SerializeField_init"] = @"_f=Mode: B",
            ["Enum_SerializeField_noinit"] = @"_f=Mode: A",
            ["Enum_NonSerializedPublic_init"] = @"_f=Mode: B",
            ["Enum_NonSerializedPublic_noinit"] = @"_f=Mode: A",
            ["Enum_HideInInspector_init"] = @"_f=Mode: B",
            ["Enum_HideInInspector_noinit"] = @"_f=Mode: A",
            ["Enum_SyncedPrivate_init"] = @"_f=Mode: B",
            ["Enum_SyncedPrivate_noinit"] = @"_f=Mode: A",
            ["Enum_SyncedPublic_init"] = @"_f=Mode: B",
            ["Enum_SyncedPublic_noinit"] = @"_f=Mode: A",
            ["Enum_protected_init"] = @"_f=Mode: B",
            ["Enum_protected_noinit"] = @"_f=Mode: A",
            ["Enum_internal_init"] = @"_f=Mode: B",
            ["Enum_internal_noinit"] = @"_f=Mode: A",
            ["Enum_readonly_init"] = @"_f=Mode: B",
            ["Enum_readonly_noinit"] = @"_f=Mode: A",
            ["Enum_SerializeFieldHide_init"] = @"_f=Mode: B",
            ["Enum_SerializeFieldHide_noinit"] = @"_f=Mode: A",
            ["IntArray_private_init"] = @"_f=Int32[]: [1]",
            ["IntArray_private_noinit"] = @"_f=null",
            ["IntArray_public_init"] = @"_f=Int32[]: [1] [heap []]",
            ["IntArray_public_noinit"] = @"_f=null [heap []]",
            ["IntArray_SerializeField_init"] = @"_f=Int32[]: [1] [heap []]",
            ["IntArray_SerializeField_noinit"] = @"_f=null [heap []]",
            ["IntArray_NonSerializedPublic_init"] = @"_f=Int32[]: [1]",
            ["IntArray_NonSerializedPublic_noinit"] = @"_f=null",
            ["IntArray_HideInInspector_init"] = @"_f=Int32[]: [1] [heap []]",
            ["IntArray_HideInInspector_noinit"] = @"_f=null [heap []]",
            ["IntArray_SyncedPrivate_init"] = @"_f=Int32[]: [1]",
            ["IntArray_SyncedPrivate_noinit"] = @"_f=null",
            ["IntArray_SyncedPublic_init"] = @"_f=Int32[]: [1] [heap []]",
            ["IntArray_SyncedPublic_noinit"] = @"_f=null [heap []]",
            ["IntArray_protected_init"] = @"_f=Int32[]: [1]",
            ["IntArray_protected_noinit"] = @"_f=null",
            ["IntArray_internal_init"] = @"_f=Int32[]: [1]",
            ["IntArray_internal_noinit"] = @"_f=null",
            ["IntArray_readonly_init"] = @"_f=Int32[]: [1]",
            ["IntArray_readonly_noinit"] = @"_f=null",
            ["IntArray_SerializeFieldHide_init"] = @"_f=Int32[]: [1] [heap []]",
            ["IntArray_SerializeFieldHide_noinit"] = @"_f=null [heap []]",
        };

        private static readonly (string Key, string Source, string Expected)[] Initializers =
        {
            ("I1_ListFromAStaticMethod", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class SUser : UdonSharpBehaviour
{
    private List<int> _l = Make(3);
    private static List<int> Make(int n) { var l = new List<int>(); for (int i = 0; i < n; i++) l.Add(i); return l; }
    private void Start() { Debug.Log(_l.Count); }
}
", @"_l=DataList: Count=3"),
            ("I2_ListFromLinq", @"using System.Collections.Generic; using System.Linq; using UdonSharp; using UnityEngine;
public class SUser : UdonSharpBehaviour
{
    private List<int> _l = new List<int> { 3, 1, 2 }.Where(x => x > 1).OrderBy(x => x).ToList();
    private void Start() { Debug.Log(_l.Count); }
}
", @"ERR:LINQ は、フィールドの初期化子の中では未対応"),
            ("I3_PlainClassWhoseConstructorUsesAListAndATuple", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class Bag { public List<int> Items = new List<int> { 1 }; public (int, string) Pair; public Bag(int n) { Items.Add(n); Pair = (n, ""x""); } public int Count() { return Items.Count + Pair.Item1; } }
public class SUser : UdonSharpBehaviour
{
    private Bag _b = new Bag(5);
    private void Start() { Debug.Log(_b.Count()); }
}
", @"_b=Object[]: [""Bag"", 0, VRC.SDK3.Data.DataList, [""__Tuple_N"", 0, 5, ""x""]]"),
            ("I4_DelegateFromAStaticMethodGroup", @"using UdonSharp; using UnityEngine;
public delegate int Calc(int x);
public class SUser : UdonSharpBehaviour
{
    private Calc _c = Twice;
    private static int Twice(int x) { return x * 2; }
    private void Start() { Debug.Log(_c(2)); }
}
", @"ERR:フィールドの初期化子の中でデリゲートを作ることは"),
            ("I5_TupleFromAStaticMethod", @"using UdonSharp; using UnityEngine;
public class SUser : UdonSharpBehaviour
{
    private (int a, string b) _t = Make();
    private static (int, string) Make() { return (1, $""v{2}""); }
    private void Start() { Debug.Log(_t.a + _t.b); }
}
", @"_t=Object[]: [""__Tuple_N"", 0, 1, ""v2""]"),
            ("I6_DictionaryOfPlainClassValues", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class Thing { public int V; public Thing(int v) { V = v; } }
public class SUser : UdonSharpBehaviour
{
    private Dictionary<string, Thing> _d = new Dictionary<string, Thing> { { ""a"", new Thing(1) }, { ""b"", new Thing(2) } };
    private void Start() { Debug.Log(_d[""a""].V); }
}
", @"_d=DataDictionary: Count=2"),
            ("I7_InterfaceArrayWithTwoImplementers", @"using UdonSharp; using UnityEngine;
public interface IShape { int Area(); }
public class Square : IShape { public int Area() { return 4; } }
public class Circle : IShape { public int Area() { return 3; } }
public class SUser : UdonSharpBehaviour
{
    private IShape[] _s = { new Square(), new Circle() };
    private void Start() { foreach (var s in _s) Debug.Log(s.Area()); }
}
", @"_s=Object[]: [[""Square"", 1], [""Circle"", 0]]"),
            ("I8_FieldInitializerInAPlainClassUsedFromABehaviour", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class Holder { public List<int> L = new List<int> { 1, 2 }; public Dictionary<int, string> D = new Dictionary<int, string> { { 1, ""a"" } }; public (int, int) T = (1, 2); }
public class SUser : UdonSharpBehaviour
{
    private Holder _h = new Holder();
    private void Start() { Debug.Log(_h.L.Count + _h.D.Count + _h.T.Item2); }
}
", @"_h=Object[]: [""Holder"", 0, VRC.SDK3.Data.DataList, VRC.SDK3.Data.DataDictionary, [""__Tuple_N"", 0, 1, 2]]"),
            ("I9_ProtectedListInAnAbstractBaseBehaviour", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public abstract class SBase : UdonSharpBehaviour { protected List<int> _l = new List<int> { 1, 2 }; protected (int, int) _t = (3, 4); }
public class SUser : SBase
{
    private void Start() { Debug.Log(_l.Count + _t.Item1); }
}
", @""),
            ("I10_NestedGeneric", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class Box<T> { public T V; public Box(T v) { V = v; } }
public class SUser : UdonSharpBehaviour
{
    private Box<List<int>> _b = new Box<List<int>>(new List<int> { 1 });
    private void Start() { Debug.Log(_b.V.Count); }
}
", @"_b=Object[]: [""Box__System_Collections_Generic_List_int_"", 0, VRC.SDK3.Data.DataList]"),
            ("I11_ConstAndStaticReadonlyInInitializers", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class SUser : UdonSharpBehaviour
{
    private const int N = 3;
    private List<int> _l = new List<int> { N, N * 2 };
    private (int, int) _t = (N, N + 1);
    private void Start() { Debug.Log(_l.Count + _t.Item2); }
}
", @"_l=DataList: Count=2; _t=Object[]: [""__Tuple_N"", 0, 3, 4]"),
            ("I12_AnonymousTypeAndLambdaInAFieldInitializer", @"using System; using UdonSharp; using UnityEngine;
public class SUser : UdonSharpBehaviour
{
    private Func<int, int> _f = x => { var a = new { V = x }; return a.V + 1; };
    private void Start() { Debug.Log(_f(1)); }
}
", @"ERR:フィールドの初期化子の中でラムダをデリゲートに入"),
            ("I13_ListOfTuplesAndListOfLists", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class SUser : UdonSharpBehaviour
{
    private List<(int, string)> _a = new List<(int, string)> { (1, ""a"") };
    private List<List<int>> _b = new List<List<int>> { new List<int> { 1 } };
    private void Start() { Debug.Log(_a[0].Item2 + _b[0][0]); }
}
", @"_a=DataList: Count=1; _b=DataList: Count=1"),
            ("I14_UdonsyncedPrimitiveBesideLoweredFields", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class SUser : UdonSharpBehaviour
{
    [UdonSynced] public int Score;
    [UdonSynced] private string _name;
    private List<int> _l = new List<int> { 1 };
    private (int, int) _t = (1, 2);
    public override void OnDeserialization() { Debug.Log(Score + _name + _l.Count + _t.Item1); }
}
", @"Score=Int32: 0; _l=DataList: Count=1; _name=null [heap """"]; _t=Object[]: [""__Tuple_N"", 0, 1, 2]"),
            ("I15_SerializedFieldsOfAUserBehaviourTypeAndAGameobjectBesideLoweredFields", @"using System.Collections.Generic; using UdonSharp; using UnityEngine;
public class SUser : UdonSharpBehaviour
{
    public SUser Other;
    [SerializeField] private GameObject _go;
    public int[] Numbers = { 1, 2 };
    public string Label = ""x"";
    private List<int> _l = new List<int> { 1 };
    private void Start() { Debug.Log(Numbers.Length + Label + _l.Count + (Other == null) + (_go == null)); }
}
", @"Label=String: ""x"" [heap """"]; Numbers=Int32[]: [1, 2] [heap []]; Other=null; _go=null; _l=DataList: Count=1"),
        };

        private static string Source(string type, string init, string use, string modifiers, string key, bool withInit)
        {
            string sync = key.StartsWith("Synced") ? "[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)] " : "";
            string decl = $"{modifiers} {type} _f" + (withInit ? $" = {init};" : ";");
            string condition = type == "(int, string)" || type == "Mode" ? "true" : "_f != null";
            return Prelude + sync + "public class SUser : UdonSharpBehaviour\n{\n    " + decl + "\n    private void Start() { if (" + condition + ") Debug.Log(" + use + "); }\n}\n";
        }

        public static IEnumerable<TestCaseData> MatrixCases =>
            from t in Types
            from m in Modifiers
            from withInit in new[] { true, false }
            let name = $"{t.Key}_{m.Key}_{(withInit ? "init" : "noinit")}"
            select new TestCaseData(Source(t.Type, t.Init, t.Use, m.Modifiers, m.Key, withInit), Expected[name]).SetName(name);

        public static IEnumerable<TestCaseData> InitializerCases =>
            Initializers.Select(i => new TestCaseData(i.Source, i.Expected).SetName(i.Key));

        [TestCaseSource(nameof(MatrixCases))]
        public void FieldForm(string source, string expected) => Check(source, expected);

        [TestCaseSource(nameof(InitializerCases))]
        public void FieldInitializer(string source, string expected) => Check(source, expected);

        private static void Check(string source, string expected)
        {
            if (!PassesInTheBatch(source, expected))
                CheckAlone(source, expected);
        }

        private static void CheckAlone(string source, string expected)
        {
            CompileResult r = UdonSharpTestCompiler.Compile(new TestSource("SUser.cs", source));
            List<string> errors = r.Diagnostics.Where(d => d.StartsWith("Error")).ToList();
            if (expected.StartsWith("ERR:"))
            {
                Assert.That(errors.Any(e => e.Contains(expected.Substring(4))), string.Join("\n", r.Diagnostics));
                return;
            }

            Assert.That(errors, Is.Empty, string.Join("\n", r.Diagnostics));
            ProgramResult program = r["SUser"];
            Assert.That(program.FieldInitializerException, Is.Null);
            Assert.That(Actual(program), Is.EqualTo(expected));
        }

        private static string Actual(ProgramResult program)
        {
            string actual = string.Join("; ", program.FieldValues.Where(kv => !kv.Key.StartsWith("__"))
                .Select(kv => kv.Key + "=" + kv.Value + (program.HeapDefaults.TryGetValue(kv.Key, out string heap) ? " [heap " + heap + "]" : "")));
            return Regex.Replace(Regex.Replace(actual, @"SfCase\d+\.", ""), @"__Tuple_\d+", "__Tuple_N");
        }

        // ---- まとめてコンパイルする（#297） ----
        // 1 マスごとに 1 回コンパイルすると、389 マスで 7 分ほどかかる。最初のマスで、全部のマスをマスごとに namespace で包んで別のフォルダーの SUser.cs にし（ルートのプログラムはファイル名と同じ名前のクラス）、
        // 値を見るマスとエラーを見るマスに分けてまとめてコンパイルする（エラーがあると、ほかのマスのプログラムができないので分ける）。
        // エラーは、前の段でエラーがあるとあとの段のエラーが出ないので、見つかったマスを抜いて、まとめてコンパイルし直す（1 回で 3 マス未満になったらやめる）。
        // まとめた結果で期待どおりのマスだけを通ったとし、合わないマス（値が違う・エラーが見つからない・値を見る側にエラーがある）は、
        // 今までどおり 1 つだけでコンパイルして確かめる。失敗のメッセージは、いつも 1 つだけでコンパイルしたもの

        private static Dictionary<string, int> _index;
        private static CompileResult _values;
        private static HashSet<int> _errorsFound;

        [OneTimeSetUp]
        public void ClearBatches()
        {
            _index = null;
            _values = null;
            _errorsFound = null;
        }

        private static bool PassesInTheBatch(string source, string expected)
        {
            if (_index == null)
                CompileBatches();
            if (!_index.TryGetValue(source, out int i))
                return false;
            if (expected.StartsWith("ERR:"))
                return _errorsFound.Contains(i);
            if (_values.HasErrors)
                return false;
            ProgramResult program = _values.Programs.FirstOrDefault(p => p.TypeName == "SfCase" + i + ".SUser");
            return program != null && program.FieldInitializerException == null && Actual(program) == expected;
        }

        private static void CompileBatches()
        {
            _index = new Dictionary<string, int>();
            _errorsFound = new HashSet<int>();
            var values = new List<TestSource>();
            var errors = new List<(int Index, string Message, TestSource Source)>();
            foreach (TestCaseData c in MatrixCases.Concat(InitializerCases))
            {
                string source = (string)c.Arguments[0];
                string expected = (string)c.Arguments[1];
                if (_index.ContainsKey(source))
                    continue;
                int i = _index.Count;
                _index[source] = i;
                var file = new TestSource("SfCase" + i + "/SUser.cs", TestBatching.InNamespace(source, "SfCase" + i));
                if (expected.StartsWith("ERR:"))
                    errors.Add((i, expected.Substring(4), file));
                else
                    values.Add(file);
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _values = UdonSharpTestCompiler.Compile(values.ToArray());
            int rounds = 0;
            while (errors.Count > 0)
            {
                rounds++;
                List<string> found = UdonSharpTestCompiler.Compile(errors.Select(e => e.Source).ToArray()).Diagnostics.Where(d => d.StartsWith("Error")).ToList();
                var hit = errors.Where(e => found.Any(d => d.Replace('\\', '/').Contains("/SfCase" + e.Index + "/SUser.cs(") && d.Contains(e.Message))).ToList();
                if (hit.Count == 0)
                    break;
                foreach (var e in hit)
                    _errorsFound.Add(e.Index);
                errors = errors.Except(hit).ToList();
                // 1 回で数マスしか見つからなくなったら、まとめ直すより 1 つずつのほうが速い
                if (hit.Count < 3)
                    break;
            }
            TestContext.Progress.WriteLine($"[SerializationForm] 値 {values.Count}・エラー {_errorsFound.Count + errors.Count} マスをまとめて {watch.ElapsedMilliseconds} ms" +
                $"（値の側のエラー {_values.Diagnostics.Count(d => d.StartsWith("Error"))}、エラーは {rounds} 回で、見つからない {errors.Count}）");
        }
    }
}
