using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>Captures what the screen of each preview fixture of an assembly first receives.</summary>
public static class OahuPreviews
{
    private const string NoId = "no ID";

    // Each fixture's test loop issues mount IDs from here, so that a capture is the same bytes each time. Above the
    // random start of the Swift and Kotlin registries, below 2^62, so a captured ID names no screen of an app.
    private const long LastMountIdBeforeCapture = 3L << 61;

    private static readonly MethodInfo CreateExporter =
        typeof(OahuExporter).GetMethod(nameof(OahuExporter.Create), BindingFlags.Public | BindingFlags.Static)!;

    /// <summary>
    /// Calls each method marked <see cref="OahuPreviewAttribute"/> in <paramref name="fixtures"/>, opens a screen of
    /// the view model it returns, and writes the value each state, editable and keyed list replays to that screen, as
    /// UTF-8 JSON, to <paramref name="output"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The fixtures run one after another on the calling thread, which must have no loop, in ordinal order of their
    /// IDs. Each has a new <see cref="OahuTestLoop"/>. The fixture is called, inside a run unless it takes the loop;
    /// the posted work is run; the exporter registered for the method's return type is created, as
    /// <see cref="OahuExporter.Create{TContract}"/> finds it, and opened as a screen whose stand-in native side
    /// subscribes every stream once; the screen is closed, and then the view model is disposed if it is
    /// <see cref="IDisposable"/>, each inside a run; and the test loop ends. Work still posted and a task still
    /// running then are allowed. A fault, a failure the loop reported, and anything thrown fail the fixture. After a
    /// failure, the screen and then the view model are still closed and disposed, each once: inside a run, or directly
    /// once the test loop has ended, with what is then posted dropped. Each
    /// fixture's test loop issues the same mount IDs, in the order of its mounts, so that a capture is the same each
    /// time.
    /// </para>
    /// <para>
    /// A fixture that takes an <see cref="OahuScope"/> is called as a host builds a view model: inside
    /// <see cref="OahuScopeOwner.Build{TViewModel}"/> of a new <see cref="OahuScopeOwner"/>, which the screen then
    /// owns. The screen's close closes the scope last, which disposes the view model first, if it is
    /// <see cref="IDisposable"/>, and then each resource the scope holds, and this disposes nothing itself. What the
    /// scope throws as it closes with the screen is a failure the loop reported. If no screen owns the scope after a
    /// failure, as when the fixture threw or returned null, the scope is closed in the view model's place.
    /// </para>
    /// <para>
    /// The streams' numbers and kinds are those of the signature the registration records. Each state, editable and
    /// keyed list is kept as the bytes of the message it replays when subscribed. An event stream replays nothing, and
    /// is left out. A keyed list's replay that a test screen refuses fails the fixture, in the screen's words.
    /// </para>
    /// <para>
    /// The culture and the time zone are the caller's. Nothing is written unless every fixture is captured.
    /// </para>
    /// </remarks>
    /// <param name="fixtures">The assembly whose fixtures are captured.</param>
    /// <param name="output">Where the capture is written.</param>
    /// <exception cref="ArgumentNullException"><paramref name="fixtures"/> or <paramref name="output"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The calling thread has a loop. Or one fixture or more could not be captured: the message names each, by its
    /// type and method and its ID when known, and says why: its shape, a signature that cannot be read, its contract,
    /// an ID another fixture has, or what went wrong as it ran. What each threw is the inner exception, or in an
    /// <see cref="AggregateException"/> if several threw.
    /// </exception>
    [RequiresDynamicCode("Calls fixtures and creates exporters for contracts found by reflection.")]
    [RequiresUnreferencedCode("Finds fixtures and contracts' registrations by reflection.")]
    public static void Capture(Assembly fixtures, Stream output)
    {
        ArgumentNullException.ThrowIfNull(fixtures);
        ArgumentNullException.ThrowIfNull(output);

        Type[] types;
        try
        {
            types = fixtures.GetTypes();
        }
        catch (ReflectionTypeLoadException notLoaded)
        {
            throw new InvalidOperationException(
                $"The types of assembly '{fixtures.GetName().Name}' could not all be loaded, so its previews were " +
                "not captured.",
                notLoaded);
        }

        Capture(types, output);
    }

    /// <summary>
    /// A model of <typeparamref name="TContract"/> with the values given and no view model behind it, for a preview
    /// fixture whose state is written by hand.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The model implements the contract interface. Each state and editable holds the value
    /// <paramref name="values"/> gives it with <see cref="OahuFixedValues{TContract}.Set{T}"/>, and each keyed list the
    /// rows given with <see cref="OahuFixedValues{TContract}.Rows{T}"/>. A state or an editable whose value is
    /// nullable is null unless given, one whose value is a list is empty, and a keyed list has no rows: the values a
    /// generated Swift model's <c>preview</c> takes with a default. Every other state and editable must be given.
    /// </para>
    /// <para>
    /// Nothing of a view model runs: an editable accepts each edit as proposed, events never occur, a method does
    /// nothing, and a method that returns a <see cref="Task"/> returns one already complete. The streams are Oahu's
    /// own sources, so the model is exported, captured and opened as a test screen as any view model is.
    /// </para>
    /// <para>
    /// The streams are those of the signature the contract's registration records. It needs no loop, and can be called
    /// on any thread, with or without one: each source is made with its value and not changed, so the model is bound
    /// to no loop until a screen subscribes to it, as a view model just made is, and a value is held as it was given,
    /// a negative zero with its sign.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface, given as the type argument.</typeparam>
    /// <param name="values">Gives the values. Without it, every stream has its default.</param>
    /// <returns>The model.</returns>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TContract"/> is not an interface; or the contract has no registered exporter or several,
    /// its signature cannot be read, or its interface's properties are not the streams its signature has; or a state
    /// or an editable that must be given was not: the message names each.
    /// </exception>
    [RequiresDynamicCode("Creates a proxy of a contract interface, and sources of generic types, at run time.")]
    [RequiresUnreferencedCode("Reads a contract's registration and its interface's properties by reflection.")]
    public static TContract Fixed<TContract>(Action<OahuFixedValues<TContract>>? values = null)
        where TContract : class
    {
        var contract = typeof(TContract);
        if (!contract.IsInterface)
        {
            throw new InvalidOperationException(
                $"Fixed takes the contract interface as its type argument, and '{contract}' is not an interface. " +
                "Call it as in Fixed<IContract>(values => ...).");
        }

        var registered = RegisteredContract.Read(contract);
        var streams = new FixedStream[registered.Model.Streams.Length];
        var getters = new Dictionary<MethodInfo, FixedStream>();
        const BindingFlags Declared =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        try
        {
            foreach (var stream in registered.Model.Streams)
            {
                var property = ScreenContract.StreamProperty(contract, stream);
                var fixedStream = FixedStream.Create(stream, property.PropertyType.GetGenericArguments()[0]);
                streams[stream.Number] = fixedStream;
                getters.Add(property.GetMethod!, fixedStream);
            }

            // A property the signature lacks would have no source to return.
            var unknown = contract.GetProperties(Declared)
                .Where(property => property.GetMethod is not { } getter || !getters.ContainsKey(getter))
                .Select(property => property.Name)
                .ToList();
            if (unknown.Count > 0)
            {
                throw new InvalidOperationException(
                    "its interface declares " + string.Join(", ", unknown) + ", which its signature does not have.");
            }
        }
        catch (InvalidOperationException problem)
        {
            throw new InvalidOperationException(
                $"Contract '{contract}' cannot have a fixed model: {problem.Message}", problem);
        }

        var model = DispatchProxy.Create<TContract, FixedModelProxy>();
        ((FixedModelProxy)(object)model).Streams = getters;

        var given = new OahuFixedValues<TContract>(model, streams);
        List<string> missing;
        try
        {
            values?.Invoke(given);
        }
        finally
        {
            // Whatever the closure kept of the values gives nothing more, even if it threw.
            missing = [.. given.Return().Select(stream => stream.Model.Name)];
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"The fixed model of contract '{contract}' was given no value for " + string.Join(", ", missing) +
                ". Give each with Set: only a nullable value, a list and a keyed list have a value without one.");
        }

        return model;
    }

    /// <summary>Captures the fixtures the types declare, as <see cref="Capture(Assembly, Stream)"/> does.</summary>
    [RequiresDynamicCode("Calls fixtures and creates exporters for contracts found by reflection.")]
    [RequiresUnreferencedCode("Finds fixtures and contracts' registrations by reflection.")]
    internal static void Capture(IEnumerable<Type> types, Stream output)
    {
        CheckThread();

        var fixtures = new List<Fixture>();
        foreach (var type in types)
        {
            const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static |
                BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(Declared))
            {
                OahuPreviewAttribute? preview;
                try
                {
                    preview = method.GetCustomAttribute<OahuPreviewAttribute>();
                }
                catch (Exception unreadable)
                {
                    // Such as an attribute of a type whose assembly is missing: the method may be a fixture.
                    var unknown = new Fixture(method, SourceOf(method)) { Title = method.Name };
                    unknown.Fail(
                        "its attributes could not be read, so it may be a fixture: " +
                        $"{unreadable.GetType()}: {unreadable.Message}",
                        unreadable);
                    fixtures.Add(unknown);
                    continue;
                }

                if (preview is not null)
                    fixtures.Add(Read(method, preview));
            }
        }

        // Every fixture whose ID is known takes part, whatever else is wrong with it.
        foreach (var same in fixtures.Where(fixture => fixture.Id is not null)
                     .GroupBy(fixture => fixture.Id, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            foreach (var fixture in same)
            {
                var others = same.Where(other => other != fixture).Select(other => other.Source)
                    .Order(StringComparer.Ordinal);
                fixture.Fail($"its ID is also the ID of {string.Join(", ", others)}");
            }
        }

        foreach (var fixture in fixtures.Where(each => each.Reasons.Count == 0).OrderBy(each => each.Id, StringComparer.Ordinal))
            Run(fixture);

        if (fixtures.Any(fixture => fixture.Reasons.Count > 0))
            throw Failed(fixtures.Where(fixture => fixture.Reasons.Count > 0));

        Write(fixtures.OrderBy(fixture => fixture.Id, StringComparer.Ordinal), output);
    }

    // Each fixture creates a loop on this thread, so the thread must have none. Checked once, before anything runs.
    private static void CheckThread()
    {
        try
        {
            new OahuTestLoop().Dispose();
        }
        catch (InvalidOperationException hasALoop)
        {
            throw new InvalidOperationException(
                "Previews cannot be captured on this thread, because it already has an Oahu loop or is creating one. " +
                "Capture them on a thread that has no loop.",
                hasALoop);
        }
    }

    // Checks the method's shape and reads its contract and its ID. Each reason it cannot run is the fixture's.
    [RequiresDynamicCode("Reads a contract's registration by a generic type made at run time.")]
    [RequiresUnreferencedCode("Reads a contract's registration and its signature by reflection.")]
    private static Fixture Read(MethodInfo method, OahuPreviewAttribute preview)
    {
        var fixture = new Fixture(method, SourceOf(method))
        {
            Id = preview.Id is "" ? null : preview.Id,
            Title = preview.Title ?? method.Name.Replace('_', ' '),
        };
        if (!method.IsPublic)
            fixture.Fail("it is not public");
        if (!method.IsStatic)
            fixture.Fail("it is not static");

        Type? contract = null;
        try
        {
            // The types the signature names are loaded here, and one whose assembly is missing throws.
            if (method.ContainsGenericParameters)
                fixture.Fail("it is generic or declared in a generic type");

            var parameters = method.GetParameters().Select(parameter => parameter.ParameterType).ToArray();
            if (parameters.Any(type => type != typeof(OahuTestLoop) && type != typeof(OahuScope)) ||
                parameters.Distinct().Count() != parameters.Length)
            {
                fixture.Fail("it takes parameters other than one OahuTestLoop, one OahuScope, or one of each");
            }
            else
            {
                fixture.Parameters = parameters;
            }

            contract = method.ReturnType;
        }
        catch (Exception unreadable)
        {
            fixture.Fail($"its signature could not be read: {unreadable.GetType()}: {unreadable.Message}", unreadable);
        }

        if (contract is null)
        {
            // The signature could not be read, so neither can its contract.
        }
        else if (!contract.IsInterface || contract.ContainsGenericParameters)
        {
            fixture.Fail($"it returns '{contract}', which is not a contract interface");
        }
        else
        {
            try
            {
                fixture.Contract = RegisteredContract.Read(contract);
                if (preview.Id is null)
                    fixture.Id = fixture.Contract.Model.NativeName + "." + method.Name;
            }
            catch (InvalidOperationException notRegistered)
            {
                fixture.Fail(notRegistered.Message, notRegistered.InnerException);
            }
        }

        if (preview.Id is "")
            fixture.Fail("its ID is empty");

        return fixture;
    }

    private static string SourceOf(MethodInfo method) => method.DeclaringType!.FullName + "." + method.Name;

    // Runs one fixture on its own test loop, and keeps the replays of its streams or the reason it failed.
    [RequiresDynamicCode("Creates the exporter of a contract found by reflection.")]
    [RequiresUnreferencedCode("Creates the exporter of a contract found by reflection.")]
    private static void Run(Fixture fixture)
    {
        OahuTestLoop? loop = null;
        object? viewModel = null;
        OahuScreen<StandIn>? screen = null;

        // The scope of a fixture that takes one, while it is the capture's to close: until its screen owns it.
        OahuScopeOwner? scope = null;
        var step = "its test loop was created";
        try
        {
            loop = new OahuTestLoop(LastMountIdBeforeCapture);
            step = "it was called";
            if (fixture.TakesScope)
                scope = new OahuScopeOwner();
            if (fixture.TakesLoop)
                viewModel = Call(fixture, loop, scope);
            else
                loop.Run(() => viewModel = Call(fixture, loop, scope));

            if (viewModel is null)
            {
                fixture.Fail("it returned null");
                return;
            }

            step = "its posted work ran";
            loop.RunPosted();

            step = "its screen was opened";
            var model = fixture.Contract!.Model;
            StandIn? standIn = null;
            loop.Run(() =>
            {
                var exporter = (OahuExporter)CreateExporter.MakeGenericMethod(fixture.Contract.Contract)
                    .Invoke(null, BindingFlags.DoNotWrapExceptions, null, [viewModel], CultureInfo.InvariantCulture)!;
                if (exporter.ContractHash != model.Hash)
                {
                    exporter.Dispose();
                    throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                        $"Its exporter has hash {exporter.ContractHash:x16}, and the signature its registration records has hash {model.Hash:x16}."));
                }

                // The screen owns the scope once it is created, and closes it last. Until then it is the capture's.
                standIn = new StandIn(exporter.ContractHash);
                screen = exporter.CreateOwnedScreen(standIn, static _ => { }, scope);
                scope = null;
                foreach (var stream in model.Streams)
                    standIn.Subscribe(exporter, stream.Number);
            });

            step = "its replays were checked";
            var replays = new List<(int, byte[])>();
            foreach (var stream in model.Streams.Where(each => each.Kind != StreamKind.Events))
            {
                if (!standIn!.Replays.TryGetValue(stream.Number, out var replay))
                {
                    fixture.Fail(string.Create(CultureInfo.InvariantCulture,
                        $"its stream {stream.Number}, {stream.Name}, sent no value when it was subscribed"));
                    return;
                }

                if (stream.Kind == StreamKind.KeyedList && Refusal(fixture.Contract, stream, replay) is { } refused)
                {
                    fixture.Fail(refused);
                    return;
                }

                replays.Add((stream.Number, replay));
            }

            // Inside runs, so that code after an await in a close or a disposal resumes on the loop.
            step = "its screen was closed";
            loop.Run(() =>
            {
                var opened = screen!;
                screen = null;
                opened.Dispose();
            });

            // A scope has disposed its view model already, first, as it closed with the screen.
            if (!fixture.TakesScope)
            {
                step = "its view model was disposed";
                loop.Run(() =>
                {
                    var disposable = viewModel as IDisposable;
                    viewModel = null;
                    disposable?.Dispose();
                });
            }

            if (loop.Loop.GetFirstFault() is { } fault)
            {
                fixture.Fail($"the loop faulted: {fault.Message}", fault);
                return;
            }

            if (loop.TakeFailures() is { Count: > 0 } reported)
            {
                var failures = reported.Select(failure => failure.Exception).ToArray();
                fixture.Fail(
                    "the loop reported a failure: a method or a close threw, or a task failed. " +
                    string.Join(" ", failures.Select(failure => $"{failure.GetType()}: {failure.Message}")),
                    failures.Length == 1 ? failures[0] : new AggregateException(failures));
                return;
            }

            fixture.Streams = replays;
        }
        catch (Exception thrown)
        {
            fixture.Fail($"it threw {thrown.GetType()} as {step}: {thrown.Message}", thrown);
        }
        finally
        {
            // After a failure, the screen and then the view model are each closed in an attempt of its own, so that
            // one that throws, or a run of the first that ends the loop, still leaves the second its attempt. Their
            // exceptions are not reported over the failure's. A scope disposes its own view model: its screen closes
            // it, or the capture does if no screen owns it, as after a fixture that threw with resources in it.
            if (loop is not null)
            {
                if (screen is { } open)
                {
                    screen = null;
                    CleanUp(loop, open.Dispose);
                }

                if (scope is { } unowned)
                {
                    scope = null;
                    CleanUp(loop, unowned.Dispose);
                }

                if (!fixture.TakesScope && viewModel is IDisposable disposable)
                {
                    viewModel = null;
                    CleanUp(loop, disposable.Dispose);
                }

                loop.Dispose();
            }
        }
    }

    // Why a test screen refuses a keyed list's replay, in its words, which name the stream, or null. The replay is
    // decoded with the rows' codec alone and checked by a test screen's keyed list, which reads no connection.
    [RequiresDynamicCode("Builds the codec and the keyed list of a contract's row type found by reflection.")]
    [RequiresUnreferencedCode("Reads a contract's row type by reflection.")]
    private static string? Refusal(RegisteredContract contract, StreamModel stream, byte[] replay)
    {
        var row = contract.Contract.GetProperty(stream.Name)!.PropertyType.GetGenericArguments()[0];
        var client = typeof(ClientKeyedList<>).MakeGenericType(row);
        var binding = new StreamBinding(stream, client, new WireCodecs(contract.Model).Batch(stream.Type, row), null);
        return ((ClientStream)Activator.CreateInstance(client, null, binding)!).Receive(replay, first: true);
    }

    // Calls the action once: inside a run, so that code after an await in it resumes on the loop, or, if the run was
    // refused before it called the action, as it is once the loop has ended, directly, with a context that drops what
    // is posted to it, as the ended test loop drops its later posts. So what async void work throws after an await is
    // dropped too, and does not end the process from the thread pool. What either call throws is dropped.
    private static void CleanUp(OahuTestLoop loop, Action action)
    {
        var called = false;
        try
        {
            loop.Run(() =>
            {
                called = true;
                action();
            });
        }
        catch (Exception)
        {
        }

        if (called)
            return;

        var callers = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(Dropping.Instance);
        try
        {
            action();
        }
        catch (Exception)
        {
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(callers);
        }
    }

    // Drops what is posted to it. Send still calls on the calling thread.
    private sealed class Dropping : SynchronizationContext
    {
        public static Dropping Instance { get; } = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
        }

        public override SynchronizationContext CreateCopy() => this;
    }

    // Calls the fixture with what it takes, and returns its view model, or null if it returned none. A fixture that
    // takes a scope is called as a host builds a view model, by the owner, so that the view model is the scope's.
    [RequiresDynamicCode("Calls a fixture found by reflection.")]
    private static object? Call(Fixture fixture, OahuTestLoop loop, OahuScopeOwner? owner)
    {
        if (owner is null)
            return Invoke(null);

        var returnedNull = false;
        try
        {
            return owner.Build(scope =>
            {
                var viewModel = Invoke(scope);
                returnedNull = viewModel is null;
                return viewModel!;
            });
        }
        catch (InvalidOperationException) when (returnedNull)
        {
            // The owner's refusal of a factory that returns null. The capture says it in its own words.
            return null;
        }

        object? Invoke(OahuScope? scope) => fixture.Method.Invoke(
            null,
            BindingFlags.DoNotWrapExceptions,
            null,
            [.. fixture.Parameters.Select(type => type == typeof(OahuScope) ? (object)scope! : loop)],
            CultureInfo.InvariantCulture);
    }

    // One line for each fixture, with all its reasons, in ordinal order of the fixture. What was thrown is in the
    // same order.
    private static InvalidOperationException Failed(IEnumerable<Fixture> failed)
    {
        var sorted = failed.OrderBy(fixture => fixture.Source, StringComparer.Ordinal)
            .ThenBy(fixture => fixture.Id ?? NoId, StringComparer.Ordinal).ToList();
        var lines = sorted.Select(fixture => $"{fixture.Source} ({fixture.Id ?? NoId}): {string.Join("; ", fixture.Reasons)}.");
        var message = string.Create(CultureInfo.InvariantCulture, $"{sorted.Count} preview fixture(s) could not be captured:") +
            "\n" + string.Join("\n", lines);
        var thrown = sorted.SelectMany(fixture => fixture.Exceptions).ToList();
        return thrown.Count switch
        {
            0 => new InvalidOperationException(message),
            1 => new InvalidOperationException(message, thrown[0]),
            _ => new InvalidOperationException(message, new AggregateException(thrown)),
        };
    }

    private static void Write(IEnumerable<Fixture> captured, Stream output)
    {
        var options = new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        using (var json = new Utf8JsonWriter(output, options))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteStartArray("previews");
            foreach (var fixture in captured)
            {
                var contract = fixture.Contract!.Contract;
                json.WriteStartObject();
                json.WriteString("id", fixture.Id);
                json.WriteString("title", fixture.Title);
                json.WriteString("name", fixture.Method.Name);
                json.WriteString("source", fixture.Source);
                json.WriteStartObject("contract");
                json.WriteString("name", contract.FullName);
                json.WriteString("assembly", contract.Assembly.GetName().Name);
                json.WriteString("hash", ContractSignature.HashText(fixture.Contract.Model.Hash));
                json.WriteEndObject();
                json.WriteStartArray("streams");
                foreach (var (number, value) in fixture.Streams!)
                {
                    json.WriteStartObject();
                    json.WriteNumber("number", number);
                    json.WriteBase64String("value", value);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        output.WriteByte((byte)'\n');
    }

    // A fixture and what is known of it: its ID, null until known, and each reason it cannot be captured, as the end
    // of a sentence that starts with the fixture, with what was thrown for it.
    private sealed class Fixture(MethodInfo method, string source)
    {
        public MethodInfo Method => method;

        public string Source => source;

        public string? Id { get; set; }

        public required string Title { get; init; }

        // The types of its parameters, in its order: an OahuTestLoop, an OahuScope, both or neither.
        public Type[] Parameters { get; set; } = [];

        public bool TakesLoop => Parameters.Contains(typeof(OahuTestLoop));

        public bool TakesScope => Parameters.Contains(typeof(OahuScope));

        public RegisteredContract? Contract { get; set; }

        public List<(int Number, byte[] Value)>? Streams { get; set; }

        public List<string> Reasons { get; } = [];

        public List<Exception> Exceptions { get; } = [];

        // The reason on one line, as a message can have several, with its first letter in lower case and no full
        // stop at its end: the line has one.
        public void Fail(string reason, Exception? exception = null)
        {
            reason = reason.ReplaceLineEndings(" ").Trim();
            Reasons.Add(reason.Length == 0 ? reason : char.ToLowerInvariant(reason[0]) + reason[1..].TrimEnd('.'));
            if (exception is not null)
                Exceptions.Add(exception);
        }
    }

    // The native side of a captured screen: it connects its sink as the screen is created, subscribes each stream in
    // its own native call, and keeps the first message a stream sends while it is subscribed, which is its replay.
    private sealed class StandIn(ulong hash) : IOahuScreenProvider<StandIn>, IOahuSink
    {
        private int? _subscribing;

        public Dictionary<int, byte[]> Replays { get; } = [];

        ulong IOahuScreenProvider<StandIn>.ContractHash => hash;

        public void Subscribe(OahuExporter exporter, int stream)
        {
            _subscribing = stream;
            try
            {
                exporter.Subscribe(stream);
            }
            finally
            {
                _subscribing = null;
            }
        }

        StandIn IOahuScreenProvider<StandIn>.CreateScreen(OahuExporter exporter)
        {
            exporter.Connect(this);
            return this;
        }

        void IOahuSink.Receive(int stream, ReadOnlySpan<byte> message)
        {
            if (stream == _subscribing && !Replays.ContainsKey(stream))
                Replays.Add(stream, message.ToArray());
        }

        void IOahuSink.Complete(long call)
        {
        }
    }
}
