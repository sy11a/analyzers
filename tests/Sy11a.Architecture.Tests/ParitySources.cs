using System.Globalization;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Sources that exercise the code paths of the metrics: control flow, members, inheritance, coupling.
/// </summary>
internal static class ParitySources
{
    public const string Flow = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Linq;

        namespace Parity.Flow
        {
            public class Branches
            {
                public int IfElse(int a, int b)
                {
                    if (a > 0) { return 1; }
                    else if (b > 0) { return 2; }
                    else { return 3; }
                }

                public string SwitchStatement(int a)
                {
                    switch (a)
                    {
                        case 0: return "zero";
                        case 1:
                        case 2: return "small";
                        case int n when n > 100: return "big";
                        default: return "other";
                    }
                }

                public string SwitchExpression(object? o) => o switch
                {
                    int i when i > 0 => "positive",
                    int => "int",
                    string { Length: > 3 } => "long string",
                    string => "string",
                    null => "null",
                    _ => "other",
                };

                public int Loops(int[] items)
                {
                    int total = 0;
                    for (int i = 0; i < items.Length; i++) { total += items[i]; }
                    foreach (int item in items) { if (item < 0) { continue; } total += item; }
                    while (total > 1000) { total /= 2; }
                    do { total++; } while (total < 10);
                    return total;
                }

                public bool Logic(bool a, bool b, bool c) => (a && b) || (!a && c) || (b && c);

                public int Ternary(int a) => a > 0 ? (a > 10 ? 2 : 1) : 0;

                public string Coalesce(string? a, string? b) => a ?? b ?? "none";

                public int? ConditionalAccess(List<string>? list) => list?.Count;

                public int Catch(string text)
                {
                    try { return int.Parse(text); }
                    catch (FormatException) { return -1; }
                    catch (OverflowException) when (text.Length > 3) { return -2; }
                    finally { Console.Write("done"); }
                }

                public string Patterns(object? o)
                {
                    if (o is string s && s.Length > 0) { return s; }
                    if (o is int and > 5) { return "big"; }
                    if (o is not null and not string) { return "other"; }
                    return "";
                }

                public int Lambdas(IEnumerable<int> xs)
                {
                    Func<int, int> twice = x => x * 2;
                    int Local(int y) { if (y > 3) { return y; } return -y; }
                    return xs.Where(x => x > 0 && x < 10).Select(twice).Sum() + Local(2);
                }
            }
        }
        """;

    public const string Members = """
        #nullable enable
        using System;
        using System.Collections.Generic;

        namespace Parity.Members
        {
            [AttributeUsage(AttributeTargets.All)]
            public sealed class MarkAttribute : Attribute
            {
                public MarkAttribute(string name) { Name = name; }

                public string Name { get; }
            }

            public interface IShape
            {
                double Area { get; }

                event EventHandler? Changed;
            }

            [Mark("circle")]
            public class Circle : IShape
            {
                private static readonly Dictionary<string, int> _cache = new() { ["a"] = 1, ["b"] = 2 };
                private readonly List<double> _history = new List<double>(capacity: 4);
                private double _radius = Math.PI > 3 ? 1.0 : 2.0;

                public const int Sides = 0;

                public event EventHandler? Changed;

                [Mark("ctor")]
                public Circle() { }

                public Circle(double radius) : this() { _radius = radius; }

                static Circle() { _cache["c"] = 3; }

                public double Radius
                {
                    get { return _radius; }
                    set
                    {
                        if (value < 0) { throw new ArgumentOutOfRangeException(nameof(value)); }
                        _radius = value;
                        Changed?.Invoke(this, EventArgs.Empty);
                    }
                }

                public double Area => Math.PI * _radius * _radius;

                public string Label { get; init; } = "circle";

                public event EventHandler Custom
                {
                    add { Changed += value; }
                    remove { Changed -= value; }
                }

                public int this[int i]
                {
                    get => (int)_history[i];
                    set => _history[i] = value;
                }

                public static Circle operator +(Circle a, Circle b) => new Circle(a._radius + b._radius);

                ~Circle() { }
            }

            public enum Color { Red, Green = 2, Blue }

            public struct Point
            {
                public int X;
                public int Y;

                public Point(int x, int y) { X = x; Y = y; }
            }

            public delegate int Callback(string s);
        }
        """;

    public const string Inheritance = """
        using System;
        using System.Collections.Generic;
        using System.Linq;

        namespace Parity.Inheritance
        {
            public class L0 { }
            public class L1 : L0 { }
            public class L2 : L1 { }
            public class L3 : L2 { }
            public class L4 : L3 { }
            public class L5 : L4 { }
            public class L6 : L5 { }
            public class L7 : L6 { }

            public class SysEx0 : ApplicationException { }
            public class SysEx1 : SysEx0 { }
            public class SysEx2 : SysEx1 { }
            public class SysEx3 : SysEx2 { }
            public class SysEx4 : SysEx3 { }
            public class SysEx5 : SysEx4 { }
            public class SysEx6 : SysEx5 { }

            public abstract class Base<T>
            {
                public abstract T Make();
            }

            public class Impl : Base<string>
            {
                public override string Make() => "x";
            }

            public class Gen<TKey, TValue> where TKey : notnull
            {
                private readonly Dictionary<TKey, List<TValue>> _map = new();

                public void Add(TKey key, TValue value)
                {
                    if (!_map.TryGetValue(key, out List<TValue>? list)) { list = new List<TValue>(); _map[key] = list; }
                    list.Add(value);
                }

                public IEnumerable<TValue> Get(TKey key) => _map.TryGetValue(key, out List<TValue>? list) ? list : Enumerable.Empty<TValue>();
            }

            public interface IA { }
            public interface IB : IA { }
            public class UsesInterfaces : IB { }
        }
        """;

    /// <summary>
    /// Twelve small types spread over three namespaces, and one type and one method coupled to all of them.
    /// </summary>
    public static string Coupling()
    {
        IEnumerable<string> dependencies = Enumerable.Range(0, 12)
            .Select(i => string.Create(CultureInfo.InvariantCulture, $"namespace Parity.Coupling.Ns{i % 3} {{ public class Dep{i} {{ public int Value; }} }}"));

        string parameters = string.Join(", ", Enumerable.Range(0, 12).Select(i => string.Create(CultureInfo.InvariantCulture, $"Parity.Coupling.Ns{i % 3}.Dep{i} p{i}")));
        string fields = string.Concat(Enumerable.Range(0, 6).Select(i => string.Create(CultureInfo.InvariantCulture, $"public Parity.Coupling.Ns{i % 3}.Dep{i} F{i};")));

        return $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text;

            {{string.Join('\n', dependencies)}}

            namespace Parity.Coupling
            {
                public class Coupled
                {
                    {{fields}}
                    public Dictionary<string, List<int>> Map = new();

                    public object Use({{parameters}})
                    {
                        StringBuilder builder = new StringBuilder();
                        HashSet<Version> versions = new HashSet<Version>();
                        Queue<Uri> uris = new Queue<Uri>();
                        Lazy<Guid> guid = new Lazy<Guid>(() => Guid.NewGuid());
                        Tuple<TimeSpan, DateTime> pair = Tuple.Create(TimeSpan.Zero, DateTime.UtcNow);
                        Console.WriteLine(Math.Max(1, Convert.ToInt32(builder.Length)));
                        return new { versions, uris, guid, pair, p0, p11 };
                    }
                }
            }
            """;
    }

    /// <summary>
    /// Generic types seen first with a primitive argument and then with a user type: the arguments still couple.
    /// </summary>
    public const string GenericCoupling = """
        using System.Collections.Generic;

        namespace Parity.GenericCoupling
        {
            public class Foo { }
            public class Bar { }
            public class Baz { }

            public class Uses
            {
                public int Method()
                {
                    List<int> ints = new List<int>();
                    List<Foo> foos = new List<Foo>();
                    Dictionary<string, int> byInt = new Dictionary<string, int>();
                    Dictionary<string, Bar> byBar = new Dictionary<string, Bar>();
                    List<List<int>> nestedInts = new List<List<int>>();
                    List<List<Baz>> nested = new List<List<Baz>>();
                    return ints.Count + foos.Count + byInt.Count + byBar.Count + nestedInts.Count + nested.Count;
                }
            }
        }
        """;

    /// <summary>
    /// Classes whose chain of base types goes through metadata types of <c>System</c> and its sub-namespaces.
    /// </summary>
    public const string SystemBases = """
        using System;
        using System.Collections.ObjectModel;
        using System.IO;

        namespace Parity.SystemBases
        {
            public class NotFound : FileNotFoundException { }
            public class Items : Collection<int> { }

            public class Chain0 : FileNotFoundException { }
            public class Chain1 : Chain0 { }
            public class Chain2 : Chain1 { }
            public class Chain3 : Chain2 { }
            public class Chain4 : Chain3 { }
            public class Chain5 : Chain4 { }
            public class Chain6 : Chain5 { }
            public class Chain7 : Chain6 { }

            public class ItemsChain0 : Collection<string> { }
            public class ItemsChain1 : ItemsChain0 { }
            public class ItemsChain2 : ItemsChain1 { }
            public class ItemsChain3 : ItemsChain2 { }
            public class ItemsChain4 : ItemsChain3 { }
            public class ItemsChain5 : ItemsChain4 { }
            public class ItemsChain6 : ItemsChain5 { }
        }
        """;

    /// <summary>
    /// A <c>CompilerGeneratedAttribute</c> declared by the source itself, used on a type and on a method.
    /// </summary>
    public const string PolyfilledCompilerGenerated = """
        namespace System.Runtime.CompilerServices
        {
            internal sealed class CompilerGeneratedAttribute : System.Attribute { }
        }

        namespace Parity.Polyfill
        {
            [System.Runtime.CompilerServices.CompilerGenerated]
            public class Generated
            {
                public int Plain(int a) { if (a > 0) { return 1; } return 0; }
            }

            public class Mixed
            {
                [System.Runtime.CompilerServices.CompilerGenerated]
                public int Marked(int a) { if (a > 0) { return 1; } return 0; }

                public int Unmarked(int a) { if (a > 0) { return 1; } return 0; }
            }
        }
        """;

    /// <summary>
    /// A method returning a <c>[CompilerGenerated]</c> type, one returning a <c>[GeneratedCode]</c> type and one returning
    /// an ordinary type: only the last one couples. Used by a value test, not by the parity ones.
    /// </summary>
    public const string GeneratedTypes = """
        namespace Parity.GeneratedTypes
        {
            [System.Runtime.CompilerServices.CompilerGenerated]
            public class MarkedType { }

            [System.CodeDom.Compiler.GeneratedCode("x", "1")]
            public class EmittedType { }

            public class OrdinaryType { }

            public class FilterUser
            {
                public MarkedType GetMarked() { return null; }

                public EmittedType GetEmitted() { return null; }

                public OrdinaryType GetOrdinary() { return null; }
            }
        }
        """;

    /// <summary>
    /// The <c>[CompilerGenerated]</c> half of <see cref="GeneratedTypes"/>. The <c>[GeneratedCode]</c> half is not part of the
    /// parity sources: the analyzer driver does not run the rules on a symbol marked so, whereas <c>Sy11a.Metrics</c> still
    /// measures it, so the symbol itself would differ for a reason that has nothing to do with the values.
    /// </summary>
    public const string CompilerGeneratedTypes = """
        namespace Parity.CompilerGeneratedTypes
        {
            [System.Runtime.CompilerServices.CompilerGenerated]
            public class MarkedType { }

            public class OrdinaryType { }

            public class FilterUser
            {
                public MarkedType GetMarked() { return null; }

                public OrdinaryType GetOrdinary() { return null; }
            }
        }
        """;

    public static string[] All() => [Flow, Members, Inheritance, Coupling(), GenericCoupling, SystemBases, PolyfilledCompilerGenerated, CompilerGeneratedTypes];
}
