using AdamE.Oahu;

namespace Vectors.Wire;

// The records, enums and unions the wire format's vectors declare, as C# declares them for a contract. The vector file
// names each and gives its fields, values or cases in order; tests/conformance/wire-format/README.md says how.

internal sealed record Item(string Name, int Quantity, bool Done, double? Weight);

internal sealed record Empty();

internal sealed record Tagged(Empty Marker, int Value);

internal sealed record Pair(Empty First, Empty Second);

internal sealed record Sampler(
    bool Flag,
    int Small,
    long Big,
    double Ratio,
    string Text,
    DateTimeOffset At,
    TimeSpan Took,
    Priority Level,
    Screen State,
    OahuList<Item?> Items,
    OahuList<int>? Extra,
    Tagged Tag);

internal sealed record Swatch(string Name, OahuColor Fill, OahuColor? Border);

internal sealed record Schedule(DateOnly? Due, TimeOnly Reminder, OahuList<DateOnly> Closed);

internal sealed record Attachment(string Name, OahuBytes Content, OahuBytes? Preview);

// The numbers are not the positions, and are never written.
internal enum Priority
{
    High = 10,
    Low = 5,
    Normal = 7,
}

internal enum Solo
{
    Only,
}

// More values than one byte's worth of index, so that an index of two bytes is written and read.
internal enum Wide
{
    V0, V1, V2, V3, V4, V5, V6, V7, V8, V9, V10, V11, V12, V13, V14, V15, V16, V17, V18, V19, V20, V21, V22, V23,
    V24, V25, V26, V27, V28, V29, V30, V31, V32, V33, V34, V35, V36, V37, V38, V39, V40, V41, V42, V43, V44, V45,
    V46, V47, V48, V49, V50, V51, V52, V53, V54, V55, V56, V57, V58, V59, V60, V61, V62, V63, V64, V65, V66, V67,
    V68, V69, V70, V71, V72, V73, V74, V75, V76, V77, V78, V79, V80, V81, V82, V83, V84, V85, V86, V87, V88, V89,
    V90, V91, V92, V93, V94, V95, V96, V97, V98, V99, V100, V101, V102, V103, V104, V105, V106, V107, V108, V109,
    V110, V111, V112, V113, V114, V115, V116, V117, V118, V119, V120, V121, V122, V123, V124, V125, V126, V127, V128,
}

// A record struct, beside the record classes.
internal readonly record struct Point(int X, int Y);

internal abstract record Screen
{
    public sealed record Loading : Screen;

    public sealed record Failed(string Message) : Screen;

    public sealed record Ready(Point Origin, OahuList<int> Values) : Screen;
}

internal abstract record Wrapper
{
    public sealed record Only(int Value) : Wrapper;
}

internal abstract record Paint
{
    public sealed record None : Paint;

    public sealed record Solid(OahuColor Fill) : Paint;
}

internal abstract record Payload
{
    public sealed record None : Payload;

    public sealed record Raw(OahuBytes Content) : Payload;
}

// A union that is a row: each case takes the key and passes it to the union's record.
internal abstract record Row(string Key) : IOahuKeyed
{
    public sealed record Header(string Key, string Title) : Row(Key);

    public sealed record Line(string Key, string Text) : Row(Key);
}

internal sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;

internal sealed record Tree(string Name, OahuList<Tree> Children);

internal sealed record Link(string Name, Link? Next);

internal sealed record Marked(Empty Marker, Marked? Next);

internal readonly record struct DoublePoint(double X, double Y);

internal sealed record Node(string Name, DoublePoint Origin, OahuList<Node> Children);

internal sealed record Folder(OahuList<Node>? Nodes);

internal abstract record Shape
{
    public sealed record Circle(DoublePoint Center, double Radius) : Shape;

    public sealed record Group(OahuList<Shape> Shapes) : Shape;
}

internal abstract record Steps
{
    public sealed record Stop : Steps;

    public sealed record Step(Steps Next) : Steps;
}

internal sealed record KeyedTree(string Key, OahuList<KeyedTree> Children) : IOahuKeyed;
