using System.CodeDom.Compiler;
using System.Reflection;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using App.Screens;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>A contract with every kind of stream, an edit of each kind of editable, and a method of each kind.</summary>
[OahuContract]
internal interface ITeardownViewModel
{
    IOahuState<TeardownPage> Title { get; }

    IOahuEditable<TeardownPage> Body { get; }

    IOahuEditable<TeardownPage> Draft { get; }

    IOahuKeyedList<TeardownLine> Lines { get; }

    IOahuEvents<TeardownPage> Notices { get; }

    IOahuState<TeardownPage> Summary { get; }

    IOahuKeyedList<TeardownLine> Extras { get; }

    void Take(TeardownPage page);

    Task Wait(TeardownPage page, CancellationToken cancellation);
}

internal sealed record TeardownPage(string Text);

internal sealed record TeardownLine(string Key, TeardownPage Page) : IOahuKeyed;

/// <summary>
/// What a teardown leaves of a screen whose exporter the generator wrote. An exporter keeps what its base class
/// keeps and what the class derived from it keeps, and here that class is generated: it keeps its view model, by
/// design, and nothing else. Its codecs are static, and hold nothing.
/// </summary>
/// <remarks>
/// <para>
/// The theory is a list of teardowns, as the core's own is for an exporter written by hand. Each row builds a screen
/// with every kind of stream, ends it in the way its name says, keeps only what the name says outlives it, and lets
/// the collector decide. Whatever is still reachable from what was kept is found, by whatever path: a field, a
/// static, a delegate the generated code gave the base class.
/// </para>
/// <para>
/// A generated exporter cannot let go of its view model. So a row that keeps the exporter keeps the view model with
/// it, and the view model then shows another value in every place: what it showed before must be gone.
/// </para>
/// </remarks>
public sealed class TeardownTests
{
    // The numbers the contract's declaration order gives, as docs/contract-model.md numbers them.
    private const int Title = 0, Body = 1, Draft = 2, Lines = 3, Notices = 4, Summary = 5, Extras = 6;

    private const int EditBody = 0, EditDraft = 1, Take = 2, Wait = 3;

    private static readonly int[] s_streams = [Title, Body, Draft, Lines, Notices, Summary, Extras];

    [Fact]
    public void A_generated_exporter_delivers_an_edit_without_reading_the_editable_back_by_default()
    {
        using var loop = new OahuTestLoop();
        var screen = new Screen();
        var exporter = screen.Exporter;
        exporter.Connect(screen.Sink);
        exporter.Subscribe(Body);
        exporter.Subscribe(Draft);
        var reads = screen.ViewModel.DraftSource.Reads;

        exporter.Run(EditBody, Bytes("queued"));
        Assert.Equal([Bytes("no body"), Bytes("queued")], screen.Sink.Of(Body));

        exporter.Run(EditDraft, Bytes("edited"));

        Assert.Equal([Bytes("no draft"), Bytes("edited")], screen.Sink.Of(Draft));
        Assert.Equal(reads, screen.ViewModel.DraftSource.Reads);
        loop.RunPosted();
        exporter.Dispose();
        loop.Finish();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(0, false)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public void Pending_edits_check_identity_against_the_final_subscription_with_verification_off(
        int laterEdits, bool keepSubscription)
    {
        using var loop = new OahuTestLoop();
        var screen = new Screen();
        var exporter = screen.Exporter;
        var first = screen.ViewModel.DraftSource;
        var second = new CustomEditable();
        first.DuringEdit = () =>
        {
            screen.ViewModel.Draft = second;
            exporter.Subscribe(Draft);
        };

        exporter.Connect(new RecordingSink(stream =>
        {
            if (stream != Title)
                return;
            exporter.Run(EditDraft, Bytes("first"));
            for (var i = 0; i < laterEdits; i++)
                exporter.Run(EditDraft, Bytes("second"));
            if (!keepSubscription)
                exporter.Unsubscribe(Draft);
        }));

        exporter.Subscribe(Title);
        var thrown = Record.Exception(loop.Finish);

        Assert.Equal("first", first.Current.Text);
        Assert.Equal(laterEdits == 0 ? "no draft" : "second", second.Current.Text);
        if (!keepSubscription)
        {
            Assert.Null(thrown);
            return;
        }

        var fault = Assert.IsType<OahuFaultException>(thrown);
        if (laterEdits == 0)
            Assert.Contains("The edit of stream 2 was given a different object", fault.Message);
        else
            Assert.Contains("Edits of stream 2 used different objects during one delivery", fault.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resubscribing_between_edits_in_one_delivery_requires_the_same_editable(bool replaceEditable)
    {
        using var loop = new OahuTestLoop();
        var screen = new Screen();
        var exporter = screen.Exporter;
        var first = new EditableSource<TeardownPage>(new TeardownPage("original"));
        var second = replaceEditable ? new EditableSource<TeardownPage>(new TeardownPage("replacement")) : first;
        screen.ViewModel.Draft = first;
        exporter.Connect(new RecordingSink(stream =>
        {
            if (stream != Title)
                return;

            exporter.Run(EditDraft, Bytes("first edit"));
            exporter.Unsubscribe(Draft);
            screen.ViewModel.Draft = second;
            exporter.Subscribe(Draft);
            exporter.Run(EditDraft, Bytes("second edit"));
        }));
        exporter.Subscribe(Draft);

        exporter.Subscribe(Title);
        var thrown = Record.Exception(loop.RunPosted);
        loop.Finish();

        Assert.Equal("second edit", second.Current.Text);
        if (replaceEditable)
        {
            Assert.Equal("first edit", first.Current.Text);
            var fault = Assert.IsType<OahuFaultException>(thrown);
            Assert.Contains("Edits of stream 2 used different objects during one delivery", fault.Message);
        }
        else
        {
            Assert.Null(thrown);
        }
    }

    [Theory]
    [InlineData("the screen is disposed, and nothing is kept")]
    [InlineData("the screen is disposed, and its exporter is kept")]
    [InlineData("every stream is unsubscribed, and the exporter is kept, not disposed")]
    [InlineData("the screen is disposed, and the view model lives on")]
    [InlineData("two streams keep their observers after the screen is disposed")]
    [InlineData("two streams keep their observers after they are unsubscribed")]
    [InlineData("a method's task still runs when the screen is disposed")]
    public void After_a_teardown_a_generated_exporter_keeps_its_view_model_and_nothing_else_of_the_screen(string teardown)
    {
        using var loop = new OahuTestLoop();
        var left = TearDown(loop, teardown);

        var kept = Survivors(loop, left);

        Assert.True(kept.Count == 0, "Still kept after the teardown:" + Environment.NewLine + string.Join(Environment.NewLine, kept));
        Assert.Empty(loop.TakeFailures());
        GC.KeepAlive(left);
    }

    // What the rows above rest on, said of the generated classes themselves: an exporter's one field is its view
    // model, and no class inside it has a field but the static ones the compiler keeps a static method or a lambda
    // that captures nothing in. A lambda that captured the exporter, the view model or a value would have a class
    // with a field for it.
    [Fact]
    public void A_generated_exporter_has_one_field_its_view_model_and_its_codecs_have_none_but_static_delegates()
    {
        const BindingFlags Declared =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        Assembly[] assemblies = [typeof(TeardownTests).Assembly, typeof(DownloadViewModelExporter).Assembly];
        var exporters = assemblies
            .SelectMany(static assembly => assembly.GetTypes())
            .Where(static type => type.BaseType == typeof(OahuExporter) && type.GetCustomAttribute<GeneratedCodeAttribute>() is not null)
            .ToArray();
        Assert.Contains(typeof(TeardownViewModelExporter), exporters);
        Assert.Contains(typeof(DownloadViewModelExporter), exporters);

        var wrong = new List<string>();
        foreach (var exporter in exporters)
        {
            // String constants record the generator's inputs for the analyzer, and the signature for the registration
            // attribute. They hold no runtime state.
            var own = exporter.GetFields(Declared).Where(field => !(field.IsLiteral && field.FieldType == typeof(string) &&
                ((field.IsAssembly && field.Name is "OahuSignature") || (field.IsPrivate && field.Name is "OahuClassesWithoutBase" or "OahuGlobalAliases" or "OahuInputFiles" or "OahuRead" or "OahuCaseCandidates" or "OahuReferencedTypes" or "OahuTokenOnlyMethods")))).ToArray();
            if (own is not [{ Name: "_viewModel", IsStatic: false, IsInitOnly: true, FieldType.IsInterface: true } viewModel] ||
                viewModel.FieldType.GetCustomAttribute<OahuContractAttribute>() is null)
            {
                wrong.Add($"{exporter}: {string.Join(", ", own.Select(static field => $"{field.FieldType} {field.Name}"))}");
            }

            var inside = new Queue<Type>(exporter.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));
            while (inside.TryDequeue(out var type))
            {
                foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
                    inside.Enqueue(nested);

                // A static delegate, or the one object the compiler makes of the class its lambdas are methods of.
                wrong.AddRange(type.GetFields(Declared)
                    .Where(field => !field.IsStatic || !(typeof(Delegate).IsAssignableFrom(field.FieldType) || field.FieldType == type))
                    .Select(field => $"{type}: {field.FieldType} {field.Name}"));
            }
        }

        Assert.True(wrong.Count == 0, "Fields a generated exporter is not to have:" + Environment.NewLine + string.Join(Environment.NewLine, wrong));
    }

    // What must be gone and is not, each with the path by which it is still reached, where reflection finds one.
    private static List<string> Survivors(OahuTestLoop loop, Left left)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var roots = new List<(string Name, object Root)> { ("the test loop", loop) };
        roots.AddRange(left.Kept);
        var kept = new List<string>();
        foreach (var (name, gone) in left.MustGo)
        {
            if (gone.Target is { } alive)
                kept.Add($"{name}, by {Paths.To(roots, alive) ?? "a path that is not through the fields of what was kept"}");
        }

        return kept;
    }

    // Builds a screen, shows a value on every stream, and ends it in the way named. Only what the name says is kept;
    // of everything else, weak references are left.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Left TearDown(OahuTestLoop loop, string teardown)
    {
        var screen = new Screen();
        var left = new Left();
        var exporter = screen.Exporter;
        var viewModel = screen.ViewModel;

        switch (teardown)
        {
            case "the screen is disposed, and nothing is kept":
                screen.OpenAndShow(loop);
                loop.Run(exporter.Dispose);
                break;

            case "the screen is disposed, and its exporter is kept":
                screen.OpenAndShow(loop);
                loop.Run(exporter.Dispose);
                screen.ShowsSomethingElse(loop);
                left.Keep("the exporter", exporter);
                screen.MustGo(left, viewModel: false);
                return left;

            case "every stream is unsubscribed, and the exporter is kept, not disposed":
                screen.OpenAndShow(loop);
                loop.Run(() =>
                {
                    foreach (var stream in s_streams)
                        exporter.Unsubscribe(stream);
                });
                screen.ShowsSomethingElse(loop);
                left.Keep("the exporter", exporter);
                screen.MustGo(left, viewModel: false, sink: false);
                return left;

            case "the screen is disposed, and the view model lives on":
                screen.OpenAndShow(loop);
                loop.Run(exporter.Dispose);
                screen.ShowsSomethingElse(loop);
                left.Keep("the view model", viewModel);
                screen.MustGo(left, viewModel: false);
                return left;

            case "two streams keep their observers after the screen is disposed":
            case "two streams keep their observers after they are unsubscribed":
                // An editable and a keyed list that are not Oahu's own: one observer of a value, one of batches. Each
                // was given a codec the generator wrote, and neither keeps the exporter or the view model by it.
                var observers = new List<object>();
                viewModel.DraftSource.Keeps = observers;
                viewModel.ExtrasSource.Keeps = observers;
                screen.OpenAndShow(loop);
                if (teardown.EndsWith("unsubscribed", StringComparison.Ordinal))
                {
                    loop.Run(() =>
                    {
                        exporter.Unsubscribe(Draft);
                        exporter.Unsubscribe(Extras);
                    });
                }
                else
                {
                    loop.Run(exporter.Dispose);
                }

                Assert.Equal(2, observers.Count);
                left.Keep("the observers the streams kept", observers);
                screen.MustGo(left, sink: !teardown.EndsWith("unsubscribed", StringComparison.Ordinal));
                return left;

            case "a method's task still runs when the screen is disposed":
                screen.OpenAndShow(loop);
                var running = new TaskCompletionSource();
                viewModel.Running = running.Task;
                loop.Run(() => exporter.Run(Wait, Bytes("a page for a method that waits")));
                Assert.Equal(2, viewModel.Given.Count);
                loop.Run(exporter.Dispose);
                left.Keep("the task still running", running);
                break;

            default:
                throw new ArgumentException($"No teardown is called '{teardown}'.", nameof(teardown));
        }

        screen.MustGo(left);
        return left;
    }

    // A page as the screen sends it: a record is one nesting level around its fields.
    private static byte[] Bytes(string text) =>
        new OahuWriter().WriteMessage(text, static (writer, value) =>
        {
            writer.EnterNested();
            writer.WriteString(value);
            writer.ExitNested();
        }).ToArray();

    // What a teardown left: what was kept, by name, and weak references to what must be gone.
    private sealed class Left
    {
        public List<(string Name, object Kept)> Kept { get; } = [];

        public List<(string Name, WeakReference Gone)> MustGo { get; } = [];

        public void Keep(string name, object kept) => Kept.Add((name, kept));

        public void Go(string name, object gone)
        {
            if (!Kept.Exists(kept => ReferenceEquals(kept.Kept, gone)))
                MustGo.Add((name, new WeakReference(gone)));
        }
    }

    private sealed class Screen
    {
        private readonly List<(string Name, object Shown)> _shown = [];

        public Screen() => Exporter = new TeardownViewModelExporter(ViewModel);

        public ViewModel ViewModel { get; } = new();

        public RecordingSink Sink { get; } = new();

        public TeardownViewModelExporter Exporter { get; }

        /// <summary>
        /// Connects the sink and subscribes every stream, has each send a value after its replay, and has the screen
        /// make each edit and call a method.
        /// </summary>
        public void OpenAndShow(OahuTestLoop loop)
        {
            loop.Run(() =>
            {
                Exporter.Connect(Sink);
                foreach (var stream in s_streams)
                    Exporter.Subscribe(stream);
            });
            loop.Run(() =>
            {
                ViewModel.TitleSource.Set(Shows("a title"));
                ViewModel.LinesSource.Apply([new ListOp<TeardownLine>.Insert(0, Shows("first", "a line"))]);
                ViewModel.NoticesSource.Publish(Shows("a notice"));
                ViewModel.ExtrasSource.Add(Shows("extra", "an extra line"));
            });
            loop.Run(() =>
            {
                Exporter.Run(EditBody, Bytes("a body"));
                Exporter.Run(EditDraft, Bytes("a draft"));
                Exporter.Run(Take, Bytes("a page for a method"));
            });
            _shown.Add(("the body the screen edited", ViewModel.BodySource.Current));
            _shown.Add(("the draft the screen edited", ViewModel.DraftSource.Current));
            _shown.Add(("the summary", ViewModel.Summary.Current));
            Assert.Equal("a body", ViewModel.BodySource.Current.Text);
            Assert.Equal("a draft", ViewModel.DraftSource.Current.Text);
            Assert.Single(ViewModel.Given);

            // Six replays, then the title and the summary derived from it, a batch of each list, a notice, and the
            // two edits.
            Assert.Equal(13, Sink.Messages.Count);
        }

        /// <summary>The view model shows another value in every place. Nothing of its own holds the earlier ones.</summary>
        public void ShowsSomethingElse(OahuTestLoop loop)
        {
            loop.Run(() =>
            {
                ViewModel.TitleSource.Set(new TeardownPage("another title"));
                ViewModel.BodySource.Set(new TeardownPage("another body"));
                ViewModel.DraftSource.Edit(new TeardownPage("another draft"));
                ViewModel.LinesSource.Apply([new ListOp<TeardownLine>.Clear()]);
                ViewModel.ExtrasSource.Clear();
            });

            // A derived state that nothing watches keeps the value it last computed until it is read again. That is
            // the view model's own state, not something left of the screen, so the view model reads it here.
            Assert.Equal("another title, in short", ViewModel.Summary.Current.Text);
        }

        /// <summary>
        /// Lists what must be gone: every value shown, what each method was given, each observer a stream that is not
        /// Oahu's own was given, and the exporter, each unless it was kept; the sink, unless the exporter lives on
        /// and is not disposed; and the view model with its streams, unless it lives on.
        /// </summary>
        public void MustGo(Left left, bool viewModel = true, bool sink = true)
        {
            foreach (var (name, shown) in _shown)
                left.Go(name, shown);
            foreach (var given in ViewModel.Given)
            {
                if (given.Target is { } page)
                    left.Go("what a method was given", page);
            }

            foreach (var seen in ViewModel.DraftSource.Seen.Concat(ViewModel.ExtrasSource.Seen))
            {
                if (seen.Target is { } observer && !left.Kept.Exists(kept => kept.Kept is List<object> observers && observers.Contains(observer)))
                    left.Go("an observer a stream was given", observer);
            }

            left.Go("the exporter", Exporter);
            if (sink)
                left.Go("the sink", Sink);
            if (viewModel)
            {
                left.Go("the view model", ViewModel);
                left.Go("the title's state", ViewModel.TitleSource);
                left.Go("the body's editable", ViewModel.BodySource);
                left.Go("the draft's editable", ViewModel.DraftSource);
                left.Go("the keyed list", ViewModel.LinesSource);
                left.Go("the keyed list that is not Oahu's own", ViewModel.ExtrasSource);
                left.Go("the events", ViewModel.NoticesSource);
                left.Go("the derived state", ViewModel.Summary);
            }
        }

        // A new value for the view model to show, which must be gone once it shows another.
        private TeardownPage Shows(string name)
        {
            var page = new TeardownPage(name);
            _shown.Add((name, page));
            return page;
        }

        private TeardownLine Shows(string key, string name)
        {
            var line = new TeardownLine(key, Shows(name));
            _shown.Add(("the row of " + name, line));
            return line;
        }
    }

    private sealed class ViewModel : ITeardownViewModel
    {
        public ViewModel()
        {
            Draft = DraftSource;
            Summary = OahuState.Derive(TitleSource, static title => new TeardownPage(title.Text + ", in short"));
        }

        public StateSource<TeardownPage> TitleSource { get; } = new(new TeardownPage("no title"));

        public EditableSource<TeardownPage> BodySource { get; } = new(new TeardownPage("no body"));

        public CustomEditable DraftSource { get; } = new();

        public KeyedListSource<TeardownLine> LinesSource { get; } = new();

        public EventSource<TeardownPage> NoticesSource { get; } = new();

        public CustomList ExtrasSource { get; } = new();

        /// <summary>What the methods were given, each for as long as something else holds it.</summary>
        public List<WeakReference> Given { get; } = [];

        /// <summary>The task the method that waits returns.</summary>
        public Task Running { get; set; } = Task.CompletedTask;

        public IOahuState<TeardownPage> Title => TitleSource;

        public IOahuEditable<TeardownPage> Body => BodySource;

        public IOahuEditable<TeardownPage> Draft { get; set; }

        public IOahuKeyedList<TeardownLine> Lines => LinesSource;

        public IOahuEvents<TeardownPage> Notices => NoticesSource;

        public IOahuState<TeardownPage> Summary { get; }

        public IOahuKeyedList<TeardownLine> Extras => ExtrasSource;

        public void Take(TeardownPage page) => Given.Add(new WeakReference(page));

        public Task Wait(TeardownPage page, CancellationToken cancellation)
        {
            Given.Add(new WeakReference(page));
            return Running;
        }
    }

    // An editable that is not Oahu's own. It delivers during the call that changes it, and can keep the observers it
    // was given after their subscriptions are disposed.
    private sealed class CustomEditable : IOahuEditable<TeardownPage>
    {
        private readonly List<IObserver<TeardownPage>> _observers = [];

        /// <summary>Where it puts each observer it is given, and leaves it.</summary>
        public List<object>? Keeps { get; set; }

        /// <summary>Each observer it was given, for as long as something else holds it.</summary>
        public List<WeakReference> Seen { get; } = [];

        public Action? DuringEdit { get; set; }

        public int Reads { get; private set; }

        public TeardownPage Current
        {
            get { Reads++; return field; }
            private set;
        } = new("no draft");

        public void Edit(TeardownPage value)
        {
            Current = value;
            DuringEdit?.Invoke();
            foreach (var observer in _observers.ToArray())
                observer.OnNext(value);
        }

        public IDisposable Subscribe(IObserver<TeardownPage> observer)
        {
            _observers.Add(observer);
            Keeps?.Add(observer);
            Seen.Add(new WeakReference(observer));
            observer.OnNext(Current);
            return new Ended(this, observer);
        }

        private sealed class Ended(CustomEditable editable, IObserver<TeardownPage> observer) : IDisposable
        {
            public void Dispose() => editable._observers.Remove(observer);
        }
    }

    // A keyed list that is not Oahu's own. It delivers during the call that changes it, and can keep its observers.
    private sealed class CustomList : IOahuKeyedList<TeardownLine>
    {
        private readonly List<IObserver<IReadOnlyList<ListOp<TeardownLine>>>> _observers = [];
        private readonly List<TeardownLine> _lines = [];

        /// <summary>Where it puts each observer it is given, and leaves it.</summary>
        public List<object>? Keeps { get; set; }

        /// <summary>Each observer it was given, for as long as something else holds it.</summary>
        public List<WeakReference> Seen { get; } = [];

        public IReadOnlyList<TeardownLine> Items => _lines;

        public void Add(TeardownLine line)
        {
            _lines.Add(line);
            Send([new ListOp<TeardownLine>.Insert(_lines.Count - 1, line)]);
        }

        public void Clear()
        {
            _lines.Clear();
            Send([new ListOp<TeardownLine>.Clear()]);
        }

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<TeardownLine>>> observer)
        {
            _observers.Add(observer);
            Keeps?.Add(observer);
            Seen.Add(new WeakReference(observer));

            // A keyed list replays its rows as one batch, and an empty one as one Clear.
            observer.OnNext(
                _lines.Count == 0
                    ? [new ListOp<TeardownLine>.Clear()]
                    : [.. _lines.Select(static (line, index) => new ListOp<TeardownLine>.Insert(index, line))]);
            return new Ended(this, observer);
        }

        private void Send(IReadOnlyList<ListOp<TeardownLine>> batch)
        {
            foreach (var observer in _observers.ToArray())
                observer.OnNext(batch);
        }

        private sealed class Ended(CustomList list, IObserver<IReadOnlyList<ListOp<TeardownLine>>> observer) : IDisposable
        {
            public void Dispose() => list._observers.Remove(observer);
        }
    }

    // Names the path from what was kept to something that should be gone, through instance fields. It only explains a
    // failure: the collector decides what is kept, and reaches what no walk of fields does.
    private static class Paths
    {
        public static string? To(IEnumerable<(string Name, object Root)> roots, object target)
        {
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var queue = new Queue<(object Value, string Path)>();
            foreach (var (name, root) in roots)
            {
                if (seen.Add(root))
                    queue.Enqueue((root, name));
            }

            while (queue.TryDequeue(out var next))
            {
                var (value, path) = next;
                if (ReferenceEquals(value, target))
                    return path;
                if (value is string or Type or MemberInfo or Assembly or Module or Thread or WeakReference or Pointer)
                    continue;

                if (value is Array array)
                {
                    if (array.GetType().GetElementType() is { IsPrimitive: false, IsPointer: false })
                    {
                        var index = 0;
                        foreach (var item in array)
                            Add(item, $"{path}[{index++}]");
                    }

                    continue;
                }

                for (var type = value.GetType(); type is not null; type = type.BaseType)
                {
                    const BindingFlags Declared =
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                    foreach (var field in type.GetFields(Declared))
                    {
                        var held = field.FieldType;
                        if (held.IsPrimitive || held.IsPointer || held.IsByRef || held.IsByRefLike || held.IsEnum ||
                            held == typeof(IntPtr) || held == typeof(UIntPtr))
                        {
                            continue;
                        }

                        object? inside;
                        try
                        {
                            inside = field.GetValue(value);
                        }
                        catch (Exception)
                        {
                            continue;
                        }

                        Add(inside, $"{path}.{field.Name}");
                    }
                }
            }

            return null;

            void Add(object? inside, string path)
            {
                // A struct is boxed anew at each read: it is walked for what it holds, and is never the same object twice.
                if (inside is not null && (inside.GetType().IsValueType || seen.Add(inside)))
                    queue.Enqueue((inside, path));
            }
        }
    }
}
