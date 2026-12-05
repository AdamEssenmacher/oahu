using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Xunit;
using Lists = AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<int>>>>>>>>;
using OptionalLists = AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<AdamE.Oahu.OahuList<int?>?>?>?>?>?>?>?>;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// A value's type has at most eight lists, one inside another. The generated code for the most there can be is
/// written and read here: sent by a stream and taken by a method, with the bytes compared with ones written by hand.
/// </summary>
public sealed class ListDepthTests
{
    [Fact]
    public void Eight_lists_one_inside_another_are_written_and_read()
    {
        var one = OahuList.Create(1, -2, 3);
        var two = OahuList.Create(one, default, OahuList.Create(4));
        var three = OahuList.Create(two, default);
        var four = OahuList.Create(default, three, three);
        var five = OahuList.Create(four);
        var six = OahuList.Create(five, OahuList.Create(four, default));
        var seven = OahuList.Create(six, default);
        Lists value = OahuList.Create(seven, seven, default);

        var bytes = Sent(nameof(IListDepthsViewModel.Sent), value);

        Assert.Equal(
            Bytes(value, static (writer, value) =>
                writer.WriteList(value, static (writer, seven) =>
                    writer.WriteList(seven, static (writer, six) =>
                        writer.WriteList(six, static (writer, five) =>
                            writer.WriteList(five, static (writer, four) =>
                                writer.WriteList(four, static (writer, three) =>
                                    writer.WriteList(three, static (writer, two) =>
                                        writer.WriteList(two, static (writer, one) =>
                                            writer.WriteList(one, static (writer, item) => writer.WriteInt(item)))))))))),
            bytes);
        Assert.Equal(value, Taken(nameof(IListDepthsViewModel.Take), bytes));
    }

    // A nullable list is a list, and its ? adds none: eight lists with every one but the outermost absent somewhere.
    [Fact]
    public void Eight_lists_that_may_each_be_absent_are_written_and_read()
    {
        OahuList<int?>? one = OahuList.Create<int?>(1, null, 3);
        OahuList<OahuList<int?>?>? two = OahuList.Create(one, null, OahuList.Create<int?>());
        OahuList<OahuList<OahuList<int?>?>?>? three = OahuList.Create(two, null);
        OahuList<OahuList<OahuList<OahuList<int?>?>?>?>? four = OahuList.Create(null, three, three);
        OahuList<OahuList<OahuList<OahuList<OahuList<int?>?>?>?>?>? five = OahuList.Create(four);
        OahuList<OahuList<OahuList<OahuList<OahuList<OahuList<int?>?>?>?>?>?>? six = OahuList.Create(five, null);
        OahuList<OahuList<OahuList<OahuList<OahuList<OahuList<OahuList<int?>?>?>?>?>?>?>? seven = OahuList.Create(six, null, six);
        OptionalLists value = OahuList.Create(seven, null);

        var bytes = Sent(nameof(IListDepthsViewModel.SentOptional), value);

        Assert.Equal(
            Bytes(value, static (writer, value) =>
                writer.WriteList(value, static (writer, seven) => Optional(writer, seven, static (writer, seven) =>
                    writer.WriteList(seven, static (writer, six) => Optional(writer, six, static (writer, six) =>
                        writer.WriteList(six, static (writer, five) => Optional(writer, five, static (writer, five) =>
                            writer.WriteList(five, static (writer, four) => Optional(writer, four, static (writer, four) =>
                                writer.WriteList(four, static (writer, three) => Optional(writer, three, static (writer, three) =>
                                    writer.WriteList(three, static (writer, two) => Optional(writer, two, static (writer, two) =>
                                        writer.WriteList(two, static (writer, one) => Optional(writer, one, static (writer, one) =>
                                            writer.WriteList(one, static (writer, item) => Optional(writer, item, static (writer, item) =>
                                                writer.WriteInt(item)))))))))))))))))),
            bytes);
        Assert.Equal(value, Taken(nameof(IListDepthsViewModel.TakeOptional), bytes));
    }

    // What the stream sends for the value: the one message the sink receives.
    private static byte[] Sent<T>(string stream, T value)
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IListDepthsViewModel));
        var exporter = new ListDepthsViewModelExporter((IListDepthsViewModel)viewModel);
        var sink = new RecordingSink();
        var source = (EventSource<T>)standIn.Stream(typeof(IListDepthsViewModel).GetProperty(stream)!);
        var number = stream == nameof(IListDepthsViewModel.Sent) ? 0 : 1;
        loop.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(number);
        });

        loop.Run(() => source.Publish(value));

        var message = Assert.Single(sink.Messages);
        Assert.Equal(number, message.Stream);
        loop.Finish();
        return message.Bytes;
    }

    // What the method is called with when the screen calls it with the bytes.
    private static object? Taken(string method, byte[] bytes)
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IListDepthsViewModel));
        var exporter = new ListDepthsViewModelExporter((IListDepthsViewModel)viewModel);
        loop.Run(() =>
        {
            exporter.Connect(new RecordingSink());
            exporter.Run(method == nameof(IListDepthsViewModel.Take) ? 0 : 1, bytes);
        });

        var (called, read) = Assert.Single(standIn.Calls);
        Assert.Equal(method, called);
        loop.Finish();
        return read;
    }

    // A value that may be absent: whether it is there, then the value.
    private static void Optional<T>(OahuWriter writer, T? value, Action<OahuWriter, T> write)
        where T : struct
    {
        writer.WritePresence(value.HasValue);
        if (value is { } present)
            write(writer, present);
    }

    private static byte[] Bytes<T>(T value, Action<OahuWriter, T> write) => new OahuWriter().WriteMessage(value, write).ToArray();
}

[OahuContract]
internal interface IListDepthsViewModel
{
    IOahuEvents<Lists> Sent { get; }

    IOahuEvents<OptionalLists> SentOptional { get; }

    void Take(Lists value);

    void TakeOptional(OptionalLists value);
}
