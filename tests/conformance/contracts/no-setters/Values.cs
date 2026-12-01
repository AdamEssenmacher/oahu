namespace NoSetterCases;

public sealed record Snapshot(string Name)
{
    public int Length => Name.Length;
    public int this[int index] => Name[index];
    public static string Latest { get; set; } = "";
}

public readonly record struct Reading(int Value);

public abstract record Stroke
{
    public abstract int Width { get; }

    public sealed record Line(int Pixels) : Stroke
    {
        public override int Width => Pixels;
    }
}

// This type is in the same input as the contract values, but no marked interface reaches it.
public sealed record Unused(int Value)
{
    public int Value { get; set; } = Value;
}

public sealed record Envelope(Knob Current);

public sealed record Knob(string Name)
{
    public string Name { get; set; } = Name;
}

public abstract record Signal
{
    public int Level { get => 0; set { } }

    public sealed record Pulse : Signal;
}

public abstract record Command
{
    public sealed record Set(int Value) : Command
    {
        public int this[int index] { get => Value + index; set { } }
    }
}

public sealed record Caption(string Text)
{
    public string Upper { get => Text.ToUpperInvariant(); init { } }
}

public sealed record Label(string Text)
{
    public string Text { get; init; } = Text;
}

public record struct MutableReading(int Value);

public sealed record ReferencedPrivateSetter(int Value)
{
    public int Computed { get => Value; private set { } }
}
