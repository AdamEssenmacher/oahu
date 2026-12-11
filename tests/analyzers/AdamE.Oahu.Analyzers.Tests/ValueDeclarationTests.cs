using System.Collections.Immutable;
using System.Globalization;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Xunit;
using static AdamE.Oahu.Analyzers.Tests.ContractAnalyzerTests;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules for the declarations of the records, unions and enums a contract uses, as the analyzer reports them.
/// </summary>
public sealed class ValueDeclarationTests
{
    internal static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    // The field keyword is a preview feature of the compiler the tests run.
    internal static readonly CSharpParseOptions Parse = new(LanguageVersion.Preview);

    internal const string Valid = """
        using System;
        using AdamE.Oahu;

        namespace Values;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<Order> Order { get; }
            IOahuState<Shape> Shape { get; }
            IOahuState<Level> Level { get; }
        }

        public sealed record Order(string Id, int Count)
        {
            public bool Big => Count > 10;
        }

        public abstract record Shape(string Label)
        {
            public abstract double Area { get; }

            public sealed record Circle(string Label, double Radius) : Shape(Label)
            {
                public override double Area => Math.PI * Radius * Radius;
            }

            public sealed record Square(string Label, double Side) : Shape(Label)
            {
                public override double Area => Side * Side;
            }
        }

        public enum Level
        {
            Low,
            High,
        }
        """;

    [Fact]
    public async Task Values_that_keep_the_rules_have_no_diagnostic()
    {
        Assert.Empty(await Diagnostics(Valid));
    }

    // Each case gives its edits as pairs: a text of the valid contract, then what replaces it.
    public static TheoryData<string, string[], string[]> Broken => new()
    {
        { "a setter", ["public bool Big => Count > 10;", "public int Twice { get => Count * 2; set { } }"], ["OAHU001 Twice"] },
        { "a private setter", ["public bool Big => Count > 10;", "public int Twice { get => Count * 2; private set { } }"], ["OAHU001 Twice"] },
        { "an internal setter", ["public bool Big => Count > 10;", "public int Twice { get => Count * 2; internal set { } }"], ["OAHU001 Twice"] },
        { "an indexer with a setter", ["public bool Big => Count > 10;", "public int this[int index] { get => Count + index; set { } }"], ["OAHU001 this"] },
        { "a setter on a union", ["public abstract double Area { get; }", "public abstract double Area { get; }\n    public int Sides { get => 0; set { } }"], ["OAHU001 Sides"] },
        { "an init accessor on a computed property", ["public bool Big => Count > 10;", "public int Twice { get => Count * 2; init { } }"], ["OAHU002 Twice"] },
        { "a record struct that is not readonly", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Point> Point { get; }", "public enum Level", "public record struct Point(int X);\n\npublic enum Level"], ["OAHU003 Point"] },
        { "a readonly record struct, which keeps the rules", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Point> Point { get; }", "public enum Level", "public readonly record struct Point(int X);\n\npublic enum Level"], [] },
        { "a generic record", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Box<int>> Boxed { get; }", "public enum Level", "public sealed record Box<T>(T Value);\n\npublic enum Level"], ["OAHU023 Box"] },
        { "a generic case", ["public sealed record Square(", "public sealed record Generic<T>(string Label) : Shape(Label) { public override double Area => 0; }\n\n    public sealed record Square("], ["OAHU023 Generic"] },
        { "a generic case beside a case with a field no value has", ["public sealed record Square(", "public sealed record Generic<T>(string Label) : Shape(Label) { public override double Area => 0; }\n\n    public sealed record Odd(string Label, float Ratio) : Shape(Label) { public override double Area => 0; }\n\n    public sealed record Square("], ["OAHU019 Ratio", "OAHU023 Generic"] },
        { "a record nested as protected internal", ["public interface IScreen", "internal interface IScreen", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Outer.Deep> Deep { get; }", "public enum Level", "public class Outer { protected internal sealed record Deep(int X); }\n\npublic enum Level"], ["OAHU024 Deep"] },
        { "a stored property", ["public bool Big => Count > 10;", "public bool Big { get; } = true;"], ["OAHU025 Big"] },
        { "a property that stores through the field keyword", ["public bool Big => Count > 10;", "public bool Big { get => field; } = true;"], ["OAHU025 Big"] },
        { "a property whose getter keeps a value in its field", ["public bool Big => Count > 10;", "public bool Big => field = Count > 10;"], ["OAHU025 Big"] },
        { "a field", ["public bool Big => Count > 10;", "public int Extra = 1;"], ["OAHU025 Extra"] },
        { "a private field", ["public bool Big => Count > 10;", "private readonly int _extra = 1;\n    public bool Big => Count > _extra;"], ["OAHU025 _extra"] },
        { "a private stored property", ["public bool Big => Count > 10;", "private int Extra { get; } = 1;\n    public bool Big => Count > Extra;"], ["OAHU025 Extra"] },
        { "a private field of a record struct", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Point> Point { get; }", "public enum Level", "public readonly record struct Point(int X)\n{\n    private readonly int _extra = 1;\n\n    public bool Big => X > _extra;\n}\n\npublic enum Level"], ["OAHU025 _extra"] },
        { "a private stored property of a record struct", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Point> Point { get; }", "public enum Level", "public readonly record struct Point(int X)\n{\n    private int Extra { get; } = 1;\n\n    public bool Big => X > Extra;\n}\n\npublic enum Level"], ["OAHU025 Extra"] },
        { "an internal field", ["public bool Big => Count > 10;", "internal readonly int Extra = 1;"], ["OAHU025 Extra"] },
        { "an internal stored property", ["public bool Big => Count > 10;", "internal int Extra { get; } = 1;"], ["OAHU025 Extra"] },
        { "a private protected field of a union", ["public abstract double Area { get; }", "private protected readonly int Extra = 1;\n    public abstract double Area { get; }"], ["OAHU025 Extra"] },
        { "a protected stored property of a union", ["public abstract double Area { get; }", "protected int Extra { get; } = 1;\n    public abstract double Area { get; }"], ["OAHU025 Extra"] },
        { "a stored property whose init accessor has a body", ["public bool Big => Count > 10;", "public int Extra { get; init => field = value; }"], ["OAHU002 Extra", "OAHU025 Extra"] },
        { "a stored property with an internal init accessor", ["public bool Big => Count > 10;", "public int Extra { get; internal init; } = 1;"], ["OAHU002 Extra", "OAHU025 Extra"] },
        { "a stored property with an internal getter", ["public bool Big => Count > 10;", "public int Extra { internal get; init; } = 1;"], ["OAHU002 Extra", "OAHU025 Extra"] },
        { "a private setter on a record struct", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Point> Point { get; }", "public enum Level", "public readonly record struct Point(int X)\n{\n    public int Twice { get => X * 2; private set { } }\n}\n\npublic enum Level"], ["OAHU001 Twice"] },
        { "a private field-like event", ["public bool Big => Count > 10;", "private event Action? Changed;\n    public bool Big => Changed is null;"], ["OAHU025 Changed"] },
        { "a setter that implements an interface's explicitly", ["public sealed record Order(string Id, int Count)", "public interface IHasName { string Name { get; set; } }\n\npublic sealed record Order(string Id, int Count) : IHasName", "public bool Big => Count > 10;", "string IHasName.Name { get => Id; set { } }"], ["OAHU001 Name"] },
        { "a stored property that implements an interface's explicitly", ["public sealed record Order(string Id, int Count)", "public interface IHasName { string Name { get; } }\n\npublic sealed record Order(string Id, int Count) : IHasName", "public bool Big => Count > 10;", "string IHasName.Name { get; } = \"\";"], ["OAHU025 Name"] },
        { "a field-like event that is private, beside one that implements an interface's explicitly", ["public sealed record Order(string Id, int Count)", "public interface IHasEvent { event Action? Changed; }\n\npublic sealed record Order(string Id, int Count) : IHasEvent", "public bool Big => Count > 10;", "private event Action? Hidden;\n    event Action? IHasEvent.Changed { add => Hidden += value; remove => Hidden -= value; }"], ["OAHU025 Hidden"] },
        { "an indexer with a private setter", ["public bool Big => Count > 10;", "public int this[int index] { get => index; private set { } }"], ["OAHU001 this"] },
        { "a union's positional property redeclared as abstract", ["public abstract double Area { get; }", "public abstract string Label { get; init; }\n\n    public abstract double Area { get; }"], ["OAHU002 Label"] },
        { "a redeclared positional property that is internal", ["public bool Big => Count > 10;", "internal string Id { get; init; } = Id;"], ["OAHU002 Id", "OAHU025 Id"] },
        { "a partial property with a body, which is allowed", ["public sealed record Order(string Id, int Count)", "public sealed partial record Order(string Id, int Count)", "public bool Big => Count > 10;", "public partial int Extra { get; }\n    public partial int Extra { get => Count * 2; }"], [] },
        { "a partial property that stores through the field keyword", ["public sealed record Order(string Id, int Count)", "public sealed partial record Order(string Id, int Count)", "public bool Big => Count > 10;", "public partial int Extra { get; }\n    public partial int Extra { get => field; }"], ["OAHU025 Extra"] },
        { "a case parameter named like an internal property it inherits", ["public abstract double Area { get; }", "internal string Extra => \"x\";\n    public abstract double Area { get; }", "public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, double Radius, string Extra) : Shape(Label)"], ["OAHU027 Extra"] },
        { "a case parameter named like a private property it inherits", ["public abstract double Area { get; }", "private string Extra => \"x\";\n    public abstract double Area { get; }", "public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, double Radius, string Extra) : Shape(Label)"], ["OAHU027 Extra"] },
        { "a private Deconstruct marked as the compiler's", ["public bool Big => Count > 10;", "[System.Runtime.CompilerServices.CompilerGenerated]\n    private void Deconstruct(out int count) => count = Count;"], ["OAHU028 Deconstruct"] },
        { "a field with a parameter's name", ["public bool Big => Count > 10;", "public string Id = Id;"], ["OAHU025 Id"] },
        { "a redeclared positional property", ["public bool Big => Count > 10;", "public string Id { get; init; } = Id;"], ["OAHU002 Id", "OAHU025 Id"] },
        { "a redeclared positional property with accessors of its own", ["public bool Big => Count > 10;", "public string Id { get => \"x\"; init { } }"], ["OAHU002 Id", "OAHU025 Id"] },
        { "a redeclared positional property that may be null", ["public bool Big => Count > 10;", "public string? Id { get; init; } = Id;"], ["OAHU002 Id", "OAHU025 Id"] },
        { "a redeclared positional property with a private setter", ["public bool Big => Count > 10;", "public string Id { get; private set; } = Id;"], ["OAHU001 Id", "OAHU025 Id"] },
        { "a case that hides its union's property", ["public override double Area => Side * Side;", "public override double Area => Side * Side;\n        public new string Label => \"x\";"], ["OAHU025 Label"] },
        { "a copy constructor of its own", ["public bool Big => Count > 10;", "private Order(Order other) { Id = other.Id; Count = other.Count; }"], ["OAHU026 Order"] },
        { "a constructor that takes the record by reference, which is allowed", ["public bool Big => Count > 10;", "public Order(ref Order other) : this(other.Id, other.Count) { }"], [] },
        { "a constructor that takes the record by in, which is allowed", ["public bool Big => Count > 10;", "public Order(in Order other) : this(other.Id, other.Count) { }"], [] },
        { "a positional parameter taken by in", ["public sealed record Order(string Id, int Count)", "public sealed record Order(string Id, in int Count)"], ["OAHU028 Count"] },
        { "a positional parameter taken by in beside a private constructor that takes it plainly", ["public sealed record Order(string Id, int Count)", "public sealed record Order(string Id, in int Count)", "public bool Big => Count > 10;", "private Order(string Id, int Count) : this(Id, in Count) { }"], ["OAHU028 Count"] },
        { "a positional parameter taken by ref readonly", ["public sealed record Order(string Id, int Count)", "public sealed record Order(ref readonly string Id, int Count)"], ["OAHU028 Id"] },
        { "a positional parameter taken by scoped in", ["public sealed record Order(string Id, int Count)", "public sealed record Order(string Id, scoped in int Count)"], ["OAHU028 Count"] },
        { "two positional parameters with modifiers", ["public sealed record Order(string Id, int Count)", "public sealed record Order(in string Id, ref readonly int Count)"], ["OAHU028 Count", "OAHU028 Id"] },
        { "a union's positional parameter taken by in", ["public abstract record Shape(string Label)", "public abstract record Shape(in string Label)"], ["OAHU028 Label"] },
        { "a case's positional parameter taken by in", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, in double Radius) : Shape(Label)"], ["OAHU028 Radius"] },
        { "a record struct's positional parameter taken by in", ["public sealed record Order(string Id, int Count)", "public readonly record struct Order(string Id, in int Count)"], ["OAHU028 Count"] },
        { "another constructor that takes the fields by in, which is allowed", ["public bool Big => Count > 10;", "public Order(in string Id, in int Count, bool other) : this(Id, Count) { }"], [] },
        { "a field-like event", ["public bool Big => Count > 10;", "public event Action? Changed;"], ["OAHU025 Changed"] },
        { "an event with accessors, which is allowed", ["public bool Big => Count > 10;", "public event Action? Changed { add { } remove { } }"], [] },
        { "a stored EqualityContract", ["public bool Big => Count > 10;", "private Type EqualityContract { get; } = typeof(Order);"], ["OAHU025 EqualityContract"] },
        { "a computed EqualityContract, which is allowed", ["public bool Big => Count > 10;", "private Type EqualityContract => typeof(Order);"], [] },
        { "a stored EqualityContract on a record struct", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Point> Point { get; }", "public enum Level", "public readonly record struct Point(int X)\n{\n    public Type EqualityContract { get; } = typeof(Point);\n}\n\npublic enum Level"], ["OAHU025 EqualityContract"] },
        { "a constructor of a higher overload resolution priority", ["public bool Big => Count > 10;", "public bool Big => Count > 10;\n\n    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]\n    public Order(string id, long count) : this(Id: id, Count: 0) { }"], ["OAHU028 Order"] },
        { "a private constructor of a higher overload resolution priority, which is allowed", ["public bool Big => Count > 10;", "public bool Big => Count > 10;\n\n    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]\n    private Order(string id, long count) : this(Id: id, Count: 0) { }"], [] },
        { "a constructor of a lower overload resolution priority, which is allowed", ["public bool Big => Count > 10;", "public bool Big => Count > 10;\n\n    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]\n    public Order(string id, long count) : this(Id: id, Count: 0) { }"], [] },
        { "a constructor of a higher overload resolution priority below that of the one that takes the fields, which is allowed", ["public enum Level", "public sealed record Marker\n{\n    [System.Runtime.CompilerServices.OverloadResolutionPriority(2)]\n    public Marker() { }\n\n    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]\n    public Marker(int x) { }\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], [] },
        { "a constructor of a higher overload resolution priority than the one that takes no fields", ["public enum Level", "public sealed record Marker\n{\n    public Marker() { }\n\n    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]\n    public Marker(int x = 0) { }\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Marker"] },
        { "a constructor that takes the fields by in at the same priority, which is allowed", ["public bool Big => Count > 10;", "public bool Big => Count > 10;\n\n    public Order(string Id, in int Count) : this(Id, Count + 0) { }"], [] },
        { "a union constructor of a higher overload resolution priority", ["public abstract double Area { get; }", "[System.Runtime.CompilerServices.OverloadResolutionPriority(1)]\n    protected Shape(object label) : this(Label: \"\") { }\n\n    public abstract double Area { get; }"], ["OAHU027 Shape"] },
        { "a private union constructor of a higher overload resolution priority", ["public abstract double Area { get; }", "[System.Runtime.CompilerServices.OverloadResolutionPriority(1)]\n    private Shape(object label) : this(Label: \"\") { }\n\n    public abstract double Area { get; }"], ["OAHU027 Shape"] },
        { "a record that is not sealed", ["public sealed record Order(", "public record Order("], ["OAHU027 Order"] },
        { "a record that derives from a record", ["public sealed record Order(string Id, int Count)", "public record Base(string Id);\n\npublic sealed record Order(string Id, int Count) : Base(Id)"], ["OAHU027 Order"] },
        { "a record nested in the record it derives from", ["public sealed record Order(string Id, int Count)", "public record Base(string Id) { public sealed record Inner(string Id) : Base(Id); }\n\npublic sealed record Order(string Id, int Count, Base.Inner Other)"], ["OAHU027 Inner"] },
        { "a union that derives from a record", ["public abstract record Shape(string Label)", "public abstract record Thing;\n\npublic abstract record Shape(string Label) : Thing"], ["OAHU027 Shape"] },
        { "a case that lacks its union's parameter", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(double Radius) : Shape(\"circle\")"], ["OAHU027 Circle"] },
        { "a case that passes a changed value", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, double Radius) : Shape(Label + \"!\")"], ["OAHU027 Circle"] },
        { "a case that passes a value with !", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, double Radius) : Shape(Label!)"], ["OAHU027 Circle"] },
        { "a case that passes another parameter", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, string Other, double Radius) : Shape(Other)"], ["OAHU027 Circle"] },
        { "a case that passes a parameter of another type", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string? Label, double Radius) : Shape(Label ?? \"\")"], ["OAHU027 Circle", "OAHU027 Circle"] },
        { "a record with no parameter list, which keeps the rules", ["public enum Level", "public sealed record Marker;\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], [] },
        { "a case parameter named like a property it inherits", ["public abstract double Area { get; }", "public abstract double Area { get; }\n    public string Kind => \"shape\";", "public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, string Kind, double Radius) : Shape(Label)"], ["OAHU027 Kind"] },
        { "a record with no parameter list and no constructor without parameters", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int x) { }\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Marker"] },
        { "a record with no parameter list and a private constructor without parameters", ["public enum Level", "public sealed record Marker\n{\n    private Marker() { }\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Marker"] },
        { "a Deconstruct of the primary constructor's parameters", ["public bool Big => Count > 10;", "public void Deconstruct(out string Id, out int Count) { Id = this.Id; Count = this.Count; }"], ["OAHU028 Deconstruct"] },
        { "a Deconstruct with renamed parameters", ["public bool Big => Count > 10;", "public void Deconstruct(out string id, out int count) { id = Id; count = Count; }"], ["OAHU028 Deconstruct"] },
        { "a Deconstruct that differs in nullability", ["public bool Big => Count > 10;", "public void Deconstruct(out string? Id, out int Count) { Id = this.Id; Count = this.Count; }"], ["OAHU028 Deconstruct"] },
        { "a Deconstruct marked as the compiler's", ["public bool Big => Count > 10;", "[System.Runtime.CompilerServices.CompilerGenerated]\n    public void Deconstruct(out int Length) { Length = Id.Length; }"], ["OAHU028 Deconstruct"] },
        { "a marked Deconstruct that gives a field the record has no member for", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int N) { }\n    [System.Runtime.CompilerServices.CompilerGenerated]\n    public void Deconstruct(out int N) => N = 0;\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Deconstruct", "OAHU028 Marker"] },
        { "a marked Deconstruct that gives a field whose property has another type", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int N) { }\n    public long N => 0;\n    [System.Runtime.CompilerServices.CompilerGenerated]\n    public void Deconstruct(out int N) => N = 0;\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Deconstruct", "OAHU028 Marker"] },
        { "a marked Deconstruct that gives a field whose property is protected", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int N) { }\n    protected int N => 0;\n    [System.Runtime.CompilerServices.CompilerGenerated]\n    public void Deconstruct(out int N) => N = 0;\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Deconstruct", "OAHU028 Marker"] },
        { "a marked Deconstruct that gives a field whose name is a method's", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int N) { }\n    public int N() => 0;\n    [System.Runtime.CompilerServices.CompilerGenerated]\n    public void Deconstruct(out int N) => N = 0;\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Deconstruct", "OAHU028 Marker"] },
        { "a marked Deconstruct that returns a value", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int N) { }\n    public int N => 0;\n    [System.Runtime.CompilerServices.CompilerGenerated]\n    public int Deconstruct(out int N) => N = 0;\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Deconstruct", "OAHU028 Marker"] },
        { "a marked Deconstruct that takes a field by ref", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int N) { }\n    public int N => 0;\n    [System.Runtime.CompilerServices.CompilerGenerated]\n    public void Deconstruct(ref int N) { }\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Deconstruct", "OAHU028 Marker"] },
        { "a marked Deconstruct that is generic", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int N) { }\n    public int N => 0;\n    [System.Runtime.CompilerServices.CompilerGenerated]\n    public void Deconstruct<T>(out int N) => N = 0;\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Deconstruct", "OAHU028 Marker"] },
        { "a marked Deconstruct that is protected", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int N) { }\n    public int N => 0;\n    [System.Runtime.CompilerServices.CompilerGenerated]\n    protected void Deconstruct(out int N) => N = 0;\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Deconstruct", "OAHU028 Marker"] },
        { "a Deconstruct of another constructor's parameters, which is allowed", ["public bool Big => Count > 10;", "public Order(int Count) : this(\"x\", Count) { }\n    public void Deconstruct(out int Count) { Count = this.Count; }"], [] },
        { "a union's Deconstruct of a case's constructor's parameters, which is allowed", ["public abstract double Area { get; }", "public abstract double Area { get; }\n    public void Deconstruct(out string Label, out double Radius) { Label = this.Label; Radius = 0; }"], [] },
        { "a record with no fields and a Deconstruct without parameters, which is allowed", ["public enum Level", "public sealed record Marker\n{\n    public void Deconstruct() { }\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], [] },
        { "a required member", ["public bool Big => Count > 10;", "public required int Extra { get => 1; init { } }"], ["OAHU002 Extra", "OAHU029 Extra"] },
        { "a union with no case", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Empty> Empty { get; }", "public enum Level", "public abstract record Empty;\n\npublic enum Level"], ["OAHU030 Empty"] },
        { "a case that is protected", ["public sealed record Square(", "protected sealed record Square("], ["OAHU024 Square"] },
        { "a case that is private", ["public sealed record Square(", "private sealed record Square("], ["OAHU024 Square"] },
        { "a case that is not sealed", ["public sealed record Square(", "public record Square("], ["OAHU030 Square"] },
        { "a record beside the union that derives from it", ["public enum Level", "public sealed record Outside(string Label) : Shape(Label) { public override double Area => 0; }\n\npublic enum Level"], ["OAHU030 Outside"] },
        { "a record nested deeper that derives from the union", ["public override double Area => Math.PI * Radius * Radius;", "public override double Area => Math.PI * Radius * Radius;\n\n        public sealed record Deep(string Label) : Shape(Label) { public override double Area => 0; }"], ["OAHU030 Deep"] },
        { "a case in another declaration of the union", ["public abstract record Shape(string Label)", "public abstract partial record Shape\n{\n    public sealed record Triangle(string Label) : Shape(Label) { public override double Area => 0; }\n}\n\npublic abstract partial record Shape(string Label)"], ["OAHU031 Triangle"] },
        { "a case in another declaration of a union with no parameter list", ["public enum Level", "public abstract partial record Mode\n{\n    public sealed record Auto : Mode;\n}\n\npublic abstract partial record Mode\n{\n    public sealed record On : Mode;\n    public sealed record Off : Mode;\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Mode> Mode { get; }"], ["OAHU031 Auto", "OAHU031 Off", "OAHU031 On"] },
        { "a case declared in two parts", ["public sealed record Square(string Label, double Side) : Shape(Label)", "public sealed partial record Square { public double Twice => Side * 2; }\n\n    public sealed partial record Square(string Label, double Side) : Shape(Label)"], ["OAHU031 Square"] },
        { "an enum with no member", ["public enum Level\n{\n    Low,\n    High,\n}", "public enum Level\n{\n}"], ["OAHU032 Level"] },
        { "an enum with [Flags]", ["public enum Level", "[Flags]\npublic enum Level"], ["OAHU032 Level"] },
        { "two enum members with one number", ["    Low,\n    High,", "    Low = 1,\n    High = 1,"], ["OAHU032 High"] },
        { "two enum members with equal names", ["    Low,\n    High,", "    Low,\n    LOW,"], ["OAHU032 LOW"] },
        { "an enum member with the number and the name of another", ["    Low,\n    High,", "    Low = 1,\n    LOW = 1,"], ["OAHU032 LOW", "OAHU032 LOW"] },
        { "two fields with names that differ in case", ["public sealed record Order(string Id, int Count)", "public sealed record Order(string Id, int Count, int count)"], ["OAHU033 count"] },
        { "two fields with names that differ in underscores", ["public sealed record Order(string Id, int Count)", "public sealed record Order(string Id, int Count, string I_d)"], ["OAHU033 I_d"] },
    };

    // Each broken contract, by what it breaks, for the tests that read it another way.
    internal static IEnumerable<(string What, string Source)> BrokenSources =>
        Broken.Select(row => (row.Data.Item1, Edited(row.Data.Item1, row.Data.Item2)));

    private static string Edited(string what, string[] edits)
    {
        var source = Valid;
        for (var i = 0; i < edits.Length; i += 2)
        {
            Assert.True(source.Contains(edits[i], StringComparison.Ordinal), $"{what}: '{edits[i]}' is not in the contract.");
            source = source.Replace(edits[i], edits[i + 1], StringComparison.Ordinal);
        }

        return source;
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task Each_rule_a_value_type_breaks_is_one_diagnostic_on_what_breaks_it(string what, string[] edits, string[] expected)
    {
        var diagnostics = await Diagnostics(Edited(what, edits));

        Assert.Equal(expected.Order(StringComparer.Ordinal), diagnostics.Select(Described).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_record_that_two_contracts_use_is_reported_once()
    {
        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IFirst
            {
                IOahuState<Stored> Stored { get; }
            }

            [OahuContract]
            public interface ISecond
            {
                IOahuState<Stored> Stored { get; }
            }

            public sealed record Stored(int Count)
            {
                public int Twice { get; } = 2;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU025", diagnostic.Id);
    }

    [Fact]
    public async Task A_record_of_a_referenced_assembly_that_breaks_a_rule_is_reported_on_the_stream_that_uses_it()
    {
        var values = Library("""
            namespace Referenced;

            public sealed record Stored(int Count)
            {
                public int Twice { get; } = 2;
            }
            """, referenceOnly: false);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Stored> Stored { get; }
            }
            """, values);

        Assert.Equal("OAHU025 Stored", Described(Assert.Single(diagnostics)));
    }

    // A referenced record's problem is reported once for each contract, on the first use through which it reaches the
    // record. A #pragma around that use hides the report, and not the problem: the contract still has no model, and the
    // analyzer does not move the report to a use the #pragma does not cover.
    [Theory]
    [InlineData("First", "")]
    [InlineData("First", "Second")]
    [InlineData("", "First")]
    public async Task A_pragma_around_the_use_a_referenced_records_problem_is_on_hides_the_report_and_not_the_problem(
        string reported, string suppressed)
    {
        var values = Library("""
            namespace Referenced;

            public sealed record Stored(int Count)
            {
                public int Twice { get => Count * 2; set { } }
            }
            """, referenceOnly: true);

        var source = $$"""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
            {{Use("First")}}
            {{Use("Second")}}
            }
            """;
        var diagnostics = await Diagnostics(source, values);

        Assert.Equal(reported is "" ? [] : [$"OAHU001 {reported}"], diagnostics.Select(Described));

        var compilation = Compile(source, values);
        var contract = Assert.Single(ContractValues.Create(compilation)!.Contracts(TestContext.Current.CancellationToken));
        var (model, problems) = ContractModelBuilder.Build(contract, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
        Assert.Null(model);
        Assert.Equal(ContractRules.NoSetters, Assert.Single(problems).Rule);

        string Use(string name) => name == suppressed
            ? $"#pragma warning disable OAHU001\n    IOahuState<Referenced.Stored> {name} {{ get; }}\n#pragma warning restore OAHU001"
            : $"    IOahuState<Referenced.Stored> {name} {{ get; }}";
    }

    // Generated code is in the contract's assembly. What it does with a case is name it and build it from its fields, so
    // a case is accessible to that assembly, or the stream that uses its union is refused.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_case_of_a_referenced_union_is_accessible_to_the_contracts_assembly_or_reported_on_the_stream(
        bool friend, bool referenceOnly)
    {
        var values = Library($$"""
            {{(friend ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Contracts\")]" : "")}}
            namespace Referenced;

            public abstract record Pick
            {
                public sealed record A(int N) : Pick;
                internal sealed record B(int N) : Pick;
            }
            """, referenceOnly);
        const string contract = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Pick> Pick { get; }
            }
            """;

        var diagnostics = await Diagnostics(contract, values);
        var built = Compile(contract + """

            internal static class Generated
            {
                internal static object Build() => new global::Referenced.Pick.B(N: 1);
            }
            """, values).GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Id);

        if (friend)
        {
            Assert.Empty(diagnostics);
            Assert.Empty(built);
        }
        else
        {
            Assert.Equal("OAHU024 Pick", Described(Assert.Single(diagnostics)));
            Assert.Equal(["CS0122"], built);
        }
    }

    // A value of a type that derives from a union outside it would reach generated code that knows no case of it. The
    // analyzer looks in the union's own assembly and in the contract's. One in the compilation is reported where it is
    // declared, and one in the referenced assembly on the stream that uses the union.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_record_outside_a_referenced_union_that_derives_from_it_is_reported(bool referenceOnly)
    {
        var values = Library("""
            namespace Referenced;

            public abstract record Pick
            {
                public sealed record A(int N) : Pick;
            }

            public sealed record Beside(int N) : Pick;
            public static class Container { public sealed record Nested(int N) : Pick; }
            """, referenceOnly);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Pick> Pick { get; }
            }

            public sealed record Extra(int N) : Referenced.Pick;
            public static class Container { public sealed record Other(int N) : Referenced.Pick; }
            """, values);

        Assert.Equal(["OAHU030 Extra", "OAHU030 Other", "OAHU030 Pick", "OAHU030 Pick"],
            diagnostics.Select(Described).Order(StringComparer.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith(
            "Referenced.Beside, in Values: Referenced.Beside derives from the union Pick", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains(
            "Referenced.Container.Nested derives from the union Pick", StringComparison.Ordinal));
    }

    // A compiled assembly shows storage by the compiler's marks: a field-like event's accessors are marked, and so is
    // the EqualityContract the compiler writes for a record class, though not one an author declares.
    [Theory]
    [InlineData("public sealed record Item(int N)\n{\n    public event System.Action? Changed;\n}", false)]
    [InlineData("public sealed record Item(int N)\n{\n    public event System.Action? Changed;\n}", true)]
    [InlineData("public readonly record struct Item(int N)\n{\n    public System.Type EqualityContract { get; } = typeof(Item);\n}", false)]
    [InlineData("public readonly record struct Item(int N)\n{\n    public System.Type EqualityContract { get; } = typeof(Item);\n}", true)]
    [InlineData("public abstract record Item\n{\n    protected virtual System.Type EqualityContract { get; } = typeof(Item);\n\n    public sealed record Case(int N) : Item;\n}", false)]
    [InlineData("public abstract record Item\n{\n    protected virtual System.Type EqualityContract { get; } = typeof(Item);\n\n    public sealed record Case(int N) : Item;\n}", true)]
    public async Task Storage_of_a_referenced_record_is_reported_on_the_stream_that_uses_it(string record, bool referenceOnly)
    {
        var values = Library("namespace Referenced;\n\n" + record, referenceOnly);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
            }
            """, values);

        Assert.Equal("OAHU025 Item", Described(Assert.Single(diagnostics)));
    }

    // A compiled assembly gives a record's fields from its Deconstruct, so the constructor that takes them says how each
    // is taken. A referenced record whose field is taken by in or ref readonly is reported on the stream that uses it.
    // With a second constructor that takes the fields plainly, a plain argument chooses that one, and nothing is wrong.
    [Theory]
    [InlineData("in int Count", null, "is taken by in", false)]
    [InlineData("in int Count", null, "is taken by in", true)]
    [InlineData("ref readonly int Count", null, "is taken by ref readonly", false)]
    [InlineData("ref readonly int Count", null, "is taken by ref readonly", true)]
    [InlineData("int Count", null, null, false)]
    [InlineData("in int Count", "public Item(string Id, int Count, bool plain = false) : this(Id, in Count) { }", "is taken by in", true)]
    [InlineData("in int Count", "public Item(string Id, int Count) : this(Id, in Count) { _ = 0; }", null, false)]
    [InlineData("in int Count", "public Item(string Id, int Count) : this(Id, in Count) { _ = 0; }", null, true)]
    public async Task A_referenced_record_whose_field_is_taken_with_a_modifier_is_reported_on_the_stream(
        string parameter, string? other, string? expected, bool referenceOnly)
    {
        var values = Library($$"""
            namespace Referenced;

            public sealed record Item(string Id, {{parameter}})
            {
                {{other}}
            }
            """, referenceOnly);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
            }
            """, values);

        if (expected is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU028 Item", Described(diagnostic));
        Assert.StartsWith($"Referenced.Item.Count, in Values: Field Item.Count {expected}.", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task Conflicting_nullability_on_positional_fields_is_reported_through_a_reference(Referenced how)
    {
        var values = Library("""
            using System.Diagnostics.CodeAnalysis;
            namespace Referenced;
            public abstract record Choice([property: MaybeNull] string Name)
            {
                public sealed record One(string Name, [AllowNull] string Text) : Choice(Name);
            }
            """, how);
        var diagnostics = await Diagnostics("""
            [AdamE.Oahu.OahuContract]
            public interface IScreen { AdamE.Oahu.IOahuState<Referenced.Choice> Value { get; } }
            """, values);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU038 Value", Described(diagnostic)));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains("Field Choice.Name may return null", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains("Parameter One.Text accepts null", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_required_positional_property_that_accepts_and_may_return_null_reports_both_directions()
    {
        var diagnostics = await Diagnostics("""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen { IOahuState<Item> State { get; } }

            public sealed record Item([property: AllowNull, MaybeNull] string Name);
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU038 Name", Described(diagnostic));
        Assert.Equal(
            "Field Item.Name accepts and may return null, but its wire type has no ?, so a stream that writes Item would " +
            "fault when Name is null. Declare a nullable type to carry null, or remove [AllowNull] and [MaybeNull].",
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    // [AllowNull] on a method's required argument is no conflict: the exporter only decodes the argument, and the wire
    // always has a value for it.
    [Theory]
    [InlineData("[AllowNull] string Name", "[property: MaybeNull] string Text", "OAHU038 Text")]
    [InlineData("[AllowNull] string? Name", "[property: MaybeNull] string? Text")]
    [InlineData("[MaybeNull] string Name", "[property: MaybeNull] int Text")]
    public async Task Only_a_conflict_with_wire_nullability_withholds_the_exporter(string argument, string field, params string[] expected)
    {
        var source = $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen
            {
                IOahuState<Item> State { get; }
                void Submit({{argument}});
            }
            public sealed record Item({{field}});
            """;
        var diagnostics = await Diagnostics(source);
        var run = Generated.Run(source);
        if (expected.Length > 0)
        {
            Assert.Equal(expected, diagnostics.Select(Described).Order(StringComparer.Ordinal));
            Assert.Empty(run.Files);
            Assert.Equal("OAHU900", Assert.Single(run.Diagnostics).Id);
        }
        else
        {
            Assert.Empty(diagnostics);
            Assert.Empty(run.Diagnostics);
            Assert.Single(run.Files);
        }
    }

    // A value whose type is refused is unknown as a whole: its nullability attribute is not reported beside the type.
    [Theory]
    [InlineData("[AllowNull] object Name", "string Text", "OAHU019 Name")]
    [InlineData("[AllowNull] string[] Name", "string Text", "OAHU019 Name")]
    [InlineData("[AllowNull] Box<string> Name", "string Text", "OAHU023 Box")]
    [InlineData("string Name", "[AllowNull] object Text", "OAHU019 Text")]
    [InlineData("string Name", "[property: MaybeNull] string[] Text", "OAHU019 Text")]
    [InlineData("string Name", "[property: AllowNull, MaybeNull] Choice.One Text", "OAHU020 Text")]
    public async Task A_nullability_attribute_on_a_value_of_a_refused_type_is_not_reported(string argument, string field, string expected)
    {
        var diagnostics = await Diagnostics($$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen
            {
                IOahuState<Item> State { get; }
                void Submit({{argument}});
            }
            public sealed record Item({{field}});
            public sealed record Box<T>(T Value);
            public abstract record Choice { public sealed record One() : Choice; }
            """);

        Assert.Equal(expected, Described(Assert.Single(diagnostics)));
    }

    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_nullability_attribute_on_a_referenced_field_of_a_refused_type_is_not_reported(Referenced how)
    {
        var values = Library("""
            using System.Diagnostics.CodeAnalysis;
            namespace Referenced;
            public abstract record Choice([AllowNull] object Tag)
            {
                public sealed record One(object Tag, [AllowNull] string[] Names, [property: MaybeNull] object More) : Choice(Tag);
            }
            """, how);
        var diagnostics = await Diagnostics("""
            [AdamE.Oahu.OahuContract]
            public interface IScreen { AdamE.Oahu.IOahuState<Referenced.Choice> Value { get; } }
            """, values);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU019", diagnostic.Id));
    }

    // A method argument that disallows null, of a type with ?: native code can send no value, and the exporter would pass
    // the method the null it decodes. The analyzer reports it on the parameter, and Oahu's generator writes no exporter.
    [Fact]
    public async Task A_method_argument_that_disallows_null_on_a_nullable_type_has_no_exporter()
    {
        var source = """
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { void Submit([DisallowNull] string? Text); }
            """;

        var diagnostic = Assert.Single(await Diagnostics(source));
        Assert.Equal("OAHU038 Text", Described(diagnostic));
        Assert.Equal(
            "Parameter Submit.Text disallows null, but its wire type has ?, so native code can send no value and the " +
            "method would get null. Remove the ? to require a value, or remove [DisallowNull].",
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
        var run = Generated.Run(source);
        Assert.Empty(run.Files);
        Assert.Contains("OAHU038", Assert.Single(run.Diagnostics, error => error.Id == "OAHU900").GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // The same of a record's positional parameter, where generated code builds the record: the decoder would build it
    // with the null it reads for an absent value, as the bytes 00 are.
    [Fact]
    public async Task A_decoded_record_input_that_disallows_null_on_a_nullable_type_has_no_exporter()
    {
        var source = """
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { void Submit(Item value); }
            public sealed record Item([DisallowNull] string? Name);
            """;

        var diagnostic = Assert.Single(await Diagnostics(source));
        Assert.Equal("OAHU038 Name", Described(diagnostic));
        Assert.Equal(
            "Parameter Item.Name disallows null, but its wire type has ?, so native code can send no value and generated " +
            "code would build Item with a null Name. Remove the ? to require a value, or remove [DisallowNull].",
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
        var run = Generated.Run(source);
        Assert.Empty(run.Files);
        Assert.Contains("OAHU038", Assert.Single(run.Diagnostics, error => error.Id == "OAHU900").GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // [DisallowNull] conflicts only with a wire type that has ?, on a method's argument or on the parameter a decoded
    // record is built by. [NotNull] on an argument is a postcondition, and [DisallowNull] on a positional property is on
    // its setter, which generated code never calls: neither is read. Where nothing is reported the exporter is written,
    // and the compiler, with the generated file's warnings on, finds no null passed where one is disallowed.
    [Theory]
    [InlineData("[DisallowNull] string? Text", "string Name", "OAHU038 Text")]
    [InlineData("[DisallowNull] int? Text", "string Name", "OAHU038 Text")]
    [InlineData("[DisallowNull] Detail? Text", "string Name", "OAHU038 Text")]
    [InlineData("[DisallowNull] Choice? Text", "string Name", "OAHU038 Text")]
    [InlineData("[DisallowNull] Level? Text", "string Name", "OAHU038 Text")]
    [InlineData("[DisallowNull] OahuList<int>? Text", "string Name", "OAHU038 Text")]
    [InlineData("string Text", "[DisallowNull] string? Name", "OAHU038 Name")]
    [InlineData("string Text", "[DisallowNull] int? Name", "OAHU038 Name")]
    [InlineData("string Text", "[DisallowNull] Detail? Name", "OAHU038 Name")]
    [InlineData("[DisallowNull] string? Text", "[DisallowNull] string? Name", "OAHU038 Name", "OAHU038 Text")]
    [InlineData("[DisallowNull] string Text", "[DisallowNull] string Name")]
    [InlineData("[DisallowNull] int Text", "[DisallowNull] int Name")]
    [InlineData("[NotNull] string? Text", "[property: DisallowNull] string? Name")]
    [InlineData("[AllowNull] string? Text", "[AllowNull] string? Name")]
    [InlineData("string? Text", "int? Name")]
    public async Task Only_an_input_that_disallows_null_on_a_nullable_wire_type_withholds_the_exporter(
        string argument, string field, params string[] expected)
    {
        var source = $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen
            {
                void Submit({{argument}});
                void Save(Item item);
            }
            public sealed record Item({{field}});
            public sealed record Detail(int N);
            public abstract record Choice { public sealed record One() : Choice; }
            public enum Level { Low }
            """;

        Assert.Equal(expected, (await Diagnostics(source)).Select(Described).Order(StringComparer.Ordinal));
        var run = Generated.Run(source);
        if (expected.Length > 0)
        {
            Assert.Empty(run.Files);
            Assert.Equal("OAHU900", Assert.Single(run.Diagnostics).Id);
        }
        else
        {
            Assert.Single(run.Files);
            Assert.Empty(run.Diagnostics);
            run.AssertCompilesClean();
        }
    }

    // A record's input matters only where generated code builds the record: from a method's argument or an editable's
    // edit, directly or through what holds it. A record the exporter only writes is never built from the wire, so its
    // exporter is the one written without the attribute. A record built through several uses is reported once.
    [Theory]
    [InlineData("IOahuState<Item> Value { get; }")]
    [InlineData("IOahuEvents<Item> Value { get; }")]
    [InlineData("IOahuState<Outer> Value { get; }")]
    [InlineData("IOahuEditable<Item> Value { get; }", "OAHU038 Name")]
    [InlineData("void Submit(Item value);", "OAHU038 Name")]
    [InlineData("void Submit(Item? value);", "OAHU038 Name")]
    [InlineData("void Submit(Outer value);", "OAHU038 Name")]
    [InlineData("void Submit(Many value);", "OAHU038 Name")]
    [InlineData("void Submit(Maybe value);", "OAHU038 Name")]
    [InlineData("void Submit(Choice value);", "OAHU038 Name")]
    [InlineData("IOahuEditable<Outer> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuState<Item> Value { get; } void Submit(Outer value);", "OAHU038 Name")]
    [InlineData("IOahuEditable<Item> Value { get; } void Submit(Item value); void Save(Choice value);", "OAHU038 Name")]
    public async Task A_record_input_that_disallows_null_is_reported_only_where_generated_code_builds_the_record(
        string members, params string[] expected)
    {
        string Source(string field) => $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { {{members}} }
            public sealed record Item({{field}});
            public sealed record Outer(Item Inner);
            public sealed record Many(OahuList<Item> Items);
            public sealed record Maybe(Item? Inner);
            public abstract record Choice { public sealed record One(Item Inner) : Choice; }
            """;
        var source = Source("[DisallowNull] string? Name");

        Assert.Equal(expected, (await Diagnostics(source)).Select(Described));
        var run = Generated.Run(source);
        if (expected.Length > 0)
        {
            Assert.Empty(run.Files);
            Assert.Equal("OAHU900", Assert.Single(run.Diagnostics).Id);
        }
        else
        {
            run.AssertCompilesClean();
            Assert.Equal(Generated.Run(Source("string? Name")).Files, run.Files);
        }
    }

    // A union's input and a case's are each reported where they are declared, when generated code builds the case.
    [Theory]
    [InlineData("public abstract record Choice([DisallowNull] string? Label) { public sealed record One(string? Label) : Choice(Label); }",
        "OAHU038 Label")]
    [InlineData("public abstract record Choice { public sealed record One([DisallowNull] int? N) : Choice; }", "OAHU038 N")]
    [InlineData("public abstract record Choice { public sealed record One([property: DisallowNull] int? N) : Choice; }")]
    public async Task A_union_or_case_input_that_disallows_null_is_reported_where_it_is_declared(string union, params string[] expected)
    {
        var source = $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { void Submit(Choice value); }
            {{union}}
            """;

        Assert.Equal(expected, (await Diagnostics(source)).Select(Described));
        Assert.Equal(expected.Length == 0, Generated.Run(source).Files.Count == 1);
    }

    // A referenced record shows [DisallowNull] on the constructor that takes its fields, in each representation, and the
    // problem is placed at the use that decodes it. The attribute is read by name, as the compiler reads it, so a library's
    // own copy of the attribute counts too. A referenced record the exporter only writes is not reported.
    [Theory]
    [InlineData(Referenced.AsProject, false)]
    [InlineData(Referenced.AsAssembly, false)]
    [InlineData(Referenced.AsReferenceAssembly, false)]
    [InlineData(Referenced.AsProject, true)]
    [InlineData(Referenced.AsAssembly, true)]
    [InlineData(Referenced.AsReferenceAssembly, true)]
    public async Task A_referenced_record_input_that_disallows_null_is_reported_at_the_use_that_decodes_it(Referenced how, bool ownAttribute)
    {
        var values = Library($$"""
            using System.Diagnostics.CodeAnalysis;
            namespace Referenced
            {
                public sealed record Item([DisallowNull] string? Name);
                public abstract record Choice { public sealed record One([DisallowNull] int? N) : Choice; }
            }
            {{(ownAttribute
                ? "namespace System.Diagnostics.CodeAnalysis { [System.AttributeUsage(System.AttributeTargets.Parameter)] internal sealed class DisallowNullAttribute : System.Attribute { } }"
                : "")}}
            """, how);

        var decoded = await Diagnostics("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IScreen { void Submit(Referenced.Item item); void Save(Referenced.Choice choice); }
            """, values);
        Assert.Equal(["OAHU038 choice", "OAHU038 item"], decoded.Select(Described).Order(StringComparer.Ordinal));
        Assert.Contains(decoded, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)
            .Contains("Parameter Item.Name disallows null", StringComparison.Ordinal));
        Assert.Contains(decoded, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)
            .Contains("Parameter One.N disallows null", StringComparison.Ordinal));

        Assert.Empty(await Diagnostics("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IScreen { IOahuState<Referenced.Item> Item { get; } IOahuState<Referenced.Choice> Choice { get; } }
            """, values));
    }

    // The conflict is placed at a use that decodes the record: for a referenced record, the first of the contract's
    // method arguments and editables that reaches it, in the order the members are declared, and never a stream that
    // only writes it. An editable's edit is read before any method's value, which does not change the place. A record
    // the project declares that holds the referenced one is a use in source, on the way that decodes it.
    [Theory]
    [InlineData(Referenced.AsProject, "IOahuState<Referenced.Item> Shown { get; } void Submit(Referenced.Item item);", "item")]
    [InlineData(Referenced.AsAssembly, "IOahuState<Referenced.Item> Shown { get; } void Submit(Referenced.Item item);", "item")]
    [InlineData(Referenced.AsReferenceAssembly, "IOahuState<Referenced.Item> Shown { get; } void Submit(Referenced.Item item);", "item")]
    [InlineData(Referenced.AsProject, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "item")]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "item")]
    [InlineData(Referenced.AsReferenceAssembly, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "item")]
    [InlineData(Referenced.AsProject, "IOahuState<Outer> Shown { get; } void Submit(Referenced.Item item);", "item")]
    [InlineData(Referenced.AsAssembly, "IOahuState<Outer> Shown { get; } void Submit(Referenced.Item item);", "item")]
    [InlineData(Referenced.AsReferenceAssembly, "IOahuState<Outer> Shown { get; } void Submit(Referenced.Item item);", "item")]
    [InlineData(Referenced.AsAssembly, "IOahuState<Referenced.Item> Shown { get; } void Submit(Outer outer);", "Inner")]
    [InlineData(Referenced.AsAssembly, "IOahuState<Referenced.Item> Shown { get; } IOahuEditable<Referenced.Item> Edited { get; }", "Edited")]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item); IOahuEditable<Referenced.Item> Edited { get; }", "item")]
    [InlineData(Referenced.AsAssembly, "IOahuEditable<Referenced.Item> Edited { get; } void Submit(Referenced.Item item);", "Edited")]
    public async Task A_referenced_record_input_that_disallows_null_is_placed_at_a_use_that_decodes_it(Referenced how, string members, string at)
    {
        var values = Library("""
            using System.Diagnostics.CodeAnalysis;
            namespace Referenced;
            public sealed record Item([DisallowNull] string? Name);
            """, how);

        var diagnostics = await Diagnostics($$"""
            using AdamE.Oahu;
            [OahuContract]
            public interface IScreen { {{members}} }
            public sealed record Outer(Referenced.Item Inner);
            """, values);

        Assert.Equal($"OAHU038 {at}", Described(Assert.Single(diagnostics)));
    }

    // A file with nullable reference types disabled gives an oblivious type, which is no wire type with ?: that is the
    // record's OAHU038 for its annotations alone.
    [Fact]
    public async Task Disallow_null_on_an_oblivious_type_is_the_missing_annotation_alone()
    {
        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { void Submit(Item value); }
            #nullable disable
            public sealed record Item([System.Diagnostics.CodeAnalysis.DisallowNull] string Name);
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU038 Item", Described(diagnostic));
        Assert.StartsWith("Nullable reference types are not enabled where Item is declared", diagnostic.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // Each contract asks whether it reaches the record in the direction of the conflict: [DisallowNull] where it decodes
    // the record, [AllowNull] and a property's [MaybeNull] where it writes it. One that reaches it only the other way keeps
    // its exporter. The analyzer reports a problem of a declaration once however many contracts reach it, through
    // whichever streams.
    [Theory]
    [InlineData("[DisallowNull] string? Name", "void Submit(Item value);", "IOahuState<Item> Value { get; }", new[] { "ViewExporter.g.cs" })]
    [InlineData("[DisallowNull] string? Name", "void Submit(Item value);", "void Save(Item value);", new string[0])]
    [InlineData("[AllowNull] string Name", "void Submit(Item value);", "IOahuState<Item> Value { get; }", new[] { "ScreenExporter.g.cs" })]
    [InlineData("[AllowNull] string Name", "IOahuEvents<Item> Shown { get; }", "IOahuState<Item> Value { get; }", new string[0])]
    [InlineData("[property: MaybeNull] string Name", "void Submit(Item value);", "IOahuState<Item> Value { get; }", new[] { "ScreenExporter.g.cs" })]
    [InlineData("[property: AllowNull] string Name", "IOahuEvents<Item> Shown { get; }", "IOahuState<Item> Value { get; }", new string[0])]
    public async Task Each_contract_that_reaches_a_shared_record_in_the_conflicts_direction_loses_its_exporter(
        string field, string screen, string view, string[] files)
    {
        var source = $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { {{screen}} }
            [OahuContract] public interface IView { {{view}} }
            public sealed record Item({{field}});
            """;

        Assert.Equal("OAHU038 Name", Described(Assert.Single(await Diagnostics(source))));
        var run = Generated.Run(source);
        Assert.Equal(files, run.Files.Select(file => file.HintName));
        Assert.Equal(2 - files.Length, run.Diagnostics.Count(error => error.Id == "OAHU900"));
    }

    // The mirror of [DisallowNull]: a record's input that accepts null on a required field matters only where generated
    // code writes the record, from any stream, an editable's included, directly or through what holds it. The app may
    // build the record with a null the writer then meets. A record the exporter only decodes is built from a string the
    // wire always has, and never written back, so its exporter is the one written without the attribute. A method returns
    // no value, so it never writes one. A record written through several uses is reported once.
    [Theory]
    [InlineData("void Submit(Item value);")]
    [InlineData("void Submit(Item? value);")]
    [InlineData("void Submit(Outer value);")]
    [InlineData("void Submit(Many value);")]
    [InlineData("void Submit(Maybe value);")]
    [InlineData("void Submit(Choice value);")]
    [InlineData("void Submit(Item value); void Save(Outer value); Task Send(Choice value, CancellationToken cancellation);")]
    [InlineData("IOahuState<Item> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuState<Item?> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuEvents<Item> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuEditable<Item> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuKeyedList<Row> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuState<Outer> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuState<Many> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuState<Maybe> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuState<Choice> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuEditable<Outer> Value { get; }", "OAHU038 Name")]
    [InlineData("void Submit(Item value); IOahuState<Outer> Value { get; }", "OAHU038 Name")]
    [InlineData("IOahuEvents<Item> Value { get; } void Submit(Item value); IOahuState<Choice> Other { get; }", "OAHU038 Name")]
    public async Task A_record_input_that_accepts_null_is_reported_only_where_generated_code_writes_the_record(
        string members, params string[] expected)
    {
        string Source(string field) => $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using System.Threading;
            using System.Threading.Tasks;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { {{members}} }
            public sealed record Item({{field}});
            public sealed record Outer(Item Inner);
            public sealed record Many(OahuList<Item> Items);
            public sealed record Maybe(Item? Inner);
            public abstract record Choice { public sealed record One(Item Inner) : Choice; }
            public sealed record Row(string Key, Item Inner) : IOahuKeyed;
            """;
        var source = Source("[AllowNull] string Name");

        Assert.Equal(expected, (await Diagnostics(source)).Select(Described));
        var run = Generated.Run(source);
        if (expected.Length > 0)
        {
            Assert.Empty(run.Files);
            Assert.Contains("OAHU038", Assert.Single(run.Diagnostics, error => error.Id == "OAHU900").GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(run.Diagnostics);
            run.AssertCompilesClean();
            Assert.Equal(Generated.Run(Source("string Name")).Files, run.Files);
        }
    }

    // The issue's scenario as written: a record taken only by a method keeps its exporter, with the message of the
    // record's own declaration left to the compiler. A stream that then writes the record makes it a problem, and the
    // message says that a stream that writes the record would fault.
    [Fact]
    public async Task A_record_only_a_method_takes_keeps_its_exporter_with_an_input_that_accepts_null()
    {
        string Source(string members) => $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { {{members}} }
            public sealed record Item([AllowNull] string Name);
            """;
        var source = Source("void Submit(Item value);");

        Assert.Empty(await Diagnostics(source));
        var run = Generated.Run(source);
        Assert.Empty(run.Diagnostics);
        Assert.Equal(["ScreenExporter.g.cs"], run.Files.Select(file => file.HintName));
        run.AssertCompilesClean();

        var written = Assert.Single(await Diagnostics(Source("void Submit(Item value); IOahuState<Item> Value { get; }")));
        Assert.Equal("OAHU038 Name", Described(written));
        Assert.Equal(
            "Parameter Item.Name accepts null, but its wire type has no ?, so the app can build Item with a null Name, and " +
            "a stream that writes Item would fault. Declare a nullable type to carry null, or remove [AllowNull].",
            written.GetMessage(CultureInfo.InvariantCulture));
    }

    // A union's input and a case's are each reported where they are declared, when generated code writes the union, and
    // not when it only decodes it.
    [Theory]
    [InlineData("public abstract record Choice([AllowNull] string Label) { public sealed record One(string Label) : Choice(Label); }",
        "void Submit(Choice value);")]
    [InlineData("public abstract record Choice { public sealed record One([AllowNull] string Text) : Choice; }",
        "void Submit(Choice value);")]
    [InlineData("public abstract record Choice([AllowNull] string Label) { public sealed record One(string Label) : Choice(Label); }",
        "IOahuState<Choice> Value { get; }", "OAHU038 Label",
        "Parameter Choice.Label accepts null, but its wire type has no ?, so the app can build Choice with a null Label, and " +
        "a stream that writes Choice would fault. Declare a nullable type to carry null, or remove [AllowNull].")]
    [InlineData("public abstract record Choice { public sealed record One([AllowNull] string Text) : Choice; }",
        "void Submit(Choice value); IOahuEvents<OahuList<Choice>> Seen { get; }", "OAHU038 Text",
        "Parameter One.Text accepts null, but its wire type has no ?, so the app can build One with a null Text, and " +
        "a stream that writes One would fault. Declare a nullable type to carry null, or remove [AllowNull].")]
    public async Task A_union_or_case_input_that_accepts_null_is_reported_where_it_is_declared_when_written(
        string union, string members, string? expected = null, string? message = null)
    {
        var source = $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { {{members}} }
            {{union}}
            """;

        var diagnostics = await Diagnostics(source);
        var run = Generated.Run(source);
        Assert.Equal(expected is null, run.Files.Count == 1);
        if (expected is null)
        {
            Assert.Empty(diagnostics);
            run.AssertCompilesClean();
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(expected, Described(diagnostic));
        Assert.Equal(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    // A method's required argument with [AllowNull] is only decoded: the wire always has a value for it, and the method
    // gets that value. The exporter is the one written without the attribute.
    [Theory]
    [InlineData("string")]
    [InlineData("Detail")]
    [InlineData("Choice")]
    public async Task A_method_argument_that_accepts_null_on_a_required_type_keeps_its_exporter(string type)
    {
        string Source(string attribute) => $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { void Submit({{attribute}}{{type}} value); }
            public sealed record Detail(int N);
            public abstract record Choice { public sealed record One() : Choice; }
            """;
        var source = Source("[AllowNull] ");

        Assert.Empty(await Diagnostics(source));
        var run = Generated.Run(source);
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
        Assert.Equal(Generated.Run(Source("")).Files, run.Files);
    }

    // A referenced record shows [AllowNull] on the constructor that takes its fields, in each representation. The problem
    // is placed at the first use that writes the record, in the order the members are declared, never at a method that
    // only decodes it; a record the project declares that holds the referenced one is a use in source on that way. A
    // contract that only decodes the referenced record has nothing to report.
    [Theory]
    [InlineData(Referenced.AsProject, "void Submit(Referenced.Item item);", null)]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item);", null)]
    [InlineData(Referenced.AsReferenceAssembly, "void Submit(Referenced.Item item);", null)]
    [InlineData(Referenced.AsProject, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "Shown")]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "Shown")]
    [InlineData(Referenced.AsReferenceAssembly, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "Shown")]
    [InlineData(Referenced.AsProject, "IOahuState<Referenced.Item> Shown { get; } void Submit(Referenced.Item item);", "Shown")]
    [InlineData(Referenced.AsAssembly, "IOahuState<Referenced.Item> Shown { get; } void Submit(Referenced.Item item);", "Shown")]
    [InlineData(Referenced.AsReferenceAssembly, "IOahuState<Referenced.Item> Shown { get; } void Submit(Referenced.Item item);", "Shown")]
    [InlineData(Referenced.AsAssembly, "IOahuEvents<Referenced.Item> First { get; } IOahuState<Referenced.Item> Second { get; }", "First")]
    [InlineData(Referenced.AsAssembly, "IOahuState<Referenced.Item> Second { get; } IOahuEvents<Referenced.Item> First { get; }", "Second")]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item); IOahuState<Outer> Shown { get; }", "Inner")]
    [InlineData(Referenced.AsAssembly, "IOahuEditable<Referenced.Item> Edited { get; } void Submit(Referenced.Item item);", "Edited")]
    [InlineData(Referenced.AsAssembly, "void Submit(Outer outer); IOahuEditable<Referenced.Item> Edited { get; }", "Edited")]
    public async Task A_referenced_record_input_that_accepts_null_is_placed_at_a_use_that_writes_it(
        Referenced how, string members, string? at)
    {
        var values = Library("""
            using System.Diagnostics.CodeAnalysis;
            namespace Referenced;
            public sealed record Item([AllowNull] string Name);
            """, how);

        var diagnostics = await Diagnostics($$"""
            using AdamE.Oahu;
            [OahuContract]
            public interface IScreen { {{members}} }
            public sealed record Outer(Referenced.Item Inner);
            """, values);

        if (at is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal($"OAHU038 {at}", Described(diagnostic));
        Assert.Equal(
            "Referenced.Item.Name, in Values: Parameter Item.Name accepts null, but its wire type has no ?, so the app can " +
            "build Item with a null Name, and a stream that writes Item would fault. Declare a nullable type to carry null, " +
            "or remove [AllowNull].",
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    // A positional property that accepts or may return null on a required field is the same: generated code reads a
    // property only where it writes the record, and never sets one. A record the exporter only decodes is built by its
    // constructor, so its exporter is the one written without the attribute. A record written through several uses is
    // reported once, with the property's message, which names no stream.
    [Theory]
    [InlineData("[property: AllowNull] string Name",
        "Field Item.Name accepts null, but its wire type has no ?, so the app can set Name to null, and a stream that " +
        "writes Item would fault. Declare a nullable type to carry null, or remove [AllowNull].")]
    [InlineData("[property: MaybeNull] string Name",
        "Field Item.Name may return null, but its wire type has no ?, so a stream that writes Item would fault when Name " +
        "returns null. Declare a nullable type to carry null, or remove [MaybeNull].")]
    [InlineData("[property: AllowNull, MaybeNull] string Name",
        "Field Item.Name accepts and may return null, but its wire type has no ?, so a stream that writes Item would " +
        "fault when Name is null. Declare a nullable type to carry null, or remove [AllowNull] and [MaybeNull].")]
    public async Task A_record_property_that_accepts_or_may_return_null_is_reported_only_where_generated_code_writes_the_record(
        string field, string message)
    {
        string Source(string members, string declared) => $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { {{members}} }
            public sealed record Item({{declared}});
            public sealed record Outer(Item Inner);
            public sealed record Many(OahuList<Item> Items);
            public sealed record Maybe(Item? Inner);
            public abstract record Choice { public sealed record One(Item Inner) : Choice; }
            public sealed record Row(string Key, Item Inner) : IOahuKeyed;
            """;

        foreach (var members in new[]
        {
            "void Submit(Item value);", "void Submit(Outer value);", "void Submit(Many value);", "void Submit(Maybe value);",
            "void Submit(Choice value);",
        })
        {
            var source = Source(members, field);
            Assert.Empty(await Diagnostics(source));
            var run = Generated.Run(source);
            Assert.Empty(run.Diagnostics);
            run.AssertCompilesClean();
            Assert.Equal(Generated.Run(Source(members, "string Name")).Files, run.Files);
        }

        foreach (var members in new[]
        {
            "IOahuState<Item> Value { get; }", "IOahuEvents<Outer> Value { get; }", "IOahuEditable<Item> Value { get; }",
            "IOahuKeyedList<Row> Value { get; }", "IOahuState<Choice> Value { get; }", "IOahuState<Maybe> Value { get; }",
            "void Submit(Item value); IOahuState<Many> Value { get; } IOahuEvents<Item> Other { get; }",
        })
        {
            var source = Source(members, field);
            var diagnostic = Assert.Single(await Diagnostics(source));
            Assert.Equal("OAHU038 Name", Described(diagnostic));
            Assert.Equal(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));
            var run = Generated.Run(source);
            Assert.Empty(run.Files);
            Assert.Contains("OAHU038", Assert.Single(run.Diagnostics, error => error.Id == "OAHU900").GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }
    }

    // The issues' scenario as written: a record taken only by a method keeps its exporter with [property: MaybeNull] or
    // [property: AllowNull]. A stream that then writes the record makes it a problem.
    [Theory]
    [InlineData("MaybeNull", "may return null, but its wire type has no ?, so a stream that writes Item would fault when " +
        "Name returns null. Declare a nullable type to carry null, or remove [MaybeNull].")]
    [InlineData("AllowNull", "accepts null, but its wire type has no ?, so the app can set Name to null, and a stream that " +
        "writes Item would fault. Declare a nullable type to carry null, or remove [AllowNull].")]
    public async Task A_record_only_a_method_takes_keeps_its_exporter_with_a_property_that_accepts_or_may_return_null(
        string attribute, string message)
    {
        string Source(string members) => $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { {{members}} }
            public sealed record Item([property: {{attribute}}] string Name);
            """;
        var source = Source("void Submit(Item value);");

        Assert.Empty(await Diagnostics(source));
        var run = Generated.Run(source);
        Assert.Empty(run.Diagnostics);
        Assert.Equal(["ScreenExporter.g.cs"], run.Files.Select(file => file.HintName));
        run.AssertCompilesClean();

        var written = Assert.Single(await Diagnostics(Source("void Submit(Item value); IOahuState<Item> Value { get; }")));
        Assert.Equal("OAHU038 Name", Described(written));
        Assert.Equal("Field Item.Name " + message, written.GetMessage(CultureInfo.InvariantCulture));
    }

    // A union's positional property and a case's are each reported where they are declared, when generated code writes
    // the union, and not when it only decodes it.
    [Theory]
    [InlineData("public abstract record Choice([property: MaybeNull] string Label) { public sealed record One(string Label) : Choice(Label); }",
        "void Submit(Choice value);")]
    [InlineData("public abstract record Choice { public sealed record One([property: AllowNull] string Text) : Choice; }",
        "void Submit(Choice value);")]
    [InlineData("public abstract record Choice([property: MaybeNull] string Label) { public sealed record One(string Label) : Choice(Label); }",
        "IOahuState<Choice> Value { get; }", "OAHU038 Label",
        "Field Choice.Label may return null, but its wire type has no ?, so a stream that writes Choice would fault when " +
        "Label returns null. Declare a nullable type to carry null, or remove [MaybeNull].")]
    [InlineData("public abstract record Choice { public sealed record One([property: AllowNull] string Text) : Choice; }",
        "void Submit(Choice value); IOahuEvents<OahuList<Choice>> Seen { get; }", "OAHU038 Text",
        "Field One.Text accepts null, but its wire type has no ?, so the app can set Text to null, and a stream that " +
        "writes One would fault. Declare a nullable type to carry null, or remove [AllowNull].")]
    public async Task A_union_or_case_property_that_accepts_or_may_return_null_is_reported_where_it_is_declared_when_written(
        string union, string members, string? expected = null, string? message = null)
    {
        var source = $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { {{members}} }
            {{union}}
            """;

        var diagnostics = await Diagnostics(source);
        var run = Generated.Run(source);
        Assert.Equal(expected is null, run.Files.Count == 1);
        if (expected is null)
        {
            Assert.Empty(diagnostics);
            run.AssertCompilesClean();
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(expected, Described(diagnostic));
        Assert.Equal(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    // A referenced record shows [property: MaybeNull] on its property's getter and [property: AllowNull] on its init
    // accessor's parameter, in each representation. The problem is placed at the first use that writes the record, in
    // the order the members are declared, never at a method that only decodes it; a record the project declares that
    // holds the referenced one is a use in source on that way.
    [Theory]
    [InlineData(Referenced.AsProject, "void Submit(Referenced.Item item);", null)]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item);", null)]
    [InlineData(Referenced.AsReferenceAssembly, "void Submit(Referenced.Item item);", null)]
    [InlineData(Referenced.AsProject, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "Shown")]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "Shown")]
    [InlineData(Referenced.AsReferenceAssembly, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "Shown")]
    [InlineData(Referenced.AsAssembly, "IOahuEvents<Referenced.Item> First { get; } IOahuState<Referenced.Item> Second { get; }", "First")]
    [InlineData(Referenced.AsAssembly, "IOahuState<Referenced.Item> Second { get; } IOahuEvents<Referenced.Item> First { get; }", "Second")]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item); IOahuState<Outer> Shown { get; }", "Inner")]
    [InlineData(Referenced.AsAssembly, "void Submit(Outer outer); IOahuEditable<Referenced.Item> Edited { get; }", "Edited")]
    [InlineData(Referenced.AsProject, "void Submit(Referenced.Item item);", null, "AllowNull")]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item);", null, "AllowNull")]
    [InlineData(Referenced.AsReferenceAssembly, "void Submit(Referenced.Item item);", null, "AllowNull")]
    [InlineData(Referenced.AsProject, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "Shown", "AllowNull")]
    [InlineData(Referenced.AsAssembly, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "Shown", "AllowNull")]
    [InlineData(Referenced.AsReferenceAssembly, "void Submit(Referenced.Item item); IOahuState<Referenced.Item> Shown { get; }", "Shown", "AllowNull")]
    public async Task A_referenced_record_property_that_accepts_or_may_return_null_is_placed_at_a_use_that_writes_it(
        Referenced how, string members, string? at, string attribute = "MaybeNull")
    {
        var values = Library($$"""
            using System.Diagnostics.CodeAnalysis;
            namespace Referenced;
            public sealed record Item([property: {{attribute}}] string Name);
            """, how);
        var source = $$"""
            using AdamE.Oahu;
            [OahuContract]
            public interface IScreen { {{members}} }
            public sealed record Outer(Referenced.Item Inner);
            """;

        var diagnostics = await Diagnostics(source, values);

        if (at is null)
        {
            Assert.Empty(diagnostics);
            var run = Generated.Run(Compile(source, values));
            Assert.Empty(run.Diagnostics);
            Assert.Equal(["ScreenExporter.g.cs"], run.Files.Select(file => file.HintName));
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal($"OAHU038 {at}", Described(diagnostic));
        Assert.Equal(
            "Referenced.Item.Name, in Values: Field Item.Name " + (attribute == "AllowNull"
                ? "accepts null, but its wire type has no ?, so the app can set Name to null, and a stream that writes Item " +
                    "would fault. Declare a nullable type to carry null, or remove [AllowNull]."
                : "may return null, but its wire type has no ?, so a stream that writes Item would fault when Name returns " +
                    "null. Declare a nullable type to carry null, or remove [MaybeNull]."),
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    // An input already refused, for its modifier or for its type, is unknown to the check, and so is a row's Key with ?,
    // which is OAHU037 alone.
    [Theory]
    [InlineData("[DisallowNull] ref string? Text", "string Name", "OAHU015 Text")]
    [InlineData("[DisallowNull] object? Text", "string Name", "OAHU019 Text")]
    [InlineData("[DisallowNull] Box<string>? Text", "string Name", "OAHU023 Box")]
    [InlineData("string Text", "[DisallowNull] in string? Name", "OAHU028 Name")]
    [InlineData("string Text", "[DisallowNull] object? Name", "OAHU019 Name")]
    public async Task Disallow_null_on_an_input_refused_for_another_reason_is_not_reported(string argument, string field, string expected)
    {
        var diagnostics = await Diagnostics($$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen
            {
                void Submit({{argument}});
                void Save(Item item);
            }
            public sealed record Item({{field}});
            public sealed record Box<T>(T Value);
            """);

        Assert.Equal(expected, Described(Assert.Single(diagnostics)));
    }

    [Fact]
    public async Task Disallow_null_on_a_decoded_rows_nullable_key_is_the_rows_problem_alone()
    {
        var diagnostics = await Diagnostics("""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { IOahuKeyedList<Row> Rows { get; } void Submit(Row row); }
            public sealed record Row([DisallowNull] string? Key) : IOahuKeyed;
            """);

        Assert.Equal("OAHU037 Key", Described(Assert.Single(diagnostics)));
    }

    // A positional parameter refused for its modifier is unknown as a whole: neither its nullability attribute nor its
    // property's is reported beside the modifier.
    [Theory]
    [InlineData("[AllowNull] in string Name", "OAHU028 Name")]
    [InlineData("[AllowNull] ref readonly string Name", "OAHU028 Name")]
    [InlineData("[property: AllowNull] in string Name", "OAHU028 Name")]
    [InlineData("[property: MaybeNull] in string Name", "OAHU028 Name")]
    [InlineData("[AllowNull][property: AllowNull, MaybeNull] in string Name", "OAHU028 Name")]
    [InlineData("[AllowNull] in string Key", "OAHU028 Key")]
    public async Task A_nullability_attribute_on_a_positional_parameter_refused_for_its_modifier_is_not_reported(
        string field, string expected)
    {
        var source = $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { IOahuState<Item> State { get; } }
            public sealed record Item({{field}}){{(field.EndsWith("Key", StringComparison.Ordinal) ? " : IOahuKeyed" : "")}};
            """;
        Assert.Empty(Compile(source).GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Equal(expected, Described(Assert.Single(await Diagnostics(source))));
    }

    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_nullability_attribute_on_a_referenced_parameter_refused_for_its_modifier_is_not_reported(Referenced how)
    {
        var values = Library("""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            namespace Referenced;
            public sealed record Item([AllowNull] in string Name, [property: MaybeNull] in string Text);
            """, how);
        var diagnostics = await Diagnostics("""
            [AdamE.Oahu.OahuContract]
            public interface IScreen { AdamE.Oahu.IOahuState<Referenced.Item> Value { get; } }
            """, values);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU028", diagnostic.Id));
    }

    // The property of a row's Key follows its parameter: with the parameter refused for its modifier, neither a row's
    // own Key property nor the one a keyed case inherits from its union is read.
    [Theory]
    [InlineData("public sealed record Row([property: AllowNull, MaybeNull] in string Key) : IOahuKeyed;")]
    [InlineData("public abstract record Row([property: AllowNull, MaybeNull] in string Key) : IOahuKeyed " +
        "{ public sealed record One(string Key) : Row(Key); }")]
    [InlineData("public abstract record Row([property: AllowNull, MaybeNull] in string Key) " +
        "{ public sealed record One(string Key) : Row(Key), IOahuKeyed; }")]
    public async Task A_nullability_attribute_on_a_row_key_refused_for_its_modifier_is_not_reported(string row)
    {
        var source = $$"""
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using AdamE.Oahu;
            [OahuContract] public interface IScreen { IOahuState<Row> State { get; } }
            {{row}}
            """;
        Assert.Empty(Compile(source).GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Equal("OAHU028 Key", Described(Assert.Single(await Diagnostics(source))));
    }

    [Theory]
    [InlineData(Referenced.AsProject, false)]
    [InlineData(Referenced.AsProject, true)]
    [InlineData(Referenced.AsAssembly, false)]
    [InlineData(Referenced.AsAssembly, true)]
    [InlineData(Referenced.AsReferenceAssembly, false)]
    [InlineData(Referenced.AsReferenceAssembly, true)]
    public async Task A_vararg_overload_of_a_referenced_standalone_record_does_not_supply_field_attributes(
        Referenced how, bool primaryAllowsNull)
    {
        // Emit the vararg overload first. Its fixed parameters match the primary constructor's, but an ordinary
        // positional call cannot bind to the overload without an __arglist argument, so its attributes are not the
        // fields'. An ordinary constructor still takes the fields.
        var values = Library($$"""
            using System.Diagnostics.CodeAnalysis;
            namespace Referenced;

            public sealed partial record Item
            {
                public Item({{(primaryAllowsNull ? "" : "[AllowNull] ")}}string Name, __arglist) : this(Name ?? "") { }
            }

            public sealed partial record Item({{(primaryAllowsNull ? "[AllowNull] " : "")}}string Name);
            """, how);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen { IOahuState<Referenced.Item> Item { get; } }
            """, values);

        // The overload is refused for its __arglist, and its [AllowNull] is not the field's.
        Assert.Equal(primaryAllowsNull ? ["OAHU028 Item", "OAHU038 Item"] : ["OAHU028 Item"], diagnostics.Select(Described).Order(StringComparer.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)
            .Contains("Item(string, __arglist), which takes a variable argument list", StringComparison.Ordinal));
        if (primaryAllowsNull)
        {
            Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)
                .Contains("Parameter Item.Name accepts null", StringComparison.Ordinal));
        }
    }

    // No constructor of a record, a union or a case takes a variable argument list, called or not. A case can pass one to
    // its union's from its parameter list, from a constructor of its own, or from one that constructor calls, and
    // generated code reaches the call by building the case. Each is one problem, on the constructor: not also an extra
    // argument of the case, a priority above the constructor that takes the fields, or a missing constructor, nor the
    // generated call's CS7036: the call of a record a rule refuses reports nothing.
    [Theory]
    [InlineData("public abstract record Choice() { protected Choice(__arglist) : this() { } " +
        "public sealed record One() : Choice(__arglist()); }", "Choice")]
    [InlineData("public abstract record Choice() { [OverloadResolutionPriority(1)] protected Choice(__arglist) : this() { } " +
        "public sealed record One() : Choice(__arglist()); }", "Choice")]
    [InlineData("public abstract record Choice() { protected Choice(int code, __arglist) : this() { } " +
        "public sealed record One : Choice { public One() : base(42, __arglist()) { } } }", "Choice")]
    [InlineData("public abstract record Choice() { protected Choice(int code, __arglist) : this() { } " +
        "public sealed record One : Choice { public One() : this(1) { } private One(int n) : base(n, __arglist()) { } } }", "Choice")]
    [InlineData("public abstract record Choice() { [OverloadResolutionPriority(1)] protected Choice(__arglist) : this() { } " +
        "public sealed record One() : Choice(); }", "Choice")]
    [InlineData("public abstract record Choice() { private Choice(__arglist) : this() { } public sealed record One() : Choice(); }", "Choice")]
    [InlineData("public abstract record Choice(string Name) { protected Choice(string Name, __arglist) : this(Name) { } " +
        "public sealed record One(string Name) : Choice(Name, __arglist()); }", "Choice")]
    [InlineData("public abstract record Choice { public sealed record One(int N) : Choice { public One(int N, __arglist) : this(N) { } } }", "One")]
    [InlineData("public abstract record Choice(__arglist) { public sealed record One() : Choice(__arglist()); }", "Choice")]
    [InlineData("public sealed record Choice(string Name, __arglist);", "Choice")]
    [InlineData("public sealed record Choice(__arglist) { public Choice() : this(__arglist()) { } }", "Choice")]
    [InlineData("public sealed partial record Choice(string Name, __arglist); public sealed partial record Choice " +
        "{ [OverloadResolutionPriority(1)] public Choice(string Name) : this(\"different\", __arglist()) { } }", "Choice")]
    [InlineData("public sealed record Choice(string Name, int N) { [OverloadResolutionPriority(1)] " +
        "public Choice(string Name, int N, __arglist) : this(Name, N) { } }", "Choice")]
    [InlineData("public sealed record Choice(int N) { public Choice(string text, __arglist) : this(0) { } }", "Choice")]
    [InlineData("public sealed record Choice(int N) { private Choice(string text, __arglist) : this(0) { } }", "Choice")]
    [InlineData("public abstract record Choice(string Name) { protected Choice(string Name, int code, __arglist) : this(Name) { } " +
        "public sealed record One(string Name) : Choice(Name, 42, __arglist()); }", "Choice")]
    [InlineData("public abstract record Choice(string Name) { protected Choice(string other, __arglist) : this(other) { } " +
        "public sealed record One(string Name) : Choice(Name + \"!\", __arglist()); }", "Choice")]
    [InlineData("public sealed record Choice { private Choice(__arglist) { } }", "Choice")]
    [InlineData("public sealed record Choice { public Choice(__arglist) { } }", "Choice")]
    [InlineData("public sealed record Choice { private Choice(int code, __arglist) { } }", "Choice")]
    public async Task A_constructor_with_a_variable_argument_list_is_refused(string declaration, string on)
    {
        var source = $$"""
            using System.Runtime.CompilerServices;
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen { void Submit(Choice Value); }

            {{declaration}}
            """;
        Assert.Empty(Compile(source).GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        var diagnostic = Assert.Single(await Diagnostics(source));
        Assert.Equal($"OAHU028 {on}", Described(diagnostic));
        Assert.Contains("which takes a variable argument list. No constructor of a contract record takes __arglist",
            diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var run = Generated.Run(source);
        Assert.Empty(run.Files);
        Assert.Equal("OAHU900", Assert.Single(run.Diagnostics).Id);
    }

    // A record with no parameter list has the constructor without parameters only if it declares none. Beside a refused
    // vararg constructor, another constructor it declares still keeps the compiler from writing that one: a second cause.
    [Fact]
    public async Task A_record_another_constructor_leaves_without_a_parameterless_one_is_reported_beside_its_vararg_constructor()
    {
        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen { void Submit(Choice Value); }

            public sealed record Choice { private Choice(__arglist) { } public Choice(int code) { } }
            """);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU028 Choice", Described(diagnostic)));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)
            .Contains("which takes a variable argument list", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)
            .Contains("no parameter list and no accessible constructor without parameters", StringComparison.Ordinal));
    }

    // A referenced record shows its public and protected constructors, so one of those that takes __arglist is refused
    // there too, once. A private one is not shown: the record is read as if it had none.
    [Theory]
    [MemberData(nameof(ReferencedVarargConstructors))]
    public async Task A_vararg_constructor_a_referenced_record_shows_is_refused(Referenced how, string declaration, bool shown)
    {
        var values = Library($$"""
            namespace Referenced;

            {{declaration}}
            """, how);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen { void Submit(Referenced.Choice Value); }
            """, values);

        if (!shown)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU028 Value", Described(diagnostic));
        Assert.Contains("which takes a variable argument list", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A referenced record with no parameter list whose constructor takes __arglist is two problems: the constructor, and
    // no accessible constructor without parameters. A compiled assembly does not say which constructors the record
    // declared, so it does not say that the compiler would write that one once the refused one is gone.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_referenced_record_with_no_parameter_list_and_a_vararg_constructor_is_two_problems(Referenced how)
    {
        var values = Library("""
            namespace Referenced;

            public sealed record Choice { protected Choice(__arglist) { } }
            """, how);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen { void Submit(Referenced.Choice Value); }
            """, values);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU028 Value", Described(diagnostic)));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)
            .Contains("which takes a variable argument list", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)
            .Contains("no parameter list and no accessible constructor without parameters", StringComparison.Ordinal));
    }

    // An internal constructor is shown only to a contract whose assembly the record's names a friend.
    [Theory]
    [InlineData(Referenced.AsProject, true)]
    [InlineData(Referenced.AsProject, false)]
    [InlineData(Referenced.AsAssembly, true)]
    [InlineData(Referenced.AsAssembly, false)]
    [InlineData(Referenced.AsReferenceAssembly, true)]
    [InlineData(Referenced.AsReferenceAssembly, false)]
    public async Task An_internal_vararg_constructor_of_a_referenced_record_is_refused_with_friend_access(Referenced how, bool friend)
    {
        var values = Library($$"""
            {{(friend ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Contracts\")]" : "")}}
            namespace Referenced;

            public abstract record Choice()
            {
                internal Choice(int n, __arglist) : this() { }

                public sealed record One() : Choice();
            }

            public sealed record Item(int N) { internal Item(string text, __arglist) : this(0) { } }
            """, how);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen { void Submit(Referenced.Choice Value); void Keep(Referenced.Item Kept); }
            """, values);

        Assert.Equal(friend ? ["OAHU028 Kept", "OAHU028 Value"] : [], diagnostics.Select(Described).Order(StringComparer.Ordinal));
        Assert.All(diagnostics, diagnostic =>
            Assert.Contains("which takes a variable argument list", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    public static TheoryData<Referenced, string, bool> ReferencedVarargConstructors
    {
        get
        {
            var rows = new TheoryData<Referenced, string, bool>();
            foreach (var how in new[] { Referenced.AsProject, Referenced.AsAssembly, Referenced.AsReferenceAssembly })
            {
                rows.Add(how, "public abstract record Choice() { protected Choice(int n, __arglist) : this() { } " +
                    "public sealed record One() : Choice(0, __arglist()); }", true);
                rows.Add(how, "public abstract record Choice { public sealed record One(int N) : Choice { public One(int N, __arglist) : this(N) { } } }", true);
                rows.Add(how, "public sealed record Choice(string Name, __arglist);", true);
                rows.Add(how, "public sealed record Choice(__arglist);", true);
                rows.Add(how, "public sealed record Choice(int N) { public Choice(string text, __arglist) : this(0) { } }", true);
                rows.Add(how, "public sealed record Choice(int N) { private Choice(string text, __arglist) : this(0) { } }", false);
            }

            return rows;
        }
    }

    // A referenced row's key accepts only non-null strings, as a row in source does. A compiled assembly keeps [AllowNull]
    // of the positional Key on the constructor's parameter, not on the out parameter of Deconstruct, and keeps the
    // property's [MaybeNull] and [AllowNull] on the property.
    [Theory]
    [InlineData("[System.Diagnostics.CodeAnalysis.AllowNull] string Key", "Item's Key parameter accepts null.", Referenced.AsProject)]
    [InlineData("[System.Diagnostics.CodeAnalysis.AllowNull] string Key", "Item's Key parameter accepts null.", Referenced.AsAssembly)]
    [InlineData("[System.Diagnostics.CodeAnalysis.AllowNull] string Key", "Item's Key parameter accepts null.", Referenced.AsReferenceAssembly)]
    [InlineData("[property: System.Diagnostics.CodeAnalysis.MaybeNull] string Key", "Item.Key may return null.", Referenced.AsProject)]
    [InlineData("[property: System.Diagnostics.CodeAnalysis.MaybeNull] string Key", "Item.Key may return null.", Referenced.AsAssembly)]
    [InlineData("[property: System.Diagnostics.CodeAnalysis.MaybeNull] string Key", "Item.Key may return null.", Referenced.AsReferenceAssembly)]
    [InlineData("[property: System.Diagnostics.CodeAnalysis.AllowNull] string Key", "Item.Key accepts null.", Referenced.AsProject)]
    [InlineData("[property: System.Diagnostics.CodeAnalysis.AllowNull] string Key", "Item.Key accepts null.", Referenced.AsAssembly)]
    [InlineData("[property: System.Diagnostics.CodeAnalysis.AllowNull] string Key", "Item.Key accepts null.", Referenced.AsReferenceAssembly)]
    public async Task A_referenced_row_whose_key_accepts_or_returns_null_is_reported_on_the_stream(
        string key, string expected, Referenced how)
    {
        var values = Library($$"""
            namespace Referenced;

            public sealed record Item({{key}}, int Count) : AdamE.Oahu.IOahuKeyed;
            """, how);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuKeyedList<Referenced.Item> Items { get; }
            }
            """, values);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU037 Items", Described(diagnostic));
        Assert.Contains($"{expected} A row's key is a string, never null.", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A union whose keyed case passes its own Key to the union's holds a row's key, so [AllowNull] on the union's Key
    // parameter is a row's problem, OAHU037, as it is for the union's Key property, and not OAHU038. A compiled assembly
    // keeps the attribute on the union's protected constructor.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_referenced_union_key_parameter_of_a_keyed_case_that_accepts_null_is_a_row_problem(Referenced how)
    {
        var values = Library("""
            namespace Referenced;

            public abstract record Choice([System.Diagnostics.CodeAnalysis.AllowNull] string Key)
            {
                public sealed record One(string Key, int Count) : Choice(Key), AdamE.Oahu.IOahuKeyed;
            }
            """, how);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Choice> Choice { get; }
            }
            """, values);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU037 Choice", Described(diagnostic));
        Assert.Contains("Choice's Key parameter accepts null. A row's key is a string, never null.", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A compiled assembly does not tell an auto-property an author declared for a positional parameter from the one the
    // compiler generates, so a referenced row's Key of that shape is read as the generated property, with [MaybeNull] on
    // what its getter returns and [AllowNull] on what its setter takes. A Key with accessor bodies is told apart, and is
    // only refused for being redeclared: whether it accepts or returns null is not read.
    [Theory]
    [InlineData("{ [return: System.Diagnostics.CodeAnalysis.MaybeNull] get; init; } = Key;", "OAHU037 Items: Referenced.Item.Key, in Values: Item.Key may return null.", Referenced.AsAssembly)]
    [InlineData("{ [return: System.Diagnostics.CodeAnalysis.MaybeNull] get; init; } = Key;", "OAHU037 Items: Referenced.Item.Key, in Values: Item.Key may return null.", Referenced.AsReferenceAssembly)]
    [InlineData("{ get; [param: System.Diagnostics.CodeAnalysis.AllowNull] init; } = Key;", "OAHU037 Items: Referenced.Item.Key, in Values: Item.Key accepts null.", Referenced.AsAssembly)]
    [InlineData("{ get; [param: System.Diagnostics.CodeAnalysis.AllowNull] init; } = Key;", "OAHU037 Items: Referenced.Item.Key, in Values: Item.Key accepts null.", Referenced.AsReferenceAssembly)]
    [InlineData("{ [return: System.Diagnostics.CodeAnalysis.MaybeNull] get => Text; }", "OAHU025 Items: Referenced.Item.Key, in Values: Item redeclares its positional property Key.", Referenced.AsAssembly)]
    [InlineData("{ [return: System.Diagnostics.CodeAnalysis.MaybeNull] get => Text; }", "OAHU025 Items: Referenced.Item.Key, in Values: Item redeclares its positional property Key.", Referenced.AsReferenceAssembly)]
    public async Task A_referenced_row_key_with_accessors_of_its_own_is_read_as_the_generated_property_only_by_its_shape(
        string property, string expected, Referenced how)
    {
        var values = Library($$"""
            namespace Referenced;

            public sealed record Item(string Key, string Text) : AdamE.Oahu.IOahuKeyed
            {
                public string Key {{property}}
            }
            """, how);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuKeyedList<Referenced.Item> Items { get; }
            }
            """, values);

        var diagnostic = Assert.Single(diagnostics);
        Assert.StartsWith(expected, $"{Described(diagnostic)}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}", StringComparison.Ordinal);
    }

    // Generated code builds a record by naming its fields, so a referenced record has a constructor that takes them by
    // name and type. One whose only marked Deconstruct gives a field no constructor takes is refused.
    [Theory]
    [InlineData("int Other", false)]
    [InlineData("int Other", true)]
    [InlineData("string Length", false)]
    [InlineData("string Length", true)]
    public async Task A_referenced_record_with_no_constructor_that_takes_its_fields_is_refused(string parameter, bool referenceOnly)
    {
        var values = Library($$"""
            namespace Referenced;

            public sealed record Item
            {
                public Item({{parameter}}) { }

                public int Length { get; init; }

                [System.Runtime.CompilerServices.CompilerGenerated]
                public void Deconstruct(out int Length) => Length = 0;
            }
            """, referenceOnly);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
            }
            """, values);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU028 Item", Described(diagnostic));
        Assert.StartsWith("Referenced.Item, in Values: Item has no accessible constructor that takes its fields, (Length).",
            diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // Generated code builds a record by position, each argument of exactly its field's type, so a record may declare
    // other constructors beside its primary one: none of them takes the call. Each record here keeps the rules, and the
    // call that generated code writes binds to the primary constructor, in source and over a compiled assembly.
    [Theory]
    [InlineData("public Item(int N, string Name) : this(Name, N) { }")]
    [InlineData("public Item(string Name, long N) : this(Name, (int)N) { }")]
    [InlineData("public Item(object Name, int N) : this(Name.ToString()!, N) { }")]
    [InlineData("public Item(string Name, int N, int Extra = 0) : this(Name, N) { }")]
    [InlineData("public Item(string Name, params int[] N) : this(Name, N.Length) { }")]
    [InlineData("public Item(in string Name, in int N, bool Twice = false) : this(Name, N) { }")]
    public async Task A_record_with_other_constructors_is_built_by_its_primary_one(string constructor)
    {
        var record = $$"""
            namespace Referenced;

            public sealed record Item(string Name, int N)
            {
                {{constructor}}
            }
            """;
        const string contract = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
            }
            """;
        const string generated = """

            internal static class Generated
            {
                internal static object Build() => new global::Referenced.Item(default(string)!, default(int));
            }
            """;

        foreach (var (inSource, values) in new[] { (true, (MetadataReference?)null), (false, Library(record, false)), (false, Library(record, true)) })
        {
            var source = inSource ? contract + "\n" + record.Replace("namespace Referenced;", "namespace Referenced\n{", StringComparison.Ordinal) + "\n}" : contract;
            Assert.Empty(await Diagnostics(source, values is null ? [] : [values]));

            var compilation = Compile(source + generated, values is null ? [] : [values]);
            Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
            var tree = compilation.SyntaxTrees.Single();
            var call = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Single();
            var bound = (IMethodSymbol)compilation.GetSemanticModel(tree).GetSymbolInfo(call, TestContext.Current.CancellationToken).Symbol!;
            Assert.Equal(["string Name", "int N"], bound.Parameters.Select(parameter => $"{parameter.Type} {parameter.Name}"));
            Assert.All(bound.Parameters, parameter => Assert.Equal(RefKind.None, parameter.RefKind));
        }
    }

    // A constructor of a higher [OverloadResolutionPriority] takes the call generated code writes wherever the fields
    // convert to its parameters: here an int to a long, and the record would be built with N of 0. So it is refused, in
    // source and over a compiled assembly, on the constructor where it is declared, and on the stream over an assembly.
    [Fact]
    public async Task A_constructor_of_a_higher_priority_would_take_the_call_and_is_refused()
    {
        const string record = """
            namespace Referenced;

            public sealed record Item(string Name, int N)
            {
                [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
                public Item(string name, long n) : this(Name: name, N: 0) { }
            }
            """;
        const string contract = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
            }
            """;
        const string generated = """

            internal static class Generated
            {
                internal static object Build() => new global::Referenced.Item(default(string)!, default(int));
            }
            """;
        var inSource = contract + "\n" + record.Replace("namespace Referenced;", "namespace Referenced\n{", StringComparison.Ordinal) + "\n}";

        var compilation = Compile(inSource + generated);
        var tree = compilation.SyntaxTrees.Single();
        var call = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Single();
        var bound = (IMethodSymbol)compilation.GetSemanticModel(tree).GetSymbolInfo(call, TestContext.Current.CancellationToken).Symbol!;
        Assert.Equal(["string name", "long n"], bound.Parameters.Select(parameter => $"{parameter.Type} {parameter.Name}"));

        Assert.Equal(["OAHU028 Item"], (await Diagnostics(inSource)).Select(Described));
        foreach (var referenceOnly in new[] { false, true })
        {
            var diagnostic = Assert.Single(await Diagnostics(contract, Library(record, referenceOnly)));
            Assert.Equal("OAHU028 Item", Described(diagnostic));
            Assert.Equal(
                "Referenced.Item.Item(string, long), in Values: Item has the constructor Referenced.Item.Item(string, long) with " +
                "[OverloadResolutionPriority(1)], above the constructor that takes its fields. Generated code builds the record " +
                "by calling that one with its fields, and this one would take the call wherever they convert to its parameters: " +
                "remove the attribute or lower it.",
                diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }
    }

    // An assembly built before [OverloadResolutionPriority] existed can declare an attribute of that name of its own,
    // with a constructor that takes a params int[], an object, or nothing. The compiler takes a priority only from a
    // constructor that takes one int, so such an attribute gives the constructor none: the call that passes an int takes
    // the constructor that takes the fields, not the one that takes a long, and the record is valid. The contract gets
    // its exporter, and another contract's problem is still reported. Of these, only the object takes an int argument as
    // the one-int constructor does, so only it shows that the parameter's type is checked. The constructor that takes
    // nothing shows that the parameters are counted before the first is read. A params int[] holds an array, which gives
    // no priority even without the constructor's check.
    [Theory]
    [InlineData("params int[] priority", "1", false)]
    [InlineData("params int[] priority", "1", true)]
    [InlineData("object priority", "1", false)]
    [InlineData("object priority", "1", true)]
    [InlineData("", "", false)]
    [InlineData("", "", true)]
    public async Task A_priority_attribute_whose_constructor_takes_no_one_int_gives_no_priority(string parameter, string argument, bool referenceOnly)
    {
        var record = $$"""
            namespace System.Runtime.CompilerServices
            {
                [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Constructor | System.AttributeTargets.Property)]
                public sealed class OverloadResolutionPriorityAttribute : System.Attribute
                {
                    public OverloadResolutionPriorityAttribute({{parameter}}) { }
                }
            }

            namespace Referenced
            {
                public sealed record Shape(int Count)
                {
                    [System.Runtime.CompilerServices.OverloadResolutionPriorityAttribute({{argument}})]
                    public Shape(long count) : this(0) { }
                }
            }
            """;
        const string contracts = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Shape> Shape { get; }
            }

            [OahuContract]
            public interface IOther
            {
                int Count();
            }
            """;
        var library = BuiltBeforeThePriorityAttribute(record, referenceOnly);

        var compilation = Compile("internal static class Built { internal static object Shape() => new Referenced.Shape(1); }", library);
        var tree = compilation.SyntaxTrees.Single();
        var call = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Single();
        var bound = (IMethodSymbol)compilation.GetSemanticModel(tree).GetSymbolInfo(call, TestContext.Current.CancellationToken).Symbol!;
        Assert.Equal(SpecialType.System_Int32, bound.Parameters.Single().Type.SpecialType);

        Assert.Equal(["OAHU012 Count"], (await Diagnostics(contracts, library)).Select(Described));

        var run = Generated.Run(GeneratorCompilations.Create(contracts).AddReferences(library));
        Assert.Equal(["ScreenExporter.g.cs"], run.Files.Select(file => file.HintName));
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("OAHU900", error.Id);
        Assert.Contains("contract IOther", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // Such an attribute can also allow more than one on a method, and the compiler then takes the first. With 1 and then
    // -1, a constructor that takes a long is above the one that takes the fields, and takes the call that passes an int,
    // so the record is refused. With -1 and then 1 it is below, and the record is valid.
    [Theory]
    [InlineData("1", "-1", true)]
    [InlineData("-1", "1", false)]
    public async Task Of_two_priorities_on_a_constructor_the_first_is_taken(string first, string second, bool refused)
    {
        var record = $$"""
            namespace System.Runtime.CompilerServices
            {
                [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Constructor, AllowMultiple = true)]
                public sealed class OverloadResolutionPriorityAttribute : System.Attribute
                {
                    public OverloadResolutionPriorityAttribute(int priority) { }
                }
            }

            namespace Referenced
            {
                public sealed record Shape(int Count)
                {
                    [System.Runtime.CompilerServices.OverloadResolutionPriorityAttribute({{first}})]
                    [System.Runtime.CompilerServices.OverloadResolutionPriorityAttribute({{second}})]
                    public Shape(long count) : this(0) { }
                }
            }
            """;
        const string contract = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Shape> Shape { get; }
            }
            """;
        var library = BuiltBeforeThePriorityAttribute(record, referenceOnly: false);

        var compilation = Compile("internal static class Built { internal static object Shape() => new Referenced.Shape(1); }", library);
        var tree = compilation.SyntaxTrees.Single();
        var call = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Single();
        var bound = (IMethodSymbol)compilation.GetSemanticModel(tree).GetSymbolInfo(call, TestContext.Current.CancellationToken).Symbol!;
        Assert.Equal(refused ? SpecialType.System_Int64 : SpecialType.System_Int32, bound.Parameters.Single().Type.SpecialType);

        Assert.Equal(refused ? ["OAHU028 Shape"] : [], (await Diagnostics(contract, library)).Select(Described));
    }

    // Only [OverloadResolutionPriority] gives a priority: another attribute whose constructor takes one int gives none.
    [Fact]
    public async Task Another_attribute_with_an_int_constructor_gives_no_priority()
    {
        const string source = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Shape> Shape { get; }
            }

            [System.AttributeUsage(System.AttributeTargets.Constructor)]
            public sealed class MarkAttribute(int level) : System.Attribute
            {
                public int Level { get; } = level;
            }

            public sealed record Shape(int Count)
            {
                [Mark(1)]
                public Shape(long count) : this(0) { }
            }
            """;

        Assert.Empty(await Diagnostics(source));
    }

    // So would a union's constructor of a higher priority take the call each case makes to it with its union's
    // parameters, here a string to an object. It is refused on the union's constructor.
    [Fact]
    public async Task A_union_constructor_of_a_higher_priority_would_take_each_cases_call_and_is_refused()
    {
        var compilation = Compile("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Shape> Shape { get; }
            }

            public abstract record Shape(string Label)
            {
                [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
                protected Shape(object label) : this(Label: "") { }

                public sealed record Circle(string Label, double Radius) : Shape(Label);
            }
            """);
        var tree = compilation.SyntaxTrees.Single();
        var call = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<PrimaryConstructorBaseTypeSyntax>().Single();
        var bound = (IMethodSymbol)compilation.GetSemanticModel(tree).GetSymbolInfo(call, TestContext.Current.CancellationToken).Symbol!;
        Assert.Equal(["object label"], bound.Parameters.Select(parameter => $"{parameter.Type} {parameter.Name}"));

        var diagnostic = Assert.Single(await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
        Assert.Equal("OAHU027 Shape", Described(diagnostic));
        Assert.StartsWith("Union Shape has the constructor Shape.Shape(object) with [OverloadResolutionPriority(1)]",
            diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A constructor that takes the fields by in or ref readonly could take the call as well. At one priority the
    // compiler chooses the one that takes a plain argument plainly, and above it the other would take the call, the
    // record built with N of 0. So it is refused like any other: in source on the constructor, and on the stream over a
    // referenced project or assembly. A union's would take each case's call in the same way.
    [Theory]
    [InlineData("in", Referenced.AsProject)]
    [InlineData("in", Referenced.AsAssembly)]
    [InlineData("in", Referenced.AsReferenceAssembly)]
    [InlineData("ref readonly", Referenced.AsProject)]
    [InlineData("ref readonly", Referenced.AsAssembly)]
    [InlineData("ref readonly", Referenced.AsReferenceAssembly)]
    public async Task A_constructor_that_takes_the_fields_by_reference_at_a_higher_priority_would_take_the_call_and_is_refused(
        string modifier, Referenced how)
    {
        var record = $$"""
            namespace Referenced;

            public sealed record Item(string Name, int N = 0)
            {
                [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
                public Item(string Name, {{modifier}} int N) : this(Name) { }
            }

            public abstract record Shape(string Label = "")
            {
                [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
                protected Shape({{modifier}} string Label) : this() { }

                public sealed record Circle(string Label, double Radius) : Shape(Label);
            }
            """;
        const string contract = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
                IOahuState<Referenced.Shape> Shape { get; }
            }
            """;
        var inSource = contract + "\n" + record.Replace("namespace Referenced;", "namespace Referenced\n{", StringComparison.Ordinal) + "\n}";

        var compilation = Compile(inSource + """

            internal static class Generated
            {
                internal static object Build() => new global::Referenced.Item(default(string)!, default(int));
            }
            """);
        var tree = compilation.SyntaxTrees.Single();
        var root = tree.GetRoot(TestContext.Current.CancellationToken);
        var model = compilation.GetSemanticModel(tree);
        foreach (var call in root.DescendantNodes().Where(node => node is ObjectCreationExpressionSyntax or PrimaryConstructorBaseTypeSyntax))
        {
            var bound = (IMethodSymbol)model.GetSymbolInfo(call, TestContext.Current.CancellationToken).Symbol!;
            Assert.NotEqual(RefKind.None, bound.Parameters.Last().RefKind);
        }

        Assert.Equal(["OAHU027 Shape", "OAHU028 Item"], (await Diagnostics(inSource)).Select(Described).Order(StringComparer.Ordinal));
        var diagnostics = await Diagnostics(contract, Library(record, how));
        Assert.Equal(["OAHU027 Shape", "OAHU028 Item"], diagnostics.Select(Described).Order(StringComparer.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith(
            $"Referenced.Item.Item(string, {modifier} int), in Values: Item has the constructor", StringComparison.Ordinal));
    }

    // Where a union's cases are, over two files, each compiled in both orders. Cases all in one declaration keep the rule,
    // whichever it is. Cases in more than one belong in the declaration with the parameter list, and every case outside
    // it is reported; a union with no parameter list has no such declaration, and every case is reported. A case of
    // more than one part is reported for that, and counts toward no declaration.
    public static TheoryData<string, string, string, string[]> CasesAcrossFiles => new()
    {
        {
            "one case in each of two declarations, with no parameter list",
            "public abstract partial record Mode\n{\n    public sealed record On : Mode;\n}",
            "public abstract partial record Mode\n{\n    public sealed record Off : Mode;\n}",
            ["OAHU031 Off", "OAHU031 On"]
        },
        {
            "and a case with a part in each",
            "public abstract partial record Mode\n{\n    public sealed record On : Mode;\n    public sealed partial record Both : Mode;\n}",
            "public abstract partial record Mode\n{\n    public sealed record Off : Mode;\n    public sealed partial record Both : Mode;\n}",
            ["OAHU031 Both", "OAHU031 Off", "OAHU031 On"]
        },
        {
            "two cases in one declaration and one in another, with no parameter list",
            "public abstract partial record Mode\n{\n    public sealed record Auto : Mode;\n}",
            "public abstract partial record Mode\n{\n    public sealed record On : Mode;\n    public sealed record Off : Mode;\n}",
            ["OAHU031 Auto", "OAHU031 Off", "OAHU031 On"]
        },
        {
            "a case outside the declaration with the parameter list",
            "public abstract partial record Mode(int K)\n{\n    public sealed record A(int K) : Mode(K);\n}",
            "public abstract partial record Mode\n{\n    public sealed record B(int K) : Mode(K);\n}",
            ["OAHU031 B"]
        },
        {
            "cases in two declarations, neither with the parameter list",
            "public abstract partial record Mode(int K);\n\npublic abstract partial record Mode\n{\n    public sealed record C(int K) : Mode(K);\n}",
            "public abstract partial record Mode\n{\n    public sealed record A(int K) : Mode(K);\n    public sealed record B(int K) : Mode(K);\n}",
            ["OAHU031 A", "OAHU031 B", "OAHU031 C"]
        },
        {
            "the declaration with the parameter list holding only a part of a case",
            "public abstract partial record Mode(int K)\n{\n    public sealed partial record Shared(int K) : Mode(K);\n}\n\npublic abstract partial record Mode\n{\n    public sealed record C(int K) : Mode(K);\n    public sealed partial record Shared;\n}",
            "public abstract partial record Mode\n{\n    public sealed record A(int K) : Mode(K);\n    public sealed record B(int K) : Mode(K);\n}",
            ["OAHU031 A", "OAHU031 B", "OAHU031 C", "OAHU031 Shared"]
        },
        {
            "all cases in one declaration, not the one with the parameter list",
            "public abstract partial record Mode(int K);",
            "public abstract partial record Mode\n{\n    public sealed record A(int K) : Mode(K);\n    public sealed record B(int K) : Mode(K);\n}",
            []
        },
    };

    [Theory]
    [MemberData(nameof(CasesAcrossFiles))]
    public async Task Where_a_unions_cases_are_is_read_alike_in_either_order_of_the_files(
        string what, string inContract, string inOther, string[] expected)
    {
        var contract = CSharpSyntaxTree.ParseText(
            "using AdamE.Oahu;\n\n[OahuContract]\npublic interface IScreen\n{\n    IOahuState<Mode> Mode { get; }\n}\n\n" + inContract,
            Parse, path: "Contract.cs", cancellationToken: TestContext.Current.CancellationToken);
        var other = CSharpSyntaxTree.ParseText(inOther, Parse, path: "Other.cs", cancellationToken: TestContext.Current.CancellationToken);

        foreach (var trees in new[] { new[] { contract, other }, [other, contract] })
        {
            var compilation = CSharpCompilation.Create(
                "Contracts", trees, References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
            var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()])
                .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

            Assert.True(
                expected.SequenceEqual(diagnostics.Select(Described).Order(StringComparer.Ordinal)),
                $"{what}, {trees[0].FilePath} first: {string.Join(", ", diagnostics.Select(Described).Order(StringComparer.Ordinal))}");
        }
    }

    // A case passes each of its union's parameters, by position or by name in any order, as the case's own parameter of
    // that name. C# binds a named argument by its name, so the order it is written in changes nothing. Names that are
    // another constructor's take the call to that one, though there are as many arguments as the union has parameters.
    [Theory]
    [InlineData("A, B", "")]
    [InlineData("B: B, A: A", "")]
    [InlineData("A, B: B", "")]
    [InlineData("A: A, B: B", "")]
    [InlineData("B, A", "OAHU027 C")]
    [InlineData("A: B, B: A", "OAHU027 C")]
    [InlineData("B: A, A: A", "OAHU027 C")]
    [InlineData("A: A, Extra: Extra", "OAHU027 C")]
    [InlineData("Extra: Extra, A: A", "OAHU027 C")]
    [InlineData("A, Extra: Extra", "OAHU027 C")]
    public async Task A_case_passes_its_unions_parameters_by_position_or_by_name_in_any_order(string arguments, string expected)
    {
        var diagnostics = await Diagnostics($$"""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Row> Row { get; }
            }

            public abstract record Row(string A, string B)
            {
                protected Row(string A, int Extra) : this(A, "") { }

                public sealed record C(string A, string B, int Extra) : Row({{arguments}});
            }
            """);

        Assert.Equal(expected is "" ? [] : [expected], diagnostics.Select(Described));
    }

    // A call that passes each of the union's parameters unchanged, with one more argument, or with one of them twice,
    // binds to another constructor, which may pass the union's own something else. It compiles, and the case is
    // reported.
    [Theory]
    [InlineData("string A, string B, int Extra", "A, B", "")]
    [InlineData("string A, string B, int Extra", "A, B, Extra", "OAHU027 C")]
    [InlineData("string A, string B, int Extra", "A: A, B: B, Extra: Extra", "OAHU027 C")]
    [InlineData("string X, string A, string B", "A, A: A, B: B", "OAHU027 C")]
    public async Task A_case_whose_call_binds_to_another_constructor_does_not_pass_its_unions_parameters(
        string parameters, string arguments, string expected)
    {
        var diagnostics = await Diagnostics($$"""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Row> Row { get; }
            }

            public abstract record Row(string A, string B)
            {
                protected Row({{parameters}}) : this(A, "x") { }

                public sealed record C(string A, string B, int Extra) : Row({{arguments}});
            }
            """);

        Assert.Equal(expected is "" ? [] : [expected], diagnostics.Select(Described));
    }

    // The priority in a message is written the same on every machine, whatever the culture writes a minus sign as.
    [Fact]
    public async Task A_priority_in_a_message_is_written_without_the_culture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "\u2212";
        var current = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            var diagnostic = Assert.Single(await Diagnostics(Edited("a lower priority", [
                "public enum Level",
                "public sealed record Marker\n{\n    [System.Runtime.CompilerServices.OverloadResolutionPriority(-2)]\n    public Marker() { }\n\n    [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)]\n    public Marker(int x = 0) { }\n}\n\npublic enum Level",
                "IOahuState<Level> Level { get; }",
                "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"])));
            Assert.Contains("with [OverloadResolutionPriority(-1)]", diagnostic.GetMessage(culture), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
        }
    }

    // A field-like event keeps its handlers in a field that record equality compares. A referenced record struct shows
    // all of its fields, so a private event is refused as its field, and a public event once, as the event: the same in
    // an editor, which is handed the referenced project and sees a private event but not its field, as in a build,
    // which is handed an assembly and sees the field but not the event.
    [Theory]
    [InlineData("private", Referenced.AsProject)]
    [InlineData("private", Referenced.AsAssembly)]
    [InlineData("private", Referenced.AsReferenceAssembly)]
    [InlineData("public", Referenced.AsProject)]
    [InlineData("public", Referenced.AsAssembly)]
    [InlineData("public", Referenced.AsReferenceAssembly)]
    public async Task A_field_like_event_of_a_referenced_record_struct_is_refused_once_wherever_it_is_read(string access, Referenced how)
    {
        var values = Library($$"""
            namespace Referenced;

            public record struct Item(int N)
            {
                {{access}} event System.Action? Changed;
            }
            """, how);

        const string contract = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
            }
            """;
        var diagnostics = await Diagnostics(contract, values);

        Assert.Equal(["OAHU003 Item", "OAHU025 Item"], diagnostics.Select(Described).Order(StringComparer.Ordinal));
        var compilation = Compile(contract, values);
        var read = ContractValues.Create(compilation)!;
        var (_, problems) = ContractModelBuilder.Build(Assert.Single(read.Contracts(TestContext.Current.CancellationToken)), read, TestContext.Current.CancellationToken);
        Assert.Equal([ContractRules.ReadonlyRecordStructs, ContractRules.RecordState], problems.Select(problem => problem.Rule).Order(StringComparer.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).EndsWith(
            access == "private"
                ? "Item declares the field Changed. All of a record's state is in its primary constructor's parameters: compute anything else with a property that has a body."
                : "Item declares the field-like event Changed, which keeps its handlers in a field that record equality compares. All of a record's state is in its primary constructor's parameters.",
            StringComparison.Ordinal));
    }

    // The mark is an attribute, which an author can put on a Deconstruct of a record with no parameter list. The one the
    // compiler writes is public, returns nothing and gives each field out, and each field is a member of the record by
    // its name and type. A marked one that is not so is refused, with why: generated code would not compile against it.
    [Theory]
    [InlineData("[Marked] public void Deconstruct(out int N) => N = 0;", "gives N, and no member N of that type", false)]
    [InlineData("[Marked] public void Deconstruct(out int N) => N = 0;", "gives N, and no member N of that type", true)]
    [InlineData("public long N { get; init; } [Marked] public void Deconstruct(out int N) => N = 0;", "gives N, and no member N of that type", false)]
    [InlineData("protected int N { get; init; } [Marked] public void Deconstruct(out int N) => N = 0;", "gives N, and no member N of that type", true)]
    [InlineData("public int N() => 0; [Marked] public void Deconstruct(out int N) => N = 0;", "gives N, and no member N of that type", false)]
    [InlineData("public static int N => 0; [Marked] public void Deconstruct(out int N) => N = 0;", "gives N, and no member N of that type", true)]
    [InlineData("public long N; [Marked] public void Deconstruct(out int N) => N = 0;", "gives N, and no member N of that type", false)]
    [InlineData("protected int N; [Marked] public void Deconstruct(out int N) => N = 0;", "gives N, and no member N of that type", true)]
    [InlineData("public int N { get; init; } [Marked] public int Deconstruct(out int N) => N = 0;", "is not the one the compiler writes", false)]
    [InlineData("public int N { get; init; } [Marked] public void Deconstruct(ref int N) { }", "is not the one the compiler writes", true)]
    [InlineData("public int N { get; init; } [Marked] public void Deconstruct<T>(out int N) => N = 0;", "is not the one the compiler writes", false)]
    [InlineData("public int N { get; init; } [Marked] protected void Deconstruct(out int N) => N = 0;", "is not the one the compiler writes", true)]
    public async Task A_referenced_record_whose_marked_Deconstruct_is_not_one_the_compiler_writes_is_refused_on_the_stream(
        string members, string why, bool referenceOnly)
    {
        var values = Library($$"""
            #pragma warning disable CS0628
            namespace Referenced;

            public sealed record Item
            {
                public Item(int N) { }

                {{members.Replace("[Marked]", "[System.Runtime.CompilerServices.CompilerGenerated]", StringComparison.Ordinal)}}
            }
            """, referenceOnly);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
            }
            """, values);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU028 Item", Described(diagnostic));
        Assert.StartsWith($"Referenced.Item, in Values: Referenced.Item has a Deconstruct marked [CompilerGenerated] that {why}",
            diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A field the marked Deconstruct gives is read by its name, so the member of that name the record has or inherits,
    // with a constructor that takes it, is a record generated code can build and read: it compiles.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_referenced_record_whose_marked_Deconstruct_gives_members_it_has_is_read(bool referenceOnly)
    {
        var values = Library("""
            namespace Referenced;

            public sealed record Item
            {
                public Item(int N) => this.N = N;

                public int N { get; init; }

                [System.Runtime.CompilerServices.CompilerGenerated]
                public void Deconstruct(out int N) => N = this.N;
            }
            """, referenceOnly);
        const string contract = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
            }
            """;

        Assert.Empty(await Diagnostics(contract, values));
        Assert.Empty(Compile(contract + """

            internal static class Generated
            {
                internal static int Read(int n) => new global::Referenced.Item(n).N;
            }
            """, values).GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    // A compiled assembly tells a record's fields by the Deconstruct the compiler marks as its own. A second one with the
    // mark leaves them unknown, as it does in source, where the mark is reported on the declaration.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_referenced_record_with_two_Deconstructs_marked_as_the_compilers_is_refused_on_the_stream_that_uses_it(bool referenceOnly)
    {
        var values = Library("""
            namespace Referenced;

            public sealed record Item(string Name)
            {
                [System.Runtime.CompilerServices.CompilerGenerated]
                public void Deconstruct(out int Length) => Length = Name.Length;
            }
            """, referenceOnly);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Item> Item { get; }
            }
            """, values);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU028 Item", Described(diagnostic));
        Assert.StartsWith("Referenced.Item, in Values: Referenced.Item has more than one Deconstruct marked [CompilerGenerated]",
            diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // Before Roslyn 4.2 the compiler marked none of the members it writes for a record, so a compiled assembly does not
    // show a record's fields. Each stream that uses one of its records is refused, with the assembly's one message.
    [Fact]
    public async Task Records_from_an_assembly_compiled_before_Roslyn_4_2_are_refused_on_each_stream_that_uses_one()
    {
        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<LegacyItem> Item { get; }
                IOahuState<LegacyUnion> Union { get; }
                IOahuState<int> Count { get; }
            }
            """, MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CSharp9.dll")));

        Assert.Equal(["OAHU028 Item", "OAHU028 Union"], diagnostics.Select(Described).Order(StringComparer.Ordinal));
        // Each is on a stream, so each says first which record it is.
        Assert.Equal(["LegacyItem, in CSharp9", "LegacyUnion, in CSharp9"],
            diagnostics.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Split(": ")[0]).Order(StringComparer.Ordinal));
        Assert.StartsWith("The assembly CSharp9 was compiled before Roslyn 4.2",
            Assert.Single(diagnostics.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Split(": ", 2)[1]).Distinct()),
            StringComparison.Ordinal);
    }

    // A record whose fields cannot be read is refused for that, and the rules across types do not read it as a record
    // with no fields: a list of it, or of a record that holds it, is not a list of a record that is no bytes.
    [Fact]
    public async Task A_list_of_a_record_whose_fields_cannot_be_read_is_refused_only_for_that()
    {
        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<OahuList<LegacyItem>> Items { get; }
                IOahuState<OahuList<Holder>> Holders { get; }
            }

            public sealed record Holder(LegacyItem Item);
            """, MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CSharp9.dll")));

        Assert.Equal(["OAHU028 Items"], diagnostics.Select(Described));
    }

    private static string Described(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}";

    // A referenced assembly: a reference assembly, as a project reference gives it, or the assembly itself.
    private static MetadataReference Library(string source, bool referenceOnly)
    {
        var library = Values(source);
        using var stream = new MemoryStream();
        var emitted = library.Emit(
            stream,
            options: referenceOnly ? new EmitOptions(metadataOnly: true, includePrivateMembers: false) : null,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    // An assembly as a compiler from before [OverloadResolutionPriority] builds it, with its own attribute of that name.
    // The compiler now fails on such an attribute in source, so the assembly is built with the attribute under a name of
    // the same length, and that name is changed in the assembly's metadata, where it is written once. The source names
    // the attribute in full, so that each use of it is of that one.
    private static MetadataReference BuiltBeforeThePriorityAttribute(string source, bool referenceOnly)
    {
        const string Name = "OverloadResolutionPriorityAttribute";
        const string Stand = "OverloadResolutionPriorityAttributX";
        using var stream = new MemoryStream();
        var emitted = Values(source.Replace(Name, Stand, StringComparison.Ordinal)).Emit(
            stream,
            options: referenceOnly ? new EmitOptions(metadataOnly: true, includePrivateMembers: false) : null,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));

        var image = stream.ToArray();
        var stand = System.Text.Encoding.ASCII.GetBytes(Stand);
        var at = image.AsSpan().IndexOf(stand);
        Assert.True(at >= 0 && image.AsSpan(at + 1).IndexOf(stand) < 0);
        System.Text.Encoding.ASCII.GetBytes(Name).CopyTo(image, at);
        return MetadataReference.CreateFromImage(image);
    }

    // A referenced project as an editor is handed it, with its source, or as one of its assemblies, as a build is.
    private static MetadataReference Library(string source, Referenced how) =>
        how == Referenced.AsProject ? Values(source).ToMetadataReference() : Library(source, how == Referenced.AsReferenceAssembly);

    private static CSharpCompilation Values(string source) =>
        CSharpCompilation.Create(
            "Values",
            [CSharpSyntaxTree.ParseText(source, Parse, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    // Nothing the model does for a type with a problem goes back to a call for each type. A chain too long for the
    // thread's stack, with a problem in every record, is read over source and over a compiled assembly, and the uses of
    // the deepest problem are all there: from the field that holds its record up to the contract's stream. If one of
    // these goes wrong the test host dies with "Stack overflow", as ContractModelTests says of its own chains.
    [Fact]
    public void A_chain_of_types_too_long_for_the_stack_is_read_with_a_problem_in_every_record()
    {
        const int Length = 1_500;
        var source = new System.Text.StringBuilder(
            "using AdamE.Oahu;\n[OahuContract]\npublic interface IDeep { IOahuState<T0?> Top { get; } }\n");
        for (var i = 0; i < Length; i++)
            source.Append(CultureInfo.InvariantCulture, $"public sealed record T{i}(T{i + 1} Next) {{ public int Extra {{ get => 0; set {{ }} }} }}\n");
        source.Append(CultureInfo.InvariantCulture, $"public sealed record T{Length}(int End) {{ public int Extra {{ get => 0; set {{ }} }} }}\n");

        foreach (var compilation in new Compilation[] { Compile(source.ToString()), ContractModelTests.OverCompiledTypes(source.ToString()) })
        {
            var (problems, uses) = ContractModelTests.OnASmallStack(() =>
            {
                var (_, problems) = ContractModelBuilder.Build(
                    compilation.GetTypeByMetadataName("IDeep")!, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
                return (problems, problems[problems.Length - 1].Uses.ToArray());
            });

            Assert.Equal(
                Enumerable.Range(0, Length + 1).Select(i => $"{ContractRules.NoSetters} T{i}.Extra"),
                problems.Select(problem => $"{problem.Rule} {problem.Symbol.ContainingType.Name}.{problem.Symbol.Name}"));
            Assert.Equal(
                Enumerable.Range(0, Length).Reverse().Select(i => $"T{i}.Next").Append("IDeep.Top"),
                uses.Select(use => $"{use.ContainingType.Name}.{use.Name}"));
        }
    }

    private static CSharpCompilation Compile(string source, params MetadataReference[] more) =>
        CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, Parse, cancellationToken: TestContext.Current.CancellationToken)],
            [.. References, .. more],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    // The analyzer's diagnostics on a source that compiles, with nullable annotations enabled.
    internal static async Task<ImmutableArray<Diagnostic>> Diagnostics(string source, params MetadataReference[] more)
    {
        var compilation = Compile(source, more);
        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        return await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }
}
