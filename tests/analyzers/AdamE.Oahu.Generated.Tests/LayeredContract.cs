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
