using System.Runtime.InteropServices;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// A contract whose one type is a union of many cases, each of many fields, that holds itself: the widest method a
/// generator writes, nested as deep as the format allows.
/// </summary>
[OahuContract]
internal interface ILayeredViewModel
{
    IOahuEvents<Layered> Sent { get; }

    void Take(Layered value);
}

internal readonly record struct Corner(long Left, long Top, double Width, double Height);

internal abstract record Layered
{
    public sealed record Bottom : Layered;

    public sealed record Layer0(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer1(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer2(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer3(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer4(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer5(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer6(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer7(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer8(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer9(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer10(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer11(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer12(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer13(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer14(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer15(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer16(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer17(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer18(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;

    public sealed record Layer19(
        string Name, long Count, double Ratio, DateTimeOffset At, OahuColor? Tint, OahuList<int> Numbers, Corner Corner, Layered? Next)
        : Layered;
}

[OahuContract]
internal interface IWideRecordViewModel
{
    void Take(WideLayer value);
}

internal sealed record WideLayer(WideField Field, StackMarker Marker, WideLayer? Next);

// An inline field's managed size is independent of the number of bytes it occupies on the wire.
[StructLayout(LayoutKind.Sequential, Size = 3072)]
internal readonly record struct WideField(int Value);

internal sealed record StackMarker
{
    public StackMarker() => LayeredExporterTests.SampleReaderStack();
}

[OahuContract]
internal interface IWideListViewModel
{
    void Take(OahuList<WideListItem> items);

    void TakeMaybe(OahuList<WideListItem?> items);
}

internal readonly record struct WideListItem(WideField Field, WideChildren Children);

internal abstract record WideChildren
{
    public sealed record Items(OahuList<WideListItem> Values) : WideChildren;

    public sealed record MaybeItems(OahuList<WideListItem?> Values) : WideChildren;

    public sealed record End : WideChildren
    {
        public End() => LayeredExporterTests.SampleReaderStack();
    }
}

[OahuContract]
internal interface IWideCaseViewModel
{
    void Take(WideTree value);
}

// A union that contains itself through a case with a wide inline field.
internal abstract record WideTree
{
    public sealed record Node(WideField Field, WideTree Next) : WideTree;

    public sealed record End : WideTree
    {
        public End() => LayeredExporterTests.SampleReaderStack();
    }
}

[OahuContract]
internal interface IWideHolderViewModel
{
    void Take(HeldLayer value);
}

// A record that contains itself and holds a record with a wide inline field that does not contain itself.
internal sealed record HeldLayer(WideHolder Holder, HeldLayer? Next);

internal sealed record WideHolder(WideField Field, StackMarker Marker);
