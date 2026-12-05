using System.Reflection;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// What a teardown leaves. After it, what is left of a screen is a husk: a disposed exporter, the observer of a
/// subscription that has ended and a loop that has ended reference nothing of the screen, and nothing the view model
/// showed.
/// </summary>
/// <remarks>
/// <para>
/// The theory is a list of teardowns, not of fields. Each row builds a screen with every kind of stream, ends it in the
/// way its name says, keeps only what the name says outlives it, and lets the collector decide. Whatever is still
/// reachable from what was kept is found, by whatever path: a field, a static, a handle, a captured context. No test
/// is written for a field, and a field added later is covered by the rows that reach it.
/// </para>
/// <para>
/// A row sees the state its teardown left. So a new kind of pending state, something that waits when a screen or a
/// loop ends, needs a new row here.
/// </para>
/// <para>
/// An exporter the generator writes holds its view model, by design. The exporter here can let go of it, so that what
/// Oahu's own side of an exporter holds is what is seen.
/// </para>
/// </remarks>
public sealed class ExporterTeardownTests
{
    private const int Title = 0;
    private const int Body = 1;
    private const int Draft = 2;
    private const int Lines = 3;
    private const int Notices = 4;
    private const int Summary = 5;
    private const int Extras = 6;

    private const int EditBody = 0;
    private const int EditDraft = 1;
    private const int Wait = 2;
    private const int Act = 3;

    private static readonly AsyncLocal<object?> s_ambient = new();

    [Theory]
    [InlineData("a quiet screen is disposed, and its exporter is kept")]
    [InlineData("the loop is disposed inside an edit, then the screen, and its exporter is kept")]
    [InlineData("the loop is disposed inside an edit that made another, no stream subscribed, and the exporter is kept, not disposed")]
    [InlineData("an edit disposes the screen inside a method that then disposes the loop, and the exporter is kept")]
    [InlineData("an edit's check waits when the loop is disposed, then the screen, and its exporter is kept")]
    [InlineData("an edit's check waits when the loop stops, then the screen is disposed, and its exporter is kept")]
    [InlineData("an edit's check waits when the loop faults, then the screen is disposed, and its exporter is kept")]
    [InlineData("an edit's check waits when the loop is disposed, every stream is unsubscribed, and the exporter is kept, not disposed")]
    [InlineData("an edit's check waits when the loop stops, every stream is unsubscribed, and the exporter is kept, not disposed")]
    [InlineData("an edit's check waits when the loop faults, every stream is unsubscribed, and the exporter is kept, not disposed")]
    [InlineData("the screen is disposed while an edit's check waits, no turn runs, and its exporter is kept")]
    [InlineData("an edit made as the screen receives a message disposes the screen, no turn runs, and its exporter is kept")]
    [InlineData("the screen is disposed while an edit's check waits, and then the loop is disposed")]
    [InlineData("the screen is disposed while an edit's check waits, and then the loop stops")]
    [InlineData("the screen is disposed while an edit's check waits, and then the loop faults")]
    [InlineData("the sink disposes the screen as it receives a message, and the exporter is kept")]
    [InlineData("the screen is disposed as a stream is opened, and the stream keeps its observer")]
    [InlineData("two streams keep their observers after they are unsubscribed")]
    [InlineData("two streams keep their observers after the screen is disposed")]
    [InlineData("the screen is disposed, and the view model lives on")]
    [InlineData("the screen is disposed with a delivery still queued, and the view model lives on")]
    [InlineData("every stream is unsubscribed, and the view model and the exporter live on")]
    [InlineData("a method's task still runs when the screen is disposed")]
    public void After_a_teardown_nothing_of_the_screen_or_of_what_the_view_model_showed_is_kept(string teardown)
    {
        using var host = new LoopHarness();
        var left = TearDown(host, teardown);

        var kept = Survivors(host, left);

        Assert.True(kept.Count == 0, "Still kept after the teardown:" + Environment.NewLine + string.Join(Environment.NewLine, kept));
        Assert.Equal(teardown.Contains("faults", StringComparison.Ordinal) ? 1 : 0, host.Sink.Faults.Count);
        Assert.Empty(host.Failures.Failures);
        GC.KeepAlive(left);
    }

    // The one case in which an ended loop keeps what was queued: no thread but its own may touch its queue, so a loop
    // that ends on another thread drops it when its own thread next reaches the loop. If that thread never does, the
    // loop keeps it for as long as the loop itself is held.
    [Theory]
    [InlineData("disposed")]
    [InlineData("stopped, by a dispatcher that refuses a post made there")]
    [InlineData("faulted")]
    public void A_loop_ended_on_another_thread_keeps_what_was_queued_until_its_own_thread_reaches_it(string ended)
    {
        using var host = new LoopHarness();
        var left = QueueAndEndOnAnotherThread(host, ended);

        Assert.NotEmpty(Survivors(host, left));

        // The turn the loop had posted finds the loop ended, and drops the queue.
        host.Dispatcher.RunPosted();

        Assert.Empty(Survivors(host, left));
        Assert.Equal(ended == "faulted" ? 1 : 0, host.Sink.Faults.Count);
    }

    // What must be gone and is not, each with the path by which it is still reached, where reflection finds one.
    private static List<string> Survivors(LoopHarness host, Left left)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var roots = new List<(string Name, object Root)> { ("the loop", host.Loop) };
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
    private static Left TearDown(LoopHarness host, string teardown)
    {
        var screen = new Screen();
        var left = new Left();
        var exporter = screen.Exporter;
        var viewModel = screen.ViewModel;

        switch (teardown)
        {
            case "a quiet screen is disposed, and its exporter is kept":
                screen.OpenAndShow(host);
                exporter.Dispose();
                left.Keep("the exporter", exporter);
                break;

            case "the loop is disposed inside an edit, then the screen, and its exporter is kept":
                screen.OpenAndShow(host);
                viewModel.Draft.Edited = host.Loop.Dispose;
                exporter.Run(EditDraft, Bytes("edited as the loop ended"));
                viewModel.Draft.Edited = null;
                Assert.True(host.Loop.IsDisposedOrStopped);
                exporter.Dispose();
                left.Keep("the exporter", exporter);
                break;

            case "the loop is disposed inside an edit that made another, no stream subscribed, and the exporter is kept, not disposed":
                // The edit inside has its check waiting when the loop ends, and the edit outside finds the loop ended.
                // Neither stream is subscribed, so only a check that still waited would hold its editable.
                viewModel.Draft.Edited = () =>
                {
                    exporter.Run(EditBody, Bytes("a body edited inside the draft's edit"));
                    host.Loop.Dispose();
                };
                exporter.Run(EditDraft, Bytes("a draft edited as the loop ended"));
                viewModel.Draft.Edited = null;
                Assert.Equal("a body edited inside the draft's edit", viewModel.Body.Current.Text);
                screen.ShowsWhatItHoldsNow();
                left.Keep("the exporter", exporter);
                screen.MustGo(left, exporterLives: true);
                return left;

            case "an edit disposes the screen inside a method that then disposes the loop, and the exporter is kept":
                // The edit's check would be given to a loop that still takes work, by an exporter already disposed,
                // and the loop then ends before it runs any.
                screen.OpenAndShow(host);
                viewModel.Draft.Edited = exporter.Dispose;
                viewModel.Acting = () =>
                {
                    exporter.Run(EditDraft, Bytes("a draft edited as the screen closed"));
                    host.Loop.Dispose();
                };
                exporter.Run(Act, []);
                viewModel.Acting = null;
                viewModel.Draft.Edited = null;
                Assert.Equal("a draft edited as the screen closed", viewModel.Draft.Current.Text);
                screen.ShowsWhatItHoldsNow();
                left.Keep("the exporter", exporter);
                break;

            case "an edit's check waits when the loop is disposed, then the screen, and its exporter is kept":
            case "an edit's check waits when the loop stops, then the screen is disposed, and its exporter is kept":
            case "an edit's check waits when the loop faults, then the screen is disposed, and its exporter is kept":
                screen.OpenAndShow(host);
                screen.EditOutsideAnyRun();
                End(host, teardown);
                host.Dispatcher.RunPosted();
                exporter.Dispose();
                left.Keep("the exporter", exporter);
                break;

            case "an edit's check waits when the loop is disposed, every stream is unsubscribed, and the exporter is kept, not disposed":
            case "an edit's check waits when the loop stops, every stream is unsubscribed, and the exporter is kept, not disposed":
            case "an edit's check waits when the loop faults, every stream is unsubscribed, and the exporter is kept, not disposed":
                // The loop drops the check with its queue. Nothing tells the exporter to dispose, and with no stream
                // subscribed only the check it had registered would still hold the editable.
                screen.OpenAndShow(host);
                screen.EditOutsideAnyRun();
                End(host, teardown);
                host.Dispatcher.RunPosted();
                foreach (var stream in (int[])[Title, Body, Draft, Lines, Notices, Summary, Extras])
                    exporter.Unsubscribe(stream);

                Assert.Equal(0, exporter.SubscribedCount);
                left.Keep("the exporter", exporter);
                screen.MustGo(left, exporterLives: true);
                return left;

            case "the screen is disposed while an edit's check waits, no turn runs, and its exporter is kept":
                // The loop lives on and still has the check to run, in a turn the dispatcher has not reached. The
                // edit is refused, so the loop has no delivery of the body's queued, which would hold the body.
                screen.OpenAndShow(host);
                screen.EditOutsideAnyRun(refused: true);
                Assert.Equal(1, host.Dispatcher.PostedCount);
                exporter.Dispose();
                left.Keep("the exporter", exporter);
                break;

            case "an edit made as the screen receives a message disposes the screen, no turn runs, and its exporter is kept":
                // The draft delivers outside any run, and the screen edits it as it receives it: no call from the
                // native side is outermost, so a check of that edit would wait for a turn. The edit disposes the
                // screen, so it has none to wait.
                screen.OpenAndShow(host);
                var edited = false;
                screen.Sink.OnReceive = stream =>
                {
                    if (stream != Draft || edited)
                        return;

                    edited = true;
                    exporter.Run(EditDraft, Bytes("a draft edited as the screen closed"));
                };
                viewModel.Draft.Edited = () =>
                {
                    viewModel.Draft.Edited = null;
                    exporter.Dispose();
                };
                viewModel.Draft.Edit(screen.Shows("a draft changed outside any run"));
                screen.Sink.OnReceive = null;
                Assert.True(edited);
                Assert.Null(viewModel.Draft.Edited);
                Assert.Equal("a draft edited as the screen closed", viewModel.Draft.Current.Text);
                Assert.Equal(0, exporter.SubscribedCount);
                screen.ShowsWhatItHoldsNow();
                left.Keep("the exporter", exporter);
                break;

            case "the screen is disposed while an edit's check waits, and then the loop is disposed":
            case "the screen is disposed while an edit's check waits, and then the loop stops":
            case "the screen is disposed while an edit's check waits, and then the loop faults":
                screen.OpenAndShow(host);
                screen.EditOutsideAnyRun();
                exporter.Dispose();
                End(host, teardown);

                // The turn the loop posted for the check runs on a loop that has ended, and does nothing.
                host.Dispatcher.RunPosted();
                break;

            case "the sink disposes the screen as it receives a message, and the exporter is kept":
                screen.OpenAndShow(host);
                screen.Sink.OnReceive = stream =>
                {
                    if (stream == Title)
                        exporter.Dispose();
                };
                viewModel.Title.Set(screen.Shows("the title that closed the screen"));
                host.Dispatcher.RunPosted();
                screen.Sink.OnReceive = null;
                Assert.Equal(0, exporter.SubscribedCount);
                left.Keep("the exporter", exporter);
                break;

            case "the screen is disposed as a stream is opened, and the stream keeps its observer":
                viewModel.Draft.Keeps = [];
                exporter.Opening = exporter.Dispose;
                exporter.Subscribe(Draft);
                exporter.Opening = null;
                Assert.Single(viewModel.Draft.Keeps);
                left.Keep("the observer the stream kept", viewModel.Draft.Keeps);
                break;

            case "two streams keep their observers after they are unsubscribed":
            case "two streams keep their observers after the screen is disposed":
                // An editable and a keyed list that are not Oahu's own: one observer of a value, one of batches.
                var observers = new List<object>();
                viewModel.Draft.Keeps = observers;
                viewModel.Extras.Keeps = observers;
                screen.OpenAndShow(host);
                if (teardown.EndsWith("unsubscribed", StringComparison.Ordinal))
                {
                    exporter.Unsubscribe(Draft);
                    exporter.Unsubscribe(Extras);
                }
                else
                {
                    exporter.Dispose();
                }

                Assert.Equal(2, observers.Count);
                left.Keep("the observers the streams kept", observers);
                break;

            case "the screen is disposed, and the view model lives on":
            case "the screen is disposed with a delivery still queued, and the view model lives on":
                screen.OpenAndShow(host);
                if (teardown.Contains("queued", StringComparison.Ordinal))
                {
                    // Outside any run: the delivery waits in the loop's queue for a turn the dispatcher never runs.
                    viewModel.Title.Set(screen.Shows("the title still queued"));
                }

                exporter.Dispose();
                screen.ShowsSomethingElse();
                if (!teardown.Contains("queued", StringComparison.Ordinal))
                    host.Dispatcher.RunPosted();

                left.Keep("the view model", viewModel);
                screen.MustGo(left, viewModel: false);
                return left;

            case "every stream is unsubscribed, and the view model and the exporter live on":
                screen.OpenAndShow(host);
                foreach (var stream in (int[])[Title, Body, Draft, Lines, Notices, Summary, Extras])
                    exporter.Unsubscribe(stream);

                screen.ShowsSomethingElse();
                host.Dispatcher.RunPosted();
                left.Keep("the view model", viewModel);
                left.Keep("the exporter", exporter);
                screen.MustGo(left, viewModel: false, exporterLives: true);
                return left;

            case "a method's task still runs when the screen is disposed":
                screen.OpenAndShow(host);
                var running = new TaskCompletionSource();
                var ambient = new object();
                viewModel.Running = running.Task;
                s_ambient.Value = ambient;
                exporter.Run(Wait, []);
                s_ambient.Value = null;
                exporter.Dispose();
                left.Go("what an async local held when the method was called", ambient);
                left.Keep("the task still running", running);
                break;

            default:
                throw new ArgumentException($"No teardown is called '{teardown}'.", nameof(teardown));
        }

        screen.MustGo(left);
        return left;
    }

    // A change is queued for a turn, and the loop is disposed on another thread. The screen is not disposed: that
    // would bring the loop's own thread to the loop. Only the loop is kept.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Left QueueAndEndOnAnotherThread(LoopHarness host, string ended)
    {
        var screen = new Screen();
        var left = new Left();
        screen.OpenAndShow(host);
        screen.ViewModel.Title.Set(screen.Shows("the title still queued"));
        OtherThread.Run(() =>
        {
            switch (ended)
            {
                case "disposed":
                    host.Loop.Dispose();
                    break;
                case "faulted":
                    host.Loop.RaiseFault(new InvalidOperationException("A fault."));
                    break;
                default:
                    // As when a task a method returned ends on a worker, and the post that would observe it on the
                    // loop's thread is refused.
                    host.Dispatcher.Mode = PostMode.Refuses;
                    host.Loop.Post(static () => { });
                    host.Dispatcher.Mode = PostMode.Queues;
                    break;
            }
        });
        Assert.True(host.Loop.IsDisposedOrStopped || host.Loop.IsFaulted);
        screen.MustGo(left);
        return left;
    }

    // Ends the loop in the way the teardown's name says.
    private static void End(LoopHarness host, string teardown)
    {
        if (teardown.Contains("stops", StringComparison.Ordinal))
        {
            host.Dispatcher.Mode = PostMode.Refuses;
            host.Loop.Post(static () => { });
            host.Dispatcher.Mode = PostMode.Queues;
            Assert.True(host.Loop.IsStopped);
        }
        else if (teardown.Contains("faults", StringComparison.Ordinal))
        {
            host.Loop.RaiseFault(new InvalidOperationException("A fault."));
        }
        else
        {
            host.Loop.Dispose();
        }
    }

    private static byte[] Bytes(string text) =>
        new OahuWriter().WriteMessage(text, static (writer, value) => writer.WriteString(value)).ToArray();

    // What a teardown left: what was kept, by name, and weak references to what must be gone.
    private sealed class Left
    {
        public List<(string Name, object Kept)> Kept { get; } = [];

        public List<(string Name, WeakReference Gone)> MustGo { get; } = [];

        public void Keep(string name, object kept) => Kept.Add((name, kept));

        public void Go(string name, object gone) => MustGo.Add((name, new WeakReference(gone)));
    }

    // A value the view model shows. A class with no equality of its own, so that each one is told from every other.
    private sealed class Page(string text)
    {
        public string Text => text;
    }

    private sealed record Line(string Key, Page Page) : IOahuKeyed;

    private sealed class Screen
    {
        private readonly List<(string Name, Page Shown)> _shown = [];

        public Screen()
        {
            Exporter = new ScreenExporter(ViewModel);
            Exporter.Connect(Sink);
        }

        public ViewModel ViewModel { get; } = new();

        public RecordingSink Sink { get; } = new();

        public ScreenExporter Exporter { get; }

        /// <summary>A new value for the view model to show, which must be gone once it shows another.</summary>
        public Page Shows(string name)
        {
            var page = new Page(name);
            _shown.Add((name, page));
            return page;
        }

        /// <summary>Subscribes every stream, and has each send a value after its replay.</summary>
        public void OpenAndShow(LoopHarness host)
        {
            foreach (var stream in (int[])[Title, Body, Draft, Lines, Notices, Summary, Extras])
                Exporter.Subscribe(stream);

            ViewModel.Title.Set(Shows("a title"));
            ViewModel.Lines.Apply([new ListOp<Line>.Insert(0, new Line("first", Shows("a line")))]);
            ViewModel.Notices.Publish(Shows("a notice"));
            ViewModel.Extras.Add(new Line("extra", Shows("an extra line")));
            host.Dispatcher.RunPosted();
            Exporter.Run(EditBody, Bytes("a body"));
            Exporter.Run(EditDraft, Bytes("a draft"));
            _shown.Add(("the body the screen edited", ViewModel.Body.Current));
            _shown.Add(("the draft the screen edited", ViewModel.Draft.Current));
            _shown.Add(("the summary", ViewModel.Summary.Current));
            Assert.Empty(host.Sink.Faults);
            Assert.Equal(13, Sink.Received);
        }

        /// <summary>
        /// The screen edits the body as it receives a draft that the view model changes outside any run. No call from
        /// the native side is outermost and no turn is running, so the edit's check waits for a turn the loop posts.
        /// </summary>
        /// <param name="refused">
        /// Whether the body refuses the edit. A refused edit changes nothing, so the body queues no delivery, and its
        /// check waits all the same.
        /// </param>
        public void EditOutsideAnyRun(bool refused = false)
        {
            var exporter = Exporter;
            var edits = 0;
            ViewModel.RefusesEdits = refused;
            Sink.OnReceive = stream =>
            {
                if (stream == Draft && edits++ == 0)
                    exporter.Run(EditBody, Bytes("a body edited outside any run"));
            };

            ViewModel.Draft.Edit(Shows("a draft changed outside any run"));
            Sink.OnReceive = null;
            ViewModel.RefusesEdits = false;
            _shown.Add(("the body edited outside any run", ViewModel.Body.Current));
            Assert.Equal(1, edits);
        }

        /// <summary>Lists the values the screen's edits put into the two editables, as values that were shown.</summary>
        public void ShowsWhatItHoldsNow()
        {
            _shown.Add(("the body the view model holds", ViewModel.Body.Current));
            _shown.Add(("the draft the view model holds", ViewModel.Draft.Current));
        }

        /// <summary>The view model shows another value in every place. Nothing of its own holds the earlier ones.</summary>
        public void ShowsSomethingElse()
        {
            ViewModel.Title.Set(new Page("another title"));
            ViewModel.Body.Set(new Page("another body"));
            ViewModel.Draft.Edit(new Page("another draft"));
            ViewModel.Lines.Apply([new ListOp<Line>.Clear()]);
            ViewModel.Extras.Clear();

            // A derived state that nothing watches keeps the value it last computed until it is read again. That is
            // the view model's own state, not something left of the screen, so the view model reads it here.
            Assert.Equal("another title, in short", ViewModel.Summary.Current.Text);
        }

        /// <summary>
        /// Lists what must be gone: every value shown, the exporter unless it was kept, and the view model with its
        /// streams unless it lives on. Unless the exporter lives on, not disposed, also its sink and the writers its
        /// messages were written with. The exporter lets go of its view model, as Oahu's own side of it holds none.
        /// </summary>
        public void MustGo(Left left, bool viewModel = true, bool exporterLives = false)
        {
            foreach (var (name, shown) in _shown)
                left.Go(name, shown);
            if (!exporterLives)
            {
                left.Go("the sink", Sink);
                foreach (var writer in Exporter.Writers)
                {
                    if (writer.Target is { } written)
                        left.Go("a writer a message was written with", written);
                }
            }

            if (!left.Kept.Exists(kept => ReferenceEquals(kept.Kept, Exporter)))
                left.Go("the exporter", Exporter);
            if (viewModel)
            {
                left.Go("the view model", ViewModel);
                left.Go("the title's state", ViewModel.Title);
                left.Go("the body's editable", ViewModel.Body);
                left.Go("the draft's editable", ViewModel.Draft);
                left.Go("the keyed list", ViewModel.Lines);
                left.Go("the keyed list that is not Oahu's own", ViewModel.Extras);
                left.Go("the events", ViewModel.Notices);
                left.Go("the derived state", ViewModel.Summary);
            }

            Exporter.LetGo();
        }
    }

    private sealed class ViewModel
    {
        public ViewModel()
        {
            Summary = OahuState.Derive(Title, static title => new Page(title.Text + ", in short"));
            Body = new(new Page("no body"), (held, proposed) => RefusesEdits ? held : proposed);
        }

        public StateSource<Page> Title { get; } = new(new Page("no title"));

        public EditableSource<Page> Body { get; }

        /// <summary>Whether the body keeps the value it holds when an edit proposes another.</summary>
        public bool RefusesEdits { get; set; }

        public CustomEditable Draft { get; } = new();

        public KeyedListSource<Line> Lines { get; } = new();

        public CustomList Extras { get; } = new();

        public EventSource<Page> Notices { get; } = new();

        public IOahuState<Page> Summary { get; }

        public Task Running { get; set; } = Task.CompletedTask;

        /// <summary>What the method the screen calls does.</summary>
        public Action? Acting { get; set; }
    }

    // An editable that is not Oahu's own. It delivers during the call that changes it, and can keep the observers it
    // was given after their subscriptions are disposed.
    private sealed class CustomEditable : IOahuEditable<Page>
    {
        private readonly List<IObserver<Page>> _observers = [];

        /// <summary>Where it puts each observer it is given, and leaves it.</summary>
        public List<object>? Keeps { get; set; }

        /// <summary>Runs at the end of each edit.</summary>
        public Action? Edited { get; set; }

        public Page Current { get; private set; } = new("no draft");

        public void Edit(Page value)
        {
            Current = value;
            foreach (var observer in _observers.ToArray())
                observer.OnNext(value);

            Edited?.Invoke();
        }

        public IDisposable Subscribe(IObserver<Page> observer)
        {
            _observers.Add(observer);
            Keeps?.Add(observer);
            observer.OnNext(Current);
            return new Ended(this, observer);
        }

        private sealed class Ended(CustomEditable editable, IObserver<Page> observer) : IDisposable
        {
            public void Dispose() => editable._observers.Remove(observer);
        }
    }

    // A keyed list that is not Oahu's own. It delivers during the call that changes it, and can keep its observers.
    private sealed class CustomList : IOahuKeyedList<Line>
    {
        private readonly List<IObserver<IReadOnlyList<ListOp<Line>>>> _observers = [];
        private readonly List<Line> _lines = [];

        /// <summary>Where it puts each observer it is given, and leaves it.</summary>
        public List<object>? Keeps { get; set; }

        public IReadOnlyList<Line> Items => _lines;

        public void Add(Line line)
        {
            _lines.Add(line);
            Send([new ListOp<Line>.Insert(_lines.Count - 1, line)]);
        }

        public void Clear()
        {
            _lines.Clear();
            Send([new ListOp<Line>.Clear()]);
        }

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<Line>>> observer)
        {
            _observers.Add(observer);
            Keeps?.Add(observer);

            // A keyed list replays its rows as one batch, and an empty one as one Clear.
            observer.OnNext(
                _lines.Count == 0
                    ? [new ListOp<Line>.Clear()]
                    : [.. _lines.Select(static (line, index) => new ListOp<Line>.Insert(index, line))]);
            return new Ended(this, observer);
        }

        private void Send(IReadOnlyList<ListOp<Line>> batch)
        {
            foreach (var observer in _observers.ToArray())
                observer.OnNext(batch);
        }

        private sealed class Ended(CustomList list, IObserver<IReadOnlyList<ListOp<Line>>> observer) : IDisposable
        {
            public void Dispose() => list._observers.Remove(observer);
        }
    }

    private sealed class ScreenExporter(ViewModel viewModel) : OahuExporter("TeardownViewModel", 0x54454152444F574EUL)
    {
        private ViewModel? _viewModel = viewModel;

        /// <summary>The writers the codecs were given, each once.</summary>
        public List<WeakReference> Writers { get; } = [];

        /// <summary>Runs as a stream is opened, before it forwards.</summary>
        public Action? Opening { get; set; }

        public void LetGo() => _viewModel = null;

        // The codecs are the exporter's own methods, not static ones: an observer that kept its codec would keep the
        // exporter by it.
        protected override IDisposable? OpenStream(int stream)
        {
            Opening?.Invoke();
            var viewModel = _viewModel!;
            return stream switch
            {
                Title => Forward(stream, viewModel.Title, Write),
                Body => Forward(stream, viewModel.Body, Write),
                Draft => Forward(stream, viewModel.Draft, Write),
                Lines => ForwardList(stream, viewModel.Lines, WriteLine),
                Notices => Forward(stream, viewModel.Notices, Write),
                Summary => Forward(stream, viewModel.Summary, Write),
                Extras => ForwardList(stream, viewModel.Extras, WriteLine),
                _ => null,
            };
        }

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            var viewModel = _viewModel!;
            switch (member)
            {
                case EditBody:
                    CallEdit(argument, static (ref OahuReader reader) => new Page(reader.ReadString()), Body, viewModel.Body);
                    break;
                case EditDraft:
                    CallEdit(
                        argument, static (ref OahuReader reader) => new Page(reader.ReadString()), Draft, viewModel.Draft);
                    break;
                case Wait:
                    CallTask(argument, _ => viewModel.Running);
                    break;
                case Act:
                    Call(argument, () => viewModel.Acting?.Invoke());
                    break;
            }
        }

        private void Write(OahuWriter writer, Page page)
        {
            Seen(writer);
            writer.WriteString(page.Text);
        }

        private void WriteLine(OahuWriter writer, Line line)
        {
            Seen(writer);
            writer.WriteString(line.Page.Text);
        }

        private void Seen(OahuWriter writer)
        {
            if (!Writers.Exists(seen => ReferenceEquals(seen.Target, writer)))
                Writers.Add(new WeakReference(writer));
        }
    }

    private sealed class RecordingSink : IOahuSink
    {
        public int Received { get; private set; }

        public Action<int>? OnReceive { get; set; }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            Received++;
            OnReceive?.Invoke(stream);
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
