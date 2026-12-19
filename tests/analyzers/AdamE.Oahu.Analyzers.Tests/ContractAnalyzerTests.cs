using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The analyzer places and prints the problems the model finds. For each it reports one diagnostic, with the rule's
/// own ID, where the problem's own <see cref="ModelProblem.Place"/> says, from the type that owns it, so that an editor
/// shows it in the document it is in. The rules themselves are the model's, in <see cref="ContractRulesTests"/>.
/// </summary>
public sealed class ContractAnalyzerTests
{
    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    [Fact]
    public async Task A_contract_that_keeps_the_rules_has_no_diagnostic()
    {
        Assert.Empty(await Diagnostics(ContractRulesTests.Valid));
    }

    [Fact]
    public async Task Exporter_lookup_warns_only_when_it_infers_an_unregistered_class()
    {
        var compilation = Compiled("""
            using AdamE.Oahu.Hosting;
            using static AdamE.Oahu.Hosting.OahuExporter;

            [assembly: RegisteredFactory]
            public interface IScreen { }
            public class Screen : IScreen { }
            public sealed class Registered : Screen { }
            public sealed class RegisteredFactory : OahuExporterRegistrationAttribute<Registered>
            {
                public override OahuExporter CreateExporter(Registered model) => throw new System.NotImplementedException();
            }

            public static class Host
            {
                public static void Test<T>(Screen screen, IScreen contract, Registered registered, T generic) where T : class
                {
                    _ = OahuExporter.Create(screen);
                    _ = Create(viewModel: screen);
                    _ = OahuExporter.Create<IScreen>(screen);
                    _ = OahuExporter.Create<Screen>(screen);
                    _ = OahuExporter.Create(contract);
                    _ = OahuExporter.Create(generic);
                    _ = OahuExporter.Create(registered);
                    _ = Unrelated.Create(screen);
                }
            }
            public static class Unrelated { public static T Create<T>(T value) => value; }
            """);
        Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, diagnostics.Length);
        var tree = Assert.Single(compilation.SyntaxTrees);
        var calls = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Take(2);
        Assert.Equal(calls.Select(call => call.Expression.GetLastToken().SpanStart),
            diagnostics.Select(diagnostic => diagnostic.Location.SourceSpan.Start).Order());
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("OAHU100", diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
            Assert.Equal(
                "OahuExporter.Create infers the class 'Screen', which has no exporter registration. Specify the contract interface as the type argument.",
                diagnostic.GetMessage(CultureInfo.InvariantCulture));
        });
    }

    // The test loop's Mount looks up the exporter as Create does, and carries the same marker, so it is read by the same rules.
    [Fact]
    public async Task Test_loop_mount_warns_only_when_it_infers_an_unregistered_class()
    {
        var compilation = WithTestLoop(Compiled("""
            using System;
            using AdamE.Oahu.Hosting;
            using AdamE.Oahu.Testing;

            [assembly: RegisteredFactory]
            public interface IScreen { }
            public class Screen : IScreen { }
            public sealed class Registered : Screen { }
            public sealed class RegisteredFactory : OahuExporterRegistrationAttribute<Registered>
            {
                public override OahuExporter CreateExporter(Registered model) => throw new NotImplementedException();
            }

            public static class Host
            {
                public static void Test<T>(OahuTestLoop test, Screen screen, IScreen contract, Registered registered, T generic,
                    IDisposable owned, Unrelated unrelated) where T : class
                {
                    _ = test.Mount(screen);
                    _ = test.Mount(viewModel: screen);
                    _ = test.Mount(screen, owned);
                    _ = test?.Mount(screen);
                    _ = test.Mount<IScreen>(screen);
                    _ = test.Mount<Screen>(screen);
                    _ = test.Mount<IScreen>(screen, owned);
                    _ = test.Mount(contract);
                    _ = test.Mount(contract, owned);
                    _ = test.Mount(generic);
                    _ = test.Mount(registered);
                    _ = test.Mount(registered, owned);
                    _ = unrelated.Mount(screen);
                    _ = unrelated.Mount(screen, owned);
                }
            }
            public sealed class Unrelated { public T Mount<T>(T value, IDisposable? owned = null) => value; }
            """));
        Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, diagnostics.Length);
        var tree = Assert.Single(compilation.SyntaxTrees);
        var calls = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Take(4);
        Assert.Equal(calls.Select(call => call.Expression.GetLastToken().SpanStart),
            diagnostics.Select(diagnostic => diagnostic.Location.SourceSpan.Start).Order());
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("OAHU100", diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
            Assert.Equal(
                "OahuTestLoop.Mount infers the class 'Screen', which has no exporter registration. Specify the contract interface as the type argument.",
                diagnostic.GetMessage(CultureInfo.InvariantCulture));
        });
    }

    // The overload that builds the view model with a scope carries the same marker, so a factory that returns an
    // unregistered class infers it.
    [Fact]
    public async Task Test_loop_mount_of_a_factory_warns_only_when_it_infers_an_unregistered_class()
    {
        var compilation = WithTestLoop(Compiled("""
            using AdamE.Oahu;
            using AdamE.Oahu.Testing;
            public interface IScreen { }
            public class Screen(OahuScope scope) : IScreen { public OahuScope Scope { get; } = scope; }
            public static class Host
            {
                public static void Test(OahuTestLoop test)
                {
                    _ = test.Mount(scope => new Screen(scope));
                    _ = test.Mount<IScreen>(scope => new Screen(scope));
                }
            }
            """));
        await AssertLookupWarnings(compilation, "Mount(scope => new Screen(scope))");
    }

    [Fact]
    public async Task Test_loop_mount_method_groups_warn_at_the_inferred_reference()
    {
        var compilation = WithTestLoop(Compiled("""
            using System;
            using AdamE.Oahu;
            using AdamE.Oahu.Testing;
            public interface IScreen { }
            public class Screen : IScreen { }
            public static class Host
            {
                public static void Test(OahuTestLoop test)
                {
                    Func<Screen, IDisposable?, OahuMount> inferred = test.Mount;
                    Func<Screen, IDisposable?, OahuMount> explicitClass = test.Mount<Screen>;
                    Func<IScreen, IDisposable?, OahuMount> contract = test.Mount;
                }
            }
            """));
        await AssertLookupWarnings(compilation, "inferred =");
    }

    // A method is read as a lookup by the marker alone. A test loop the project declares itself, with the full name and
    // the Mount of the real one but no marker, is not read.
    [Fact]
    public async Task An_unmarked_method_of_a_lookups_shape_is_not_read()
    {
        var compilation = Compiled("""
            using System;
            using AdamE.Oahu.Hosting;
            namespace AdamE.Oahu.Testing
            {
                public sealed class OahuTestLoop { public T Mount<T>(T viewModel, IDisposable? owned = null) => viewModel; }
            }
            public class Screen { }
            public static class Host
            {
                public static void Test(AdamE.Oahu.Testing.OahuTestLoop test, Screen screen)
                {
                    _ = test.Mount(screen);
                    _ = OahuExporter.Create(screen);
                }
            }
            """);
        await AssertLookupWarnings(compilation, "Create(screen)");
    }

    // A host's method that wraps the lookup marks its type parameter, and is read wherever the view model is among its
    // parameters, from a library a test compiles, referenced as a project or as a compiled or reference assembly.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_marked_method_of_a_referenced_library_is_a_lookup(Referenced how)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var library = Compile("Screens", [CSharpSyntaxTree.ParseText("""
            using System;
            using AdamE.Oahu.Hosting;
            [assembly: RegisteredFactory]
            public interface IScreen { }
            public class Screen : IScreen { }
            public sealed class Registered : Screen { }
            public sealed class RegisteredFactory : OahuExporterRegistrationAttribute<Registered>
            {
                public override OahuExporter CreateExporter(Registered model) => throw new NotImplementedException();
            }
            public sealed class Screens
            {
                public T Mount<[OahuContractLookup] T>(int id, T viewModel, IDisposable? owned = null) where T : class => viewModel;
                public T First<[OahuContractLookup] T>(T[] viewModels) where T : class => viewModels[0];
            }
            """, path: "Screens.cs", cancellationToken: cancellationToken)]);
        Assert.DoesNotContain(library.GetDiagnostics(cancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        var host = Compile("Host", [CSharpSyntaxTree.ParseText("""
            using System;
            public static class Host
            {
                public static void Test(Screens screens, Screens? maybe, Screen screen, IScreen contract, Registered registered)
                {
                    _ = screens.Mount(1, screen);
                    _ = maybe?.Mount(2, screen);
                    _ = screens.Mount<IScreen>(3, screen);
                    _ = screens.Mount<Screen>(4, screen);
                    _ = screens.Mount(5, contract);
                    _ = screens.Mount(6, registered);
                    _ = screens.First(new[] { screen });
                    Func<int, Screen, IDisposable?, Screen> group = screens.Mount;
                    Func<int, Screen, IDisposable?, Screen> explicitGroup = screens.Mount<Screen>;
                }
            }
            """, path: "Host.cs", cancellationToken: cancellationToken)]).AddReferences(Refer(library, how));
        await AssertLookupWarnings(host, "Mount(1,", "Mount(2,", "First(", "group =");
        Assert.Equal(
            [
                "_ = screens.Mount(1, screen); Screens.Mount infers the class 'Screen'",
                "_ = maybe?.Mount(2, screen); Screens.Mount infers the class 'Screen'",
                "_ = screens.First(new[] { screen }); Screens.First infers the class 'Screen'",
                "Func<int, Screen, IDisposable?, Screen> group = screens.Mount; Screens.Mount infers the class 'Screen'",
            ],
            await LookupMessages(host));
    }

    // A method the project declares is read by its marker as one from a library is. Each marked type parameter is read,
    // and only those; a marker on a type's type parameter, or an attribute of the marker's name from another namespace,
    // is not read. The method is named by the type that declares it and its own name: an extension method by its static
    // class, a local function by the type it is in, and a member of a generic or nested type by that type's own name.
    [Fact]
    public async Task A_marked_method_the_project_declares_is_a_lookup()
    {
        var compilation = Compiled("""
            using System;
            using AdamE.Oahu.Hosting;
            public interface IScreen { }
            public class Screen : IScreen { }
            public class Other { }
            public static class Screens
            {
                public static T Show<[OahuContractLookup] T>(T viewModel) where T : class => viewModel;
                public static void Pair<[OahuContractLookup] T, [OahuContractLookup] U>(T first, U second) { }
                public static void Half<T, [OahuContractLookup] U>(T first, U second) { }
                public static T Present<[OahuContractLookup] T>(this T viewModel) where T : class => viewModel;
            }
            public class Outer<TOuter> { public static class Inner { public static T Open<[OahuContractLookup] T>(T viewModel) => viewModel; } }
            public static class Typed<[OahuContractLookup] T> { public static U Open<U>(T owner, U viewModel) => viewModel; }
            namespace Elsewhere
            {
                [AttributeUsage(AttributeTargets.GenericParameter)]
                public sealed class OahuContractLookupAttribute : Attribute { }
                public static class Lookalike { public static T Show<[OahuContractLookup] T>(T viewModel) => viewModel; }
            }
            public class Host
            {
                public void Test(Screen screen, IScreen contract, Other other)
                {
                    _ = Screens.Show(screen);
                    _ = Screens.Show(contract);
                    _ = Screens.Show<Screen>(screen);
                    Screens.Pair(screen, other);
                    Screens.Pair(contract, other);
                    Screens.Half(screen, contract);
                    Screens.Half(contract, screen);
                    _ = screen.Present();
                    _ = Outer<int>.Inner.Open(screen);
                    _ = Typed<Screen>.Open(screen, contract);
                    _ = Typed<IScreen>.Open(contract, screen);
                    _ = Elsewhere.Lookalike.Show(screen);
                    _ = Local(screen);
                    Func<Screen, Screen> group = Screens.Show;
                    Func<Screen> extensionGroup = screen.Present;

                    T Local<[OahuContractLookup] T>(T viewModel) => viewModel;
                }
            }
            """);
        Assert.Equal(
            [
                "_ = Screens.Show(screen); Screens.Show infers the class 'Screen'",
                "Screens.Pair(screen, other); Screens.Pair infers the class 'Other'",
                "Screens.Pair(screen, other); Screens.Pair infers the class 'Screen'",
                "Screens.Pair(contract, other); Screens.Pair infers the class 'Other'",
                "Screens.Half(contract, screen); Screens.Half infers the class 'Screen'",
                "_ = screen.Present(); Screens.Present infers the class 'Screen'",
                "_ = Outer<int>.Inner.Open(screen); Inner.Open infers the class 'Screen'",
                "_ = Local(screen); Host.Local infers the class 'Screen'",
                "Func<Screen, Screen> group = Screens.Show; Screens.Show infers the class 'Screen'",
                "Func<Screen> extensionGroup = screen.Present; Screens.Present infers the class 'Screen'",
            ],
            await LookupMessages(compilation));
    }

    // C# does not carry the attributes of a type parameter to an override or an implementation, so a method is read as
    // a lookup when the method it overrides, at any depth, or an interface method it implements, also through a generic
    // interface, marks the type parameter. A call to an explicit implementation is a call to the interface's method. A
    // partial method is marked when either part marks it. A method of the same name that implements nothing marked is
    // not read.
    [Fact]
    public async Task A_method_that_overrides_or_implements_a_marked_method_is_a_lookup()
    {
        var compilation = Compiled("""
            using AdamE.Oahu.Hosting;
            public interface IScreen { }
            public class Screen : IScreen { }
            public interface IHost { T Mount<[OahuContractLookup] T>(T viewModel) where T : class; }
            public interface IHost<TScreen> { T Mount<[OahuContractLookup] T>(TScreen screen, T viewModel) where T : class; }
            public sealed class Implicit : IHost
            {
                public T Mount<T>(T viewModel) where T : class => viewModel;
                public T Mount<T>(int id, T viewModel) where T : class => viewModel;
            }
            public sealed class Explicit : IHost
            {
                T IHost.Mount<T>(T viewModel) => viewModel;
                public T Mount<T>(T viewModel) where T : class => viewModel;
            }
            public sealed class Typed : IHost<Screen> { public T Mount<T>(Screen screen, T viewModel) where T : class => viewModel; }
            public abstract class Base { public abstract T Mount<[OahuContractLookup] T>(T viewModel) where T : class; }
            public class Middle : Base { public override T Mount<T>(T viewModel) => viewModel; }
            public sealed class Last : Middle { public override T Mount<T>(T viewModel) => viewModel; }
            public static partial class Parts
            {
                public static partial T Show<T>(T viewModel) where T : class;
                public static partial T Show<[OahuContractLookup] T>(T viewModel) where T : class => viewModel;
                public static partial T Plain<T>(T viewModel) where T : class;
                public static partial T Plain<T>(T viewModel) where T : class => viewModel;
            }
            public static class Host
            {
                public static void Test(Implicit @implicit, Explicit @explicit, Typed typed, Middle middle, Last last, Screen screen, IScreen contract)
                {
                    _ = @implicit.Mount(screen);
                    _ = @implicit.Mount(contract);
                    _ = @implicit.Mount<Screen>(screen);
                    _ = @implicit.Mount(1, screen);
                    _ = ((IHost)@explicit).Mount(screen);
                    _ = @explicit.Mount(screen);
                    _ = typed.Mount(screen, screen);
                    _ = middle.Mount(screen);
                    _ = last.Mount(screen);
                    _ = Parts.Show(screen);
                    _ = Parts.Plain(screen);
                }
            }
            """);
        Assert.Equal(
            [
                "_ = @implicit.Mount(screen); Implicit.Mount infers the class 'Screen'",
                "_ = ((IHost)@explicit).Mount(screen); IHost.Mount infers the class 'Screen'",
                "_ = typed.Mount(screen, screen); Typed.Mount infers the class 'Screen'",
                "_ = middle.Mount(screen); Middle.Mount infers the class 'Screen'",
                "_ = last.Mount(screen); Last.Mount infers the class 'Screen'",
                "_ = Parts.Show(screen); Parts.Show infers the class 'Screen'",
            ],
            await LookupMessages(compilation));
    }

    // A method that implements a marked interface method only for a type derived from the one that declares it, as
    // B's Mount does for D : B, IHost, is read through the type of the receiver it is called on: a receiver typed as D or
    // a class derived from it, the implicit this inside D, and a method group on such a receiver. A receiver typed as B
    // is not read, as B implements nothing marked. A receiver of a type parameter constrained to IHost calls IHost's
    // marked method itself. A call on a class that overrides a virtual method and declares IHost binds to the override.
    // A receiver of a type parameter is read through every class reached through its constraints, also through another
    // type parameter: U is constrained to D, V to U, and X reaches B through W before D through U. Y, constrained to D
    // and IHost, calls B's method, which hides IHost's. A call on Z, constrained only to an interface that marks
    // nothing, is not a lookup. Q, constrained to C and IHost where C : B does not declare IHost, also calls B's method,
    // and is not read: its interface constraint is not, as whether B's method would implement IHost's for a class
    // derived from C cannot be asked of a type parameter.
    [Fact]
    public async Task A_method_that_implements_a_marked_method_for_the_receivers_type_is_a_lookup()
    {
        var compilation = Compiled("""
            using System;
            using AdamE.Oahu.Hosting;
            public interface IScreen { }
            public class Screen : IScreen { }
            public interface IHost { T Mount<[OahuContractLookup] T>(T viewModel) where T : class; }
            public interface IPlain { T Mount<T>(T viewModel) where T : class; }
            public class B { public T Mount<T>(T viewModel) where T : class => viewModel; }
            public class D : B, IHost
            {
                public void Inside(Screen screen)
                {
                    _ = Mount(screen);
                    _ = this.Mount(screen);
                }
            }
            public sealed class E : D { }
            public class C : B { }
            public class VirtualBase { public virtual T Mount<T>(T viewModel) where T : class => viewModel; }
            public sealed class Overriding : VirtualBase, IHost { public override T Mount<T>(T viewModel) => viewModel; }
            public static class Host
            {
                public static void Test<T>(D d, B b, E e, T t, Overriding overriding, Screen screen, IScreen contract) where T : IHost
                {
                    _ = d.Mount(screen);
                    _ = d.Mount(contract);
                    _ = d.Mount<Screen>(screen);
                    _ = b.Mount(screen);
                    B viaBase = new D();
                    _ = viaBase.Mount(screen);
                    _ = e.Mount(screen);
                    _ = t.Mount(screen);
                    Func<Screen, Screen> group = d.Mount;
                    Func<Screen, Screen> baseGroup = b.Mount;
                    _ = overriding.Mount(screen);
                }

                public static void Constrained<U, V, W, X, Y, Z, Q>(U u, V v, X x, Y y, Z z, Q q, Screen screen)
                    where U : D where V : U where W : B where X : W, U where Y : D, IHost where Z : IPlain where Q : C, IHost
                {
                    _ = u.Mount(screen);
                    _ = v.Mount(screen);
                    Func<Screen, Screen> constrainedGroup = u.Mount;
                    _ = x.Mount(screen);
                    _ = y.Mount(screen);
                    _ = z.Mount(screen);
                    _ = q.Mount(screen);
                }
            }
            """);
        Assert.Equal(
            [
                "_ = Mount(screen); B.Mount infers the class 'Screen'",
                "_ = this.Mount(screen); B.Mount infers the class 'Screen'",
                "_ = d.Mount(screen); B.Mount infers the class 'Screen'",
                "_ = e.Mount(screen); B.Mount infers the class 'Screen'",
                "_ = t.Mount(screen); IHost.Mount infers the class 'Screen'",
                "Func<Screen, Screen> group = d.Mount; B.Mount infers the class 'Screen'",
                "_ = overriding.Mount(screen); Overriding.Mount infers the class 'Screen'",
                "_ = u.Mount(screen); B.Mount infers the class 'Screen'",
                "_ = v.Mount(screen); B.Mount infers the class 'Screen'",
                "Func<Screen, Screen> constrainedGroup = u.Mount; B.Mount infers the class 'Screen'",
                "_ = x.Mount(screen); B.Mount infers the class 'Screen'",
                "_ = y.Mount(screen); B.Mount infers the class 'Screen'",
            ],
            await LookupMessages(compilation));
    }

    // A base class's method whose own type parameter carries the marker is a lookup on every receiver, also on a type
    // parameter that gets IHost only from its own interface constraint, beside a class that does not declare IHost.
    [Fact]
    public async Task A_base_class_method_marked_itself_is_a_lookup_on_a_type_parameter_constrained_to_an_interface()
    {
        var compilation = Compiled("""
            using AdamE.Oahu.Hosting;
            public class Screen { }
            public interface IHost { T Mount<[OahuContractLookup] T>(T viewModel) where T : class; }
            public class B { public T Mount<[OahuContractLookup] T>(T viewModel) where T : class => viewModel; }
            public class C : B { }
            public static class Host
            {
                public static void Constrained<Y>(Y y, Screen screen) where Y : C, IHost
                {
                    _ = y.Mount(screen);
                }
            }
            """);
        Assert.Equal(
            ["_ = y.Mount(screen); B.Mount infers the class 'Screen'"],
            await LookupMessages(compilation));
    }

    // Only written calls and method-group conversions are read. The calls C# makes for the code are not: a collection
    // initializer's Add, a query clause's method, the Cast of a range variable whose type is written, an interpolated
    // string handler's AppendFormatted, and the calls of a collection expression, foreach, await and a deconstruction.
    // The same methods called as written are read.
    [Fact]
    public async Task Calls_csharp_makes_for_the_code_are_not_read()
    {
        var compilation = Compiled("""
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using AdamE.Oahu.Hosting;
            public interface IScreen { }
            public class Screen : IScreen { }
            public sealed class HostScreens : IEnumerable
            {
                public void Add<[OahuContractLookup] T>(T viewModel) where T : class { }
                public IEnumerator GetEnumerator() => throw new NotImplementedException();
            }
            public sealed class Source
            {
                public Source Select<[OahuContractLookup] T>(Func<int, T> selector) where T : class => this;
                public Typed<T> Cast<[OahuContractLookup] T>() where T : class => new();
            }
            public sealed class Typed<T>
            {
                public Typed<U> Select<U>(Func<T, U> selector) => new();
            }
            public static class Patterns
            {
                public static IEnumerator<int> GetEnumerator<[OahuContractLookup] T>(this T viewModel) where T : class => throw new NotImplementedException();
                public static Awaiter GetAwaiter<[OahuContractLookup] T>(this T viewModel) where T : class => default;
                public static void Deconstruct<[OahuContractLookup] T>(this T viewModel, out int first, out int second) where T : class { first = 0; second = 0; }
            }
            public struct Awaiter : INotifyCompletion
            {
                public bool IsCompleted => true;
                public void GetResult() { }
                public void OnCompleted(Action continuation) { }
            }
            [InterpolatedStringHandler]
            public ref struct Handler
            {
                public Handler(int literalLength, int formattedCount) { }
                public void AppendLiteral(string literal) { }
                public void AppendFormatted<[OahuContractLookup] T>(T value) { }
            }
            public static class Host
            {
                public static void Log(Handler handler) { }
                public static async Task Test(Screen screen, IScreen contract, Source source)
                {
                    _ = new HostScreens { screen, Make() };
                    _ = from i in source select new Screen();
                    _ = from Screen s in source select s;
                    HostScreens expression = [screen];
                    foreach (var item in screen) { }
                    await screen;
                    var (first, second) = screen;
                    Log($"{screen}");
                    new HostScreens().Add(screen);
                    _ = source.Select(i => new Screen());
                    _ = screen.GetEnumerator();
                }
                private static Screen Make() => new();
            }
            """);
        Assert.Equal(
            [
                "new HostScreens().Add(screen); HostScreens.Add infers the class 'Screen'",
                "_ = source.Select(i => new Screen()); Source.Select infers the class 'Screen'",
                "_ = screen.GetEnumerator(); Patterns.GetEnumerator infers the class 'Screen'",
            ],
            await LookupMessages(compilation));
    }

    // In a C# 14 extension block, a marker is read on the extension method's own type parameter, in the instance form,
    // the static form and a method group of either, and the method is named by the static class that declares the block,
    // as a classic extension method is. A marker on the block's type parameter is not read, in any form, though the
    // static form's method takes the block's type parameters first. The same holds for a block the project declares and
    // one in a referenced library.
    [Theory]
    [InlineData(null)]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task An_extension_blocks_marker_is_read_on_its_methods_own_type_parameter(Referenced? how)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var declarations = """
            using AdamE.Oahu.Hosting;
            public class Screen { }
            public class Other { }
            public static class Helpers
            {
                extension<[OahuContractLookup] T>(T model) where T : class
                {
                    public void Ping() { }
                    public void Plain<U>(U value) { }
                    public void Show<[OahuContractLookup] U>(U value) where U : class { }
                }
                extension<T>(T model)
                {
                    public void Present<[OahuContractLookup] U>(U value) where U : class { }
                }
                public static void Classic<[OahuContractLookup] T>(this T model) where T : class { }
            }
            """;
        var calls = """
            using System;
            public static class Host
            {
                public static void Test(Screen screen, Other other)
                {
                    screen.Ping();
                    Helpers.Ping(screen);
                    Action ping = screen.Ping;
                    Action<Screen> staticPing = Helpers.Ping;
                    screen.Plain(other);
                    Helpers.Plain(screen, other);
                    screen.Show(other);
                    Helpers.Show(screen, other);
                    Action<Other> show = screen.Show;
                    Action<Screen, Other> staticShow = Helpers.Show;
                    Helpers.Show<Screen, Other>(screen, other);
                    screen.Present(other);
                    Helpers.Present(screen, other);
                    Action<Other> present = screen.Present;
                    screen.Classic();
                    Helpers.Classic(screen);
                }
            }
            """;
        CSharpCompilation host;
        if (how is not { } referenced)
        {
            host = Compile("Host", [
                CSharpSyntaxTree.ParseText(declarations, path: "Helpers.cs", cancellationToken: cancellationToken),
                CSharpSyntaxTree.ParseText(calls, path: "Host.cs", cancellationToken: cancellationToken)]);
        }
        else
        {
            var library = Compile("Helpers", [CSharpSyntaxTree.ParseText(declarations, path: "Helpers.cs", cancellationToken: cancellationToken)]);
            Assert.DoesNotContain(library.GetDiagnostics(cancellationToken), d => d.Severity == DiagnosticSeverity.Error);
            host = Compile("Host", [CSharpSyntaxTree.ParseText(calls, path: "Host.cs", cancellationToken: cancellationToken)])
                .AddReferences(Refer(library, referenced));
        }

        Assert.Equal(
            [
                "screen.Show(other); Helpers.Show infers the class 'Other'",
                "Helpers.Show(screen, other); Helpers.Show infers the class 'Other'",
                "Action<Other> show = screen.Show; Helpers.Show infers the class 'Other'",
                "Action<Screen, Other> staticShow = Helpers.Show; Helpers.Show infers the class 'Other'",
                "screen.Present(other); Helpers.Present infers the class 'Other'",
                "Helpers.Present(screen, other); Helpers.Present infers the class 'Other'",
                "Action<Other> present = screen.Present; Helpers.Present infers the class 'Other'",
                "screen.Classic(); Helpers.Classic infers the class 'Screen'",
                "Helpers.Classic(screen); Helpers.Classic infers the class 'Screen'",
            ],
            await LookupMessages(host));
    }

    // A class that implements a marked interface method with a virtual method it inherits, as Derived : Base, IHost
    // does with Base's Mount, passes the slot to its derived classes: a call on Final, which overrides Mount, binds to
    // Final's override while the interface still maps to Base's Mount, and is read as a lookup, as a method group on
    // Final is. A Mount that Hiding declares with new is another method, and is not read. A class that re-declares IHost
    // and overrides Mount implements it with its override.
    [Fact]
    public async Task An_override_of_a_method_that_implements_a_marked_method_for_the_receivers_type_is_a_lookup()
    {
        var compilation = Compiled("""
            using System;
            using AdamE.Oahu.Hosting;
            public class Screen { }
            public interface IHost { T Mount<[OahuContractLookup] T>(T viewModel) where T : class; }
            public class Base { public virtual T Mount<T>(T viewModel) where T : class => viewModel; }
            public class Derived : Base, IHost { }
            public class Final : Derived { public override T Mount<T>(T viewModel) => viewModel; }
            public sealed class AfterFinal : Final { }
            public sealed class Hiding : Derived { public new T Mount<T>(T viewModel) where T : class => viewModel; }
            public sealed class Redeclared : Derived, IHost { public override T Mount<T>(T viewModel) => viewModel; }
            public sealed class Sealed : Derived { public sealed override T Mount<T>(T viewModel) => viewModel; }
            public static class Host
            {
                public static void Test(Base @base, Derived derived, Final final, AfterFinal afterFinal, Hiding hiding,
                    Redeclared redeclared, Sealed @sealed, Screen screen)
                {
                    _ = @base.Mount(screen);
                    _ = derived.Mount(screen);
                    _ = final.Mount(screen);
                    Func<Screen, Screen> group = final.Mount;
                    _ = afterFinal.Mount(screen);
                    _ = hiding.Mount(screen);
                    _ = redeclared.Mount(screen);
                    _ = @sealed.Mount(screen);
                }
            }
            """);
        Assert.Equal(
            [
                "_ = derived.Mount(screen); Base.Mount infers the class 'Screen'",
                "_ = final.Mount(screen); Final.Mount infers the class 'Screen'",
                "Func<Screen, Screen> group = final.Mount; Final.Mount infers the class 'Screen'",
                "_ = afterFinal.Mount(screen); Final.Mount infers the class 'Screen'",
                "_ = redeclared.Mount(screen); Redeclared.Mount infers the class 'Screen'",
                "_ = @sealed.Mount(screen); Sealed.Mount infers the class 'Screen'",
            ],
            await LookupMessages(compilation));
    }

    // The other ways a base class that declares IHost passes it down. An override of its implementing method is read
    // through the method it overrides. A method declared with new is read only on a class that re-declares IHost, which
    // the new method then implements. A class that re-implements IHost explicitly leaves a call on it bound to the base
    // class's method: that method still implements IHost for the base class, and is read; a public method of a class
    // that implements nothing is not read even when a derived class implements IHost explicitly.
    [Fact]
    public async Task A_method_that_implements_a_marked_method_for_a_base_class_keeps_it_through_overrides_only()
    {
        var compilation = Compiled("""
            using AdamE.Oahu.Hosting;
            public class Screen { }
            public interface IHost { T Mount<[OahuContractLookup] T>(T viewModel) where T : class; }
            public class Implementing : IHost { public virtual T Mount<T>(T viewModel) where T : class => viewModel; }
            public sealed class Overriding : Implementing { public override T Mount<T>(T viewModel) => viewModel; }
            public sealed class Hiding : Implementing { public new T Mount<T>(T viewModel) where T : class => viewModel; }
            public sealed class HidingAgain : Implementing, IHost { public new T Mount<T>(T viewModel) where T : class => viewModel; }
            public sealed class Reimplementing : Implementing, IHost { T IHost.Mount<T>(T viewModel) => viewModel; }
            public class Plain { public T Mount<T>(T viewModel) where T : class => viewModel; }
            public sealed class Explicit : Plain, IHost { T IHost.Mount<T>(T viewModel) => viewModel; }
            public static class Host
            {
                public static void Test(Overriding overriding, Hiding hiding, HidingAgain hidingAgain,
                    Reimplementing reimplementing, Explicit @explicit, Screen screen)
                {
                    _ = overriding.Mount(screen);
                    _ = hiding.Mount(screen);
                    _ = hidingAgain.Mount(screen);
                    _ = reimplementing.Mount(screen);
                    _ = @explicit.Mount(screen);
                }
            }
            """);
        Assert.Equal(
            [
                "_ = overriding.Mount(screen); Overriding.Mount infers the class 'Screen'",
                "_ = hidingAgain.Mount(screen); HidingAgain.Mount infers the class 'Screen'",
                "_ = reimplementing.Mount(screen); Implementing.Mount infers the class 'Screen'",
            ],
            await LookupMessages(compilation));
    }

    [Fact]
    public async Task Exporter_method_groups_warn_at_the_inferred_factory_reference()
    {
        var compilation = Compiled("""
            using System;
            using AdamE.Oahu.Hosting;
            using static AdamE.Oahu.Hosting.OahuExporter;
            public interface IScreen { }
            public class Screen : IScreen { }
            public class Host
            {
                Func<Screen, OahuExporter> inferred = OahuExporter.Create;
                Func<Screen, OahuExporter> imported = Create;
                Func<Screen, OahuExporter> explicitClass = OahuExporter.Create<Screen>;
                Func<IScreen, OahuExporter> contract = OahuExporter.Create;
            }
            """);
        await AssertLookupWarnings(compilation, "inferred =", "imported =");
    }

    [Fact]
    public async Task Exporter_lookup_matches_closed_generic_models_and_leaves_open_ones_to_run_time()
    {
        var compilation = Compiled("""
            using AdamE.Oahu.Hosting;
            [assembly: Factory]
            public class Screen<T, U> { }
            public class Outer<T> { public class Inner { } }
            public sealed class Factory : OahuExporterRegistrationAttribute<Screen<object, int[]>>
            {
                public override OahuExporter CreateExporter(Screen<object, int[]> model) => throw new System.NotImplementedException();
            }
            public class Host
            {
                public void Test<T>(Screen<T, int[]> open, Screen<dynamic, int[]> alias, Screen<object, T[]> openArray,
                    Screen<string, T[]> unknown, Screen<string, int[]> closed, Screen<object, int[]> registered,
                    Outer<T>.Inner nested, Outer<int>.Inner closedNested)
                {
                    _ = OahuExporter.Create(open);
                    _ = OahuExporter.Create(alias);
                    _ = OahuExporter.Create(openArray);
                    _ = OahuExporter.Create(unknown);
                    _ = OahuExporter.Create(closed);
                    _ = OahuExporter.Create(registered);
                    _ = OahuExporter.Create(nested);
                    _ = OahuExporter.Create(closedNested);
                }
            }
            """).AddReferences(MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Linq.Expressions.dll")));
        await AssertLookupWarnings(compilation, "Create(closed)", "Create(closedNested)");
    }

    [Fact]
    public async Task Exporter_lookup_finds_type_parameters_in_pointer_and_function_pointer_arguments()
    {
        var compilation = Compiled("""
            using AdamE.Oahu.Hosting;
            [assembly: Factory]
            public class Model<T> { }
            public unsafe class Factory : OahuExporterRegistrationAttribute<Model<int*[]>>
            {
                public override OahuExporter CreateExporter(Model<int*[]> model) => throw new System.NotImplementedException();
            }
            public unsafe class Host
            {
                public OahuExporter Pointer<T>(Model<T*[]> model) where T : unmanaged => OahuExporter.Create(model);
                public OahuExporter Parameter<T>(Model<delegate*<T, void>[]> model) => OahuExporter.Create(model);
                public OahuExporter Return<T>(Model<delegate*<T>[]> model) => OahuExporter.Create(model);
                public OahuExporter Registered(Model<int*[]> model) => OahuExporter.Create(model);
                public OahuExporter WrongElement(Model<long*[]> model) => OahuExporter.Create(model);
                public OahuExporter ClosedFunction(Model<delegate*<int, void>[]> model) => OahuExporter.Create(model);
            }
            """);
        await AssertLookupWarnings(compilation.WithOptions(compilation.Options.WithAllowUnsafe(true)),
            "WrongElement(", "ClosedFunction(");
    }

    [Theory]
    [InlineData("", false, false)]
    [InlineData("", true, true)]
    [InlineData("#undef ENABLE_FACTORY", true, false)]
    [InlineData("#define ENABLE_FACTORY", false, true)]
    [InlineData("#define ENABLE_FACTORY\n#undef ENABLE_FACTORY", false, false)]
    [InlineData("#if false\n#define ENABLE_FACTORY\n#endif", false, false)]
    [InlineData("#define ALTERNATE", false, true)]
    public async Task Exporter_lookup_reads_conditions_in_the_file_that_applies_the_factory(string directives, bool projectDefinesFactory, bool emitted)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var options = projectDefinesFactory ? CSharpParseOptions.Default.WithPreprocessorSymbols("ENABLE_FACTORY") : CSharpParseOptions.Default;
        var application = CSharpSyntaxTree.ParseText(directives + "\n[assembly: Factory]", options, cancellationToken: cancellationToken);
        var host = CSharpSyntaxTree.ParseText("""
            #define ENABLE_FACTORY
            using System.Diagnostics;
            using AdamE.Oahu.Hosting;
            public class Screen { }
            [Conditional("ENABLE_FACTORY")]
            public abstract class BaseFactory : OahuExporterRegistrationAttribute<Screen> { }
            [Conditional("ALTERNATE")]
            public sealed class Factory : BaseFactory
            {
                public override OahuExporter CreateExporter(Screen model) => throw new System.NotImplementedException();
            }
            public class Host
            {
                public OahuExporter Export(Screen model) => OahuExporter.Create(model);
            }
            """, cancellationToken: cancellationToken);
        await AssertLookupWarnings(Compile("Conditional", [application, host]), emitted ? [] : ["Create(model)"]);
    }

    // A host usually takes its view models and their registrations from another project or a compiled assembly. A
    // registration that a condition left out is not in the compiled assembly, and is read as left out from the project.
    // The condition is the library's: a symbol only the library defines keeps the registration, and one only the host
    // defines does not.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task Exporter_lookup_reads_registrations_of_a_referenced_library(Referenced how)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var library = Compile("Models", [CSharpSyntaxTree.ParseText("""
            using System.Diagnostics;
            using AdamE.Oahu.Hosting;
            [assembly: RegisteredFactory]
            [assembly: EnabledFactory]
            [assembly: SkippedFactory]
            public class Screen { }
            public sealed class Registered : Screen { }
            public sealed class Enabled : Screen { }
            public sealed class Skipped : Screen { }
            public sealed class RegisteredFactory : OahuExporterRegistrationAttribute<Registered>
            {
                public override OahuExporter CreateExporter(Registered model) => throw new System.NotImplementedException();
            }
            [Conditional("LIBRARY_ONLY")]
            public sealed class EnabledFactory : OahuExporterRegistrationAttribute<Enabled>
            {
                public override OahuExporter CreateExporter(Enabled model) => throw new System.NotImplementedException();
            }
            [Conditional("HOST_ONLY")]
            public sealed class SkippedFactory : OahuExporterRegistrationAttribute<Skipped>
            {
                public override OahuExporter CreateExporter(Skipped model) => throw new System.NotImplementedException();
            }
            """, CSharpParseOptions.Default.WithPreprocessorSymbols("LIBRARY_ONLY"), "Models.cs", cancellationToken: cancellationToken)]);
        Assert.DoesNotContain(library.GetDiagnostics(cancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        var host = Compile("Host", [CSharpSyntaxTree.ParseText("""
            #define HOST_ONLY
            using AdamE.Oahu.Hosting;
            public class Host
            {
                public OahuExporter Base(Screen model) => OahuExporter.Create(model);
                public OahuExporter Registered(Registered model) => OahuExporter.Create(model);
                public OahuExporter Enabled(Enabled model) => OahuExporter.Create(model);
                public OahuExporter Skipped(Skipped model) => OahuExporter.Create(model);
            }
            """, path: "Host.cs", cancellationToken: cancellationToken)]).AddReferences(Refer(library, how));
        await AssertLookupWarnings(host, "Base(", "Skipped(");
    }

    private static CSharpCompilation WithTestLoop(CSharpCompilation compilation) =>
        compilation.AddReferences(MetadataReference.CreateFromFile(typeof(AdamE.Oahu.Testing.OahuTestLoop).Assembly.Location));

    private static async Task AssertLookupWarnings(CSharpCompilation compilation, params string[] expectedLines)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.DoesNotContain(compilation.GetDiagnostics(cancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(cancellationToken);
        Assert.Equal(expectedLines.Length, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU100", diagnostic.Id));
        var lines = diagnostics.Select(d => d.Location.SourceTree!.GetText(cancellationToken).Lines
            .GetLineFromPosition(d.Location.SourceSpan.Start).ToString()).ToArray();
        foreach (var expected in expectedLines)
            Assert.Single(lines, line => line.Contains(expected, StringComparison.Ordinal));
    }

    // Each OAHU100 in the order of its place, as the line it is on and its message up to the class it names.
    private static async Task<string[]> LookupMessages(CSharpCompilation compilation)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.DoesNotContain(compilation.GetDiagnostics(cancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(cancellationToken);
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU100", diagnostic.Id));
        return [.. diagnostics
            .Select(d => (d.Location.SourceSpan.Start, Line: d.Location.SourceTree!.GetText(cancellationToken).Lines
                .GetLineFromPosition(d.Location.SourceSpan.Start).ToString().Trim(),
                Message: d.GetMessage(CultureInfo.InvariantCulture)))
            .OrderBy(d => d.Start).ThenBy(d => d.Message, StringComparer.Ordinal)
            .Select(d => d.Line + " " + d.Message[..d.Message.IndexOf(", which", StringComparison.Ordinal)])];
    }

    // The analyzer reports what the model finds: for each broken contract, a diagnostic with the rule's ID on what breaks
    // the rule, as an error.
    [Theory]
    [MemberData(nameof(ContractRulesTests.Broken), MemberType = typeof(ContractRulesTests))]
    public async Task Each_rule_a_contract_breaks_is_one_diagnostic_on_what_breaks_it(
        string what, string from, string to, string[] expected)
    {
        var diagnostics = await Diagnostics(ContractRulesTests.Source(what, from, to));

        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            diagnostics.Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal));
        Assert.All(diagnostics, diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    // What a nullable stream is told to write is a stream. A keyed list's row is never null, so it is not told to make
    // the row nullable: the compiler warns of that, which fails a build that treats warnings as errors.
    [Theory]
    [InlineData("IOahuState<string>? Title", "for a value that may be absent, make the value nullable, as in IOahuState<T?>.", "IOahuState<string?> Title")]
    [InlineData("IOahuEditable<int>? Title", "for a value that may be absent, make the value nullable, as in IOahuEditable<T?>.", "IOahuEditable<int?> Title")]
    [InlineData("IOahuEvents<Query>? Title", "for a value that may be absent, make the value nullable, as in IOahuEvents<T?>.", "IOahuEvents<Query?> Title")]
    [InlineData("IOahuEvents<OahuUnit>? Title", "write IOahuEvents<T>, without the `?`.", "IOahuEvents<OahuUnit> Title")]
    [InlineData("IOahuState<string?>? Title", "write IOahuState<T>, without the `?`.", "IOahuState<string?> Title")]
    [InlineData("IOahuKeyedList<Row>? Title", "write IOahuKeyedList<T>, without the `?`.", "IOahuKeyedList<Row> Title")]
    public async Task A_nullable_stream_is_told_what_to_write_and_that_is_a_stream(string declared, string told, string written)
    {
        var nullable = ContractRulesTests.Valid.Replace("IOahuState<string> Title", declared, StringComparison.Ordinal);
        var diagnostic = Assert.Single(await Diagnostics(nullable));
        Assert.Equal("OAHU009", diagnostic.Id);
        Assert.Equal(
            "Stream Title is nullable. A stream is never null: " + told,
            diagnostic.GetMessage(CultureInfo.InvariantCulture));

        var asTold = ContractRulesTests.Valid.Replace("IOahuState<string> Title", written, StringComparison.Ordinal);
        Assert.DoesNotContain(
            Compiled(asTold).GetDiagnostics(TestContext.Current.CancellationToken),
            compilers => compilers.Severity >= DiagnosticSeverity.Warning);
        Assert.Empty(await Diagnostics(asTold));
    }

    [Fact]
    public void The_compiler_warns_of_a_keyed_list_of_a_nullable_row()
    {
        var source = ContractRulesTests.Valid.Replace("IOahuKeyedList<Row> Rows", "IOahuKeyedList<Row?> Rows", StringComparison.Ordinal);

        var warning = Assert.Single(
            Compiled(source).GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        Assert.Equal("CS8631", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
    }

    // Over every broken contract, with its types in source and in a compiled assembly, where a problem of a compiled
    // type is placed on the nearest use of it in source: the analyzer's diagnostics are the model's problems, each once,
    // each with its rule's ID, its place and the message shown there.
    [Theory]
    [MemberData(nameof(PlacementTests.Broken), MemberType = typeof(PlacementTests))]
    public async Task The_analyzer_reports_each_problem_where_it_is_placed(string what, string source)
    {
        foreach (var compilation in SourceAndCompiledTests.Readings(what, source))
        {
            var reported = (await compilation.WithAnalyzers([new ContractAnalyzer()])
                    .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken))
                .Select(diagnostic => Line(diagnostic.Id, diagnostic.Location, diagnostic.GetMessage(CultureInfo.InvariantCulture)))
                .Order(StringComparer.Ordinal);

            Assert.Equal(
                PlacementTests.Shown(compilation).Select(shown => Line(shown.Rule, shown.Location, shown.Message))
                    .Order(StringComparer.Ordinal),
                reported);
        }
    }

    // An editor runs the analyzer on source as it is typed, which most of the time does not compile. An exception in
    // the analyzer is reported by the compiler as AD0001, in the analyzer's name.
    [Theory]
    [MemberData(nameof(SourceWithErrorsTests.Sources), MemberType = typeof(SourceWithErrorsTests))]
    public async Task The_analyzer_reads_source_that_does_not_compile_without_failing(string what, string source)
    {
        var diagnostics = await SourceWithErrorsTests.Compile(what, source).WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.All(diagnostics, diagnostic => Assert.StartsWith("OAHU", diagnostic.Id, StringComparison.Ordinal));
    }

    // Each rule of the model has a diagnostic, which the analyzer looks up by the problem's rule: a rule added to the
    // model fails here until the analyzer has its diagnostic, and not in an editor, where the analyzer would throw. The
    // diagnostics of a host's lookup, of a view model's implementation and of a project that generates native code are no
    // rules of the model.
    [Fact]
    public void Every_rule_has_a_diagnostic_with_its_own_ID()
    {
        var rules = typeof(ContractRules).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .Order(StringComparer.Ordinal);
        var ids = new ContractAnalyzer().SupportedDiagnostics.Select(rule => rule.Id).Where(id => id is not ("OAHU100" or "OAHU054" or "OAHU055")).ToArray();

        Assert.Equal(rules, ids);
    }

    private const string Shared = """
        using AdamE.Oahu;

        public sealed record Widget(float Ratio);
        """;

    private const string Consumers = """
        using AdamE.Oahu;

        [OahuContract]
        public interface IFirst
        {
            IOahuState<Widget> Widget { get; }
        }

        [OahuContract]
        public interface ISecond
        {
            IOahuState<Widget> Widget { get; }
        }
        """;

    // A problem of a record or an enum two contracts use is that type's: it is reported once, on what breaks the rule, in
    // a build and in the analysis of the type's own document, which an editor runs while it is open.
    [Theory]
    [InlineData("public sealed record Widget(float Ratio);", "OAHU019 Widget.cs Ratio")]
    [InlineData("public sealed record Widget(int Café);", "OAHU039 Widget.cs Café")]
    [InlineData("public sealed record Widget(int _Ratio);", "OAHU040 Widget.cs _Ratio")]
    [InlineData("public sealed record Widget(kind Kind);\npublic enum kind { One }", "OAHU041 Widget.cs kind")]
    [InlineData("public abstract record Widget\n{\n    public sealed record WIDGET() : Widget;\n}", "OAHU042 Widget.cs WIDGET")]
    public async Task A_problem_of_a_type_in_its_own_document_is_reported_once_there(string declarations, string expected)
    {
        var shared = CSharpSyntaxTree.ParseText(Shared.Replace("public sealed record Widget(float Ratio);", declarations, StringComparison.Ordinal),
            path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken);
        var consumers = CSharpSyntaxTree.ParseText(Consumers, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [shared, consumers]).WithAnalyzers([new ContractAnalyzer()]);

        Assert.Equal([expected], Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
        Assert.Equal([expected], Described(await InDocument(analyzed, shared)));
        Assert.Empty(await InDocument(analyzed, consumers));
    }

    // Two types with one name break no rule alone: each contract that uses both does. So the problem is each contract's,
    // on the stream through which it reaches the second, and names the contract.
    [Fact]
    public async Task Two_types_with_one_name_are_a_problem_of_each_contract_that_uses_both()
    {
        var shared = CSharpSyntaxTree.ParseText(
            Shared.Replace("public sealed record Widget(float Ratio);",
                "public sealed record Widget(Kind Kind, KIND Other);\npublic enum Kind { One }\npublic enum KIND { Two }", StringComparison.Ordinal),
            path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken);
        var consumers = CSharpSyntaxTree.ParseText(Consumers, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [shared, consumers]).WithAnalyzers([new ContractAnalyzer()]);

        var diagnostics = await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["OAHU022 Contracts.cs Widget", "OAHU022 Contracts.cs Widget"], Described(diagnostics));
        Assert.Equal(
            ["Contract IFirst uses the types Kind and KIND,", "Contract ISecond uses the types Kind and KIND,"],
            diagnostics.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Split(" whose")[0])
                .Order(StringComparer.Ordinal));
        Assert.Empty(await InDocument(analyzed, shared));
        Assert.Equal(["OAHU022 Contracts.cs Widget", "OAHU022 Contracts.cs Widget"], Described(await InDocument(analyzed, consumers)));
    }

    // A diagnostic can only be on the compilation's own source. A problem of a record from another project, a compiled
    // assembly or a reference assembly is reported on each stream that uses it, and the contract's own problems are still reported.
    [Theory]
    [InlineData("public sealed record Widget(float Ratio);", "OAHU019", Referenced.AsProject)]
    [InlineData("public sealed record Widget(float Ratio);", "OAHU019", Referenced.AsAssembly)]
    [InlineData("public sealed record Widget(float Ratio);", "OAHU019", Referenced.AsReferenceAssembly)]
    [InlineData("public sealed record Widget(int Café);", "OAHU039", Referenced.AsProject)]
    [InlineData("public sealed record Widget(int Café);", "OAHU039", Referenced.AsAssembly)]
    [InlineData("public sealed record Widget(int Café);", "OAHU039", Referenced.AsReferenceAssembly)]
    public async Task A_problem_of_a_record_outside_the_compilation_is_reported_on_each_stream_that_uses_it(
        string declarations, string rule, Referenced how)
    {
        var consumers = CSharpSyntaxTree.ParseText(Consumers.Replace("IOahuState<Widget> Widget { get; }\n}\n\n[OahuContract]",
            "IOahuState<Widget> Widget { get; }\n    int Save();\n}\n\n[OahuContract]", StringComparison.Ordinal), path: "Contracts.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [consumers]).AddReferences(Refer(LibraryOf(declarations), how)).WithAnalyzers([new ContractAnalyzer()]);

        Assert.Equal(
            ["OAHU012 Contracts.cs Save", $"{rule} Contracts.cs Widget", $"{rule} Contracts.cs Widget"],
            Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
    }

    // When a record of the compilation has the field that uses it, the problem is on that field: it is the record's,
    // reported once, in the record's own document, however many contracts use the record.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_problem_of_a_record_outside_the_compilation_is_reported_on_the_field_that_uses_it(Referenced how)
    {
        var holder = CSharpSyntaxTree.ParseText("public sealed record Holder(int Count, Widget Held);", path: "Holder.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        var consumers = CSharpSyntaxTree.ParseText(Consumers.Replace("IOahuState<Widget> Widget", "IOahuState<Holder> Holder", StringComparison.Ordinal),
            path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [holder, consumers]).AddReferences(Refer(Library, how)).WithAnalyzers([new ContractAnalyzer()]);

        Assert.Equal(["OAHU019 Holder.cs Held"], Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
        Assert.Equal(["OAHU019 Holder.cs Held"], Described(await InDocument(analyzed, holder)));
        Assert.Empty(await InDocument(analyzed, consumers));
    }

    // The nearest use may be outside the compilation too: a record there holds the one with the problem. The problem is
    // then on the nearest use that is in the compilation, which is the field of a record here, or else the stream.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_problem_of_a_record_held_outside_the_compilation_is_reported_on_the_nearest_use_inside_it(Referenced how)
    {
        var library = Compile("Library", [CSharpSyntaxTree.ParseText(
            Shared + "\npublic sealed record Crate(Widget Inside);\npublic sealed record Pallet(Crate Top);",
            path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken)]);
        var holder = CSharpSyntaxTree.ParseText("public sealed record Holder(int Count, Pallet Held);", path: "Holder.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        var consumers = CSharpSyntaxTree.ParseText(
            """
            using AdamE.Oahu;

            [OahuContract]
            public interface IFirst
            {
                IOahuState<Pallet> Stacked { get; }
            }

            [OahuContract]
            public interface ISecond
            {
                IOahuState<Holder> Holder { get; }
            }
            """, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [holder, consumers])
            .AddReferences(Refer(library, how))
            .WithAnalyzers([new ContractAnalyzer()]);

        Assert.Equal(
            ["OAHU019 Contracts.cs Stacked", "OAHU019 Holder.cs Held"],
            Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
        Assert.Equal(["OAHU019 Holder.cs Held"], Described(await InDocument(analyzed, holder)));
        Assert.Equal(["OAHU019 Contracts.cs Stacked"], Described(await InDocument(analyzed, consumers)));
    }

    // A referenced project can be compiled from a file this compilation also has, as a linked file is. Its record is
    // declared in that file here too, but it is the project's, and the analysis here never visits it: the problem is on
    // the stream, as for a record of any other referenced project.
    [Fact]
    public async Task A_problem_of_a_referenced_record_in_a_file_both_compilations_have_is_on_the_use_here()
    {
        var shared = CSharpSyntaxTree.ParseText(Shared, path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken);
        var contracts = CSharpSyntaxTree.ParseText(
            """
            extern alias Lib;

            using AdamE.Oahu;

            [OahuContract]
            public interface IFirst
            {
                IOahuState<Lib::Widget> Linked { get; }
            }
            """, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [shared, contracts])
            .AddReferences(Compile("Library", [shared]).ToMetadataReference(aliases: ["Lib"]))
            .WithAnalyzers([new ContractAnalyzer()]);

        var diagnostics = await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["OAHU019 Contracts.cs Linked"], Described(diagnostics));
        Assert.StartsWith("Widget.Ratio, in Library: float is not", diagnostics[0].GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(["OAHU019 Contracts.cs Linked"], Described(await InDocument(analyzed, contracts)));
        Assert.Empty(await InDocument(analyzed, shared));
    }

    // The assembly a problem at a use names is quoted as OAHU035 quotes one, so that a name with the message's marks
    // reads as one name.
    [Fact]
    public async Task The_assembly_a_problem_at_a_use_names_is_quoted_where_it_has_the_message_s_marks()
    {
        var library = Compile("Library, Widget.Scale", [CSharpSyntaxTree.ParseText(Shared, path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken)]);
        var contracts = CSharpSyntaxTree.ParseText(
            """
            using AdamE.Oahu;

            [OahuContract]
            public interface IFirst
            {
                IOahuState<Widget> Widget { get; }
            }
            """, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [contracts]).AddReferences(library.ToMetadataReference()).WithAnalyzers([new ContractAnalyzer()]);

        var diagnostics = await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["OAHU019 Contracts.cs Widget"], Described(diagnostics));
        Assert.Equal(
            "Widget.Ratio, in \"Library, Widget.Scale\": float is not a type a contract value may have. A value is a bool, an " +
            "int, a long, a double, a string, a DateTimeOffset, a TimeSpan, a DateOnly, a TimeOnly, an OahuColor, an OahuBytes, an enum, a " +
            "record, a union, an OahuList<T> of values, or a nullable value of one of them.",
            diagnostics[0].GetMessage(CultureInfo.InvariantCulture));
    }

    // Two problems of a referenced record at one use are two diagnostics, each saying which field breaks the rule.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task Problems_of_two_fields_of_a_referenced_record_at_one_use_each_name_their_field(Referenced how)
    {
        var library = Compile("Library", [CSharpSyntaxTree.ParseText(
            Shared.Replace("Widget(float Ratio)", "Widget(float Ratio, float Scale)", StringComparison.Ordinal),
            path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken)]);
        var contracts = CSharpSyntaxTree.ParseText(
            """
            using AdamE.Oahu;

            [OahuContract]
            public interface IFirst
            {
                IOahuState<Widget> Widget { get; }
            }
            """, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [contracts]).AddReferences(Refer(library, how)).WithAnalyzers([new ContractAnalyzer()]);

        var diagnostics = await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["OAHU019 Contracts.cs Widget", "OAHU019 Contracts.cs Widget"], Described(diagnostics));
        Assert.Equal(
            ["Widget.Ratio, in Library: float is not", "Widget.Scale, in Library: float is not"],
            diagnostics.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Split(" a type")[0])
                .Order(StringComparer.Ordinal));
    }

    // The analyzer reads the contracts its compilation declares, and no other. A contract of a referenced project or
    // assembly is that project's to report. Here it breaks a rule there, and has the native name of a contract here,
    // and nothing is reported here.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_contract_outside_the_compilation_is_not_read(Referenced how)
    {
        var library = Compile("Library", [CSharpSyntaxTree.ParseText(
            """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<float> Ratio { get; }
            }
            """, path: "Library.cs", cancellationToken: TestContext.Current.CancellationToken)]);
        Assert.Equal(
            ["OAHU019 Library.cs Ratio"],
            Described(await library.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));

        var contracts = CSharpSyntaxTree.ParseText(
            """
            using AdamE.Oahu;

            namespace Here;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<int> Count { get; }
            }
            """, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [contracts])
            .AddReferences(Refer(library, how))
            .WithAnalyzers([new ContractAnalyzer()]);

        Assert.Empty(Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
        Assert.Empty(Described(await InDocument(analyzed, contracts)));
    }

    /// <summary>
    /// How a compilation is given what it refers to: as a project of the same solution, which an editor hands over with
    /// its source; as a compiled assembly; or as a reference assembly, which a build hands the compiler.
    /// </summary>
    public enum Referenced
    {
        AsProject,
        AsAssembly,
        AsReferenceAssembly,
    }

    // The record with a problem, in a library of its own.
    private static CSharpCompilation Library => LibraryOf("public sealed record Widget(float Ratio);");

    private static CSharpCompilation LibraryOf(string declarations) =>
        Compile("Library", [CSharpSyntaxTree.ParseText(
            Shared.Replace("public sealed record Widget(float Ratio);", declarations, StringComparison.Ordinal),
            path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken)]);

    private static MetadataReference Refer(CSharpCompilation library, Referenced how)
    {
        if (how == Referenced.AsProject)
            return library.ToMetadataReference();

        using var image = new MemoryStream();
        var emitted = library.Emit(
            image,
            options: new EmitOptions(
                metadataOnly: how == Referenced.AsReferenceAssembly, includePrivateMembers: how != Referenced.AsReferenceAssembly),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    // What the analysis of one document reports, which an editor runs while the document is open.
    private static Task<ImmutableArray<Diagnostic>> InDocument(CompilationWithAnalyzers analyzed, SyntaxTree document) =>
        analyzed.GetAnalyzerSemanticDiagnosticsAsync(
            analyzed.Compilation.GetSemanticModel(document), null, TestContext.Current.CancellationToken);

    private static string[] Described(ImmutableArray<Diagnostic> diagnostics) =>
        [.. diagnostics.Select(diagnostic => diagnostic.Location.SourceTree is { } tree
                ? $"{diagnostic.Id} {tree.FilePath} {tree.GetText().ToString(diagnostic.Location.SourceSpan)}"
                : $"{diagnostic.Id} {diagnostic.GetMessage(CultureInfo.InvariantCulture)}")
            .Order(StringComparer.Ordinal)];

    private static CSharpCompilation Compile(string name, SyntaxTree[] trees) =>
        CSharpCompilation.Create(
            name, trees, References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static string Line(string rule, Location location, string message) =>
        $"{rule} {location.GetLineSpan().Span} {message}";

    private static async Task<ImmutableArray<Diagnostic>> Diagnostics(string source) =>
        await Compiled(source).WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

    private static CSharpCompilation Compiled(string source) =>
        CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
}
