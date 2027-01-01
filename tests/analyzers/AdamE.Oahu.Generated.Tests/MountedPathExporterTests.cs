using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

internal sealed record MountedEntry(string Key, long MountId);

[OahuContract]
internal interface IMountedPathViewModel
{
    IOahuState<OahuList<MountedEntry>> Path { get; }
    void Replace(OahuList<MountedEntry> entries);
}

/// <summary>The caller supplies the whole path. Oahu delivers the state and manages the individual mounts.</summary>
public sealed class MountedPathExporterTests
{
    [Fact]
    public void Changing_only_the_ordinal_spelling_of_a_key_reaches_the_sink_before_Run_returns()
    {
        using var loop = new OahuTestLoop();
        var mount = loop.Mount<IBookViewModel>(new Book("Emma"));
        using var exporter = OahuExporter.Create<IMountedPathViewModel>(new Model());
        var sink = new RecordingSink();
        exporter.Connect(sink);
        exporter.Subscribe(0);
        var composed = new MountedEntry("\u00e9", mount.Id);
        var decomposed = new MountedEntry("e\u0301", mount.Id);

        Assert.Empty(Read(Assert.Single(sink.Of(0))));
        sink.Messages.Clear();
        Replace(exporter, [composed]);
        Assert.Equal([composed], Read(Assert.Single(sink.Of(0))));
        sink.Messages.Clear();
        Replace(exporter, [decomposed]);
        Assert.Equal([decomposed], Read(Assert.Single(sink.Of(0))));

        mount.Dispose();
        loop.RunPosted();
        loop.Finish();
    }

    [Fact]
    public void Replacing_a_mount_from_the_sink_delivers_only_the_latest_path_after_the_callback_returns()
    {
        using var loop = new OahuTestLoop();
        var book = new Book("Emma");
        var first = loop.Mount<IBookViewModel>(book);
        var other = loop.Mount<IBookViewModel>(new Book("Persuasion"));
        var original = new MountedEntry("a", first.Id);
        var retained = new MountedEntry("b", other.Id);
        OahuMount? replacement = null;
        using var exporter = OahuExporter.Create<IMountedPathViewModel>(new Model());
        var trace = new List<string>();
        var sink = new RecordingSink(_ =>
        {
            trace.Add("receive");
            if (trace.Count != 2) // The first message is the subscription replay.
                return;

            first.Dispose();
            Replace(exporter, [retained]);
            replacement = loop.Mount<IBookViewModel>(book);
            Replace(exporter, [new MountedEntry("a", replacement.Id), retained]);
            trace.Add("callback returned");
        });
        exporter.Connect(sink);
        exporter.Subscribe(0);

        Replace(exporter, [original, retained]);

        Assert.Equal(["receive", "receive", "callback returned", "receive"], trace);
        Assert.NotNull(replacement);
        Assert.NotEqual(first.Id, replacement.Id);
        Assert.Equal(OahuMountState.Closing, first.State);
        loop.RunPosted();
        Assert.Collection(sink.Of(0),
            replay => Assert.Empty(Read(replay)),
            before => Assert.Equal([original, retained], Read(before)),
            after => Assert.Equal([new MountedEntry("a", replacement.Id), retained], Read(after)));
        Assert.Equal(OahuMountState.Closed, first.State);
        Assert.Equal(OahuMountState.Open, replacement.State);
        Assert.Equal(OahuMountState.Open, other.State);
        replacement.Dispose();
        other.Dispose();
        loop.Finish();
    }

    [Fact]
    public void A_failed_factory_in_a_member_call_releases_its_child_and_the_exporter_can_run_again()
    {
        using var loop = new OahuTestLoop();
        var failure = new InvalidOperationException("Factory failed.");
        OahuMount? child = null;
        var mount = loop.Mount<IBookViewModel>(new Book("Persuasion"));
        var entry = new MountedEntry("b", mount.Id);
        var model = new Model();
        using var exporter = OahuExporter.Create<IMountedPathViewModel>(model);
        var sink = new RecordingSink();
        exporter.Connect(sink);
        exporter.Subscribe(0);
        model.BeforeReplace = () => loop.Mount<IBookViewModel>(scope =>
        {
            child = scope.Add(loop.Mount<IBookViewModel>(new Book("Emma")));
            throw failure;
        });

        Replace(exporter, [entry]);

        Assert.Same(failure, Assert.Single(loop.TakeFailures()).Exception);
        Assert.NotNull(child);
        Assert.Equal(OahuMountState.Closing, child.State);
        loop.RunPosted();
        Assert.Equal(OahuMountState.Closed, child.State);
        Assert.Equal(OahuMountState.Open, mount.State);
        Assert.Empty(Read(Assert.Single(sink.Of(0))));

        model.BeforeReplace = null;
        Replace(exporter, [entry]);
        Assert.Collection(sink.Of(0),
            replay => Assert.Empty(Read(replay)),
            after => Assert.Equal([entry], Read(after)));
        mount.Dispose();
        loop.RunPosted();
        loop.Finish();
    }

    private sealed class Model : IMountedPathViewModel
    {
        private readonly StateSource<OahuList<MountedEntry>> _path = new([]);
        public IOahuState<OahuList<MountedEntry>> Path => _path;
        public Action? BeforeReplace { get; set; }

        public void Replace(OahuList<MountedEntry> entries)
        {
            BeforeReplace?.Invoke();
            _path.Set(entries);
        }
    }

    private static void Replace(OahuExporter exporter, OahuList<MountedEntry> entries)
    {
        var writer = new OahuWriter();
        writer.WriteList(entries, static (w, entry) =>
        {
            w.WriteString(entry.Key);
            w.WriteLong(entry.MountId);
        });
        exporter.Run(0, writer.WrittenSpan);
    }

    private static OahuList<MountedEntry> Read(byte[] message)
    {
        var reader = new OahuReader(message);
        var entries = reader.ReadList(static (ref OahuReader r) => new MountedEntry(r.ReadString(), r.ReadLong()));
        reader.EnsureEnd();
        return entries;
    }
}
