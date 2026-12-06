using AdamE.Oahu;

namespace Vectors.Lists;

// Keyed lists of a record and of a union, and a union with a case that has no fields.
[OahuContract]
public interface IBoardViewModel
{
    IOahuKeyedList<TaskRow> Tasks { get; }
    IOahuKeyedList<BoardRow> Board { get; }
    IOahuState<Shape> Selection { get; }
}

public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;

public abstract record BoardRow(string Key) : IOahuKeyed
{
    public sealed record Header(string Key, string Title) : BoardRow(Key);
    public sealed record Card(string Key, string Text) : BoardRow(Key);
}

public abstract record Shape
{
    public sealed record Circle(double Radius) : Shape;
    public sealed record Square(double Side) : Shape;
    public sealed record Nothing : Shape;
}
