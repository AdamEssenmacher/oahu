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
    /// IDs. Each has a new <see cref="OahuTestLoop"/>. The fixture is called, inside a run when it takes no parameter;
    /// the posted work is run; the exporter registered for the method's return type is created, as
    /// <see cref="OahuExporter.Create{TContract}"/> finds it, and opened as a screen whose stand-in native side
    /// subscribes every stream once; the screen is closed; the view model is disposed if it is
    /// <see cref="IDisposable"/>; and the test loop ends. Work still posted and a task still running then are
    /// allowed. A fault, a failure the loop reported, and anything thrown fail the fixture.
    /// </para>
    /// <para>
    /// The streams' numbers and kinds are those of the signature the registration records. Each state, editable and
    /// keyed list is kept as the bytes of the message it replays when subscribed. An event stream replays nothing, and
    /// is left out.
    /// </para>
    /// <para>
    /// The culture and the time zone are the caller's. Nothing is written unless every fixture is captured.
    /// </para>
    /// </remarks>
    /// <param name="fixtures">The assembly whose fixtures are captured.</param>
    /// <param name="output">Where the capture is written.</param>
    /// <exception cref="ArgumentNullException"><paramref name="fixtures"/> or <paramref name="output"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// One fixture or more could not be captured. The message names each, by its type and method and its ID, and
    /// says why: its shape, its contract, an ID another fixture has, or what went wrong as it ran. What each threw is
    /// the inner exception, or in an <see cref="AggregateException"/> if several threw.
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

    /// <summary>Captures the fixtures the types declare, as <see cref="Capture(Assembly, Stream)"/> does.</summary>
    [RequiresDynamicCode("Calls fixtures and creates exporters for contracts found by reflection.")]
    [RequiresUnreferencedCode("Finds fixtures and contracts' registrations by reflection.")]
    internal static void Capture(IEnumerable<Type> types, Stream output)
    {
        var problems = new List<Problem>();
        var fixtures = new List<Fixture>();
        foreach (var type in types)
        {
            const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static |
                BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(Declared))
            {
                if (method.GetCustomAttribute<OahuPreviewAttribute>() is { } preview)
                    Read(method, preview, fixtures, problems);
            }
        }

        foreach (var same in fixtures.GroupBy(fixture => fixture.Id, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            foreach (var fixture in same)
            {
                var others = string.Join(", ", same.Where(other => other != fixture).Select(other => other.Source));
                problems.Add(new(fixture.Source, fixture.Id, $"its ID is also the ID of {others}.", null));
                fixture.Duplicate = true;
            }
        }

        var captured = new List<Captured>();
        foreach (var fixture in fixtures.Where(each => !each.Duplicate).OrderBy(each => each.Id, StringComparer.Ordinal))
        {
            var streams = Run(fixture, problems);
            if (streams is not null)
                captured.Add(new(fixture, streams));
        }

        if (problems.Count > 0)
            throw Failed(problems);

        Write(captured, output);
    }

    // Checks the method's shape and reads its contract. A fixture that passes is added to fixtures, and each reason
    // one does not is a problem.
    [RequiresDynamicCode("Reads a contract's registration by a generic type made at run time.")]
    [RequiresUnreferencedCode("Reads a contract's registration and its signature by reflection.")]
    private static void Read(MethodInfo method, OahuPreviewAttribute preview, List<Fixture> fixtures, List<Problem> problems)
    {
        var source = method.DeclaringType!.FullName + "." + method.Name;
        var reasons = new List<string>();
        if (!method.IsPublic)
            reasons.Add("it is not public");
        if (!method.IsStatic)
            reasons.Add("it is not static");
        if (method.ContainsGenericParameters)
            reasons.Add("it is generic or declared in a generic type");

        var parameters = method.GetParameters();
        var takesLoop = parameters is [{ ParameterType: var only }] && only == typeof(OahuTestLoop);
        if (parameters.Length > 0 && !takesLoop)
            reasons.Add("it takes parameters other than none or one OahuTestLoop");

        var contract = method.ReturnType;
        RegisteredContract? registered = null;
        if (!contract.IsInterface || contract.ContainsGenericParameters)
        {
            reasons.Add($"it returns '{contract}', which is not a contract interface");
        }
        else
        {
            try
            {
                registered = RegisteredContract.Read(contract);
            }
            catch (InvalidOperationException notRegistered)
            {
                reasons.Add(Sentence(notRegistered.Message));
            }
        }

        if (preview.Id is "")
            reasons.Add("its ID is empty");

        var id = preview.Id is { Length: > 0 } given ? given : registered is null ? NoId : registered.Model.NativeName + "." + method.Name;
        if (reasons.Count > 0)
        {
            problems.Add(new(source, id, string.Join("; ", reasons) + ".", null));
            return;
        }

        fixtures.Add(new(method, source, id, preview.Title ?? method.Name.Replace('_', ' '), takesLoop, registered!));
    }

    // Runs one fixture on its own test loop: returns the replays of its streams, or null after adding the problem.
    [RequiresDynamicCode("Creates the exporter of a contract found by reflection.")]
    [RequiresUnreferencedCode("Creates the exporter of a contract found by reflection.")]
    private static List<(int Number, byte[] Value)>? Run(Fixture fixture, List<Problem> problems)
    {
        OahuTestLoop? loop = null;
        object? viewModel = null;
        OahuScreen<StandIn>? screen = null;
        var step = "it was called";
        try
        {
            loop = new OahuTestLoop();
            if (fixture.TakesLoop)
                viewModel = Call(fixture, loop);
            else
                loop.Run(() => viewModel = Call(fixture, null));

            if (viewModel is null)
                return Fail("it returned null.", null);

            step = "its posted work ran";
            loop.RunPosted();

            step = "its screen was opened";
            var model = fixture.Contract.Model;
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

                standIn = new StandIn(exporter.ContractHash);
                screen = exporter.CreateOwnedScreen(standIn, static _ => { });
                foreach (var stream in model.Streams)
                    standIn.Subscribe(exporter, stream.Number);
            });

            var replays = new List<(int, byte[])>();
            foreach (var stream in model.Streams.Where(each => each.Kind != StreamKind.Events))
            {
                if (!standIn!.Replays.TryGetValue(stream.Number, out var replay))
                {
                    return Fail(string.Create(CultureInfo.InvariantCulture,
                        $"its stream {stream.Number}, {stream.Name}, sent no value when it was subscribed."), null);
                }

                replays.Add((stream.Number, replay));
            }

            step = "its screen was closed";
            var opened = screen!;
            screen = null;
            opened.Dispose();

            step = "its view model was disposed";
            var disposable = viewModel as IDisposable;
            viewModel = null;
            disposable?.Dispose();

            if (loop.Loop.GetFirstFault() is { } fault)
                return Fail($"the loop faulted: {fault.Message}", fault);
            if (loop.TakeFailures() is { Count: > 0 } failures)
            {
                return Fail(
                    "the loop reported a failure: a method or a close threw, or a task failed. " +
                    string.Join(" ", failures.Select(failure => $"{failure.GetType()}: {failure.Message}")),
                    failures.Count == 1 ? failures[0] : new AggregateException(failures));
            }

            return replays;
        }
        catch (Exception thrown)
        {
            return Fail($"it threw {thrown.GetType()} as {step}: {thrown.Message}", thrown);
        }
        finally
        {
            // After a failure, what is left is closed as far as it can be. Its own exceptions are not reported over
            // the failure's.
            try
            {
                screen?.Dispose();
                (viewModel as IDisposable)?.Dispose();
            }
            catch (Exception)
            {
            }

            loop?.Dispose();
        }

        List<(int, byte[])>? Fail(string why, Exception? exception)
        {
            problems.Add(new(fixture.Source, fixture.Id, why, exception));
            return null;
        }
    }

    [RequiresDynamicCode("Calls a fixture found by reflection.")]
    private static object? Call(Fixture fixture, OahuTestLoop? loop) =>
        fixture.Method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, loop is null ? [] : [loop],
            CultureInfo.InvariantCulture);

    private static InvalidOperationException Failed(List<Problem> problems)
    {
        var sorted = problems.OrderBy(problem => problem.Source, StringComparer.Ordinal)
            .ThenBy(problem => problem.Id, StringComparer.Ordinal).ToList();
        var lines = sorted.Select(problem => $"{problem.Source} ({problem.Id}): {problem.Why}");
        var message = string.Create(CultureInfo.InvariantCulture, $"{sorted.Count} preview fixture(s) could not be captured:") +
            "\n" + string.Join("\n", lines);
        var thrown = sorted.Where(problem => problem.Exception is not null).Select(problem => problem.Exception!).ToList();
        return thrown.Count switch
        {
            0 => new InvalidOperationException(message),
            1 => new InvalidOperationException(message, thrown[0]),
            _ => new InvalidOperationException(message, new AggregateException(thrown)),
        };
    }

    private static void Write(List<Captured> captured, Stream output)
    {
        var options = new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        using (var json = new Utf8JsonWriter(output, options))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteStartArray("previews");
            foreach (var (fixture, streams) in captured)
            {
                var contract = fixture.Contract.Contract;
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
                foreach (var (number, value) in streams)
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

    // A message as the end of a sentence that starts with the fixture: its first letter in lower case, with no full stop.
    private static string Sentence(string message) =>
        message.Length == 0 ? message : char.ToLowerInvariant(message[0]) + message[1..].TrimEnd('.');

    private sealed record Fixture(
        MethodInfo Method, string Source, string Id, string Title, bool TakesLoop, RegisteredContract Contract)
    {
        public bool Duplicate { get; set; }
    }

    private sealed record Captured(Fixture Fixture, List<(int Number, byte[] Value)> Streams);

    private sealed record Problem(string Source, string Id, string Why, Exception? Exception);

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
