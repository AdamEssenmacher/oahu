namespace NoSetterCases;

public sealed record Snapshot(string Name)
{
    public int Length => Name.Length;
    public int this[int index] => Name[index];
    public static string Latest { get; set; } = "";
}

public readonly record struct Reading(int Value);

public interface IHasKey
{
    string Key { get; }
}

public sealed record KeyedRow(string Key) : IHasKey;

public abstract record Stroke(string Color)
{
    public abstract int Width { get; }

    public sealed record Line(string Color, int Pixels) : Stroke(Color)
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

public abstract record Section(string Key)
{
    public virtual string Key { get; init; } = Key.Trim();

    public sealed record Heading(string Key) : Section(Key);
}

public sealed record RequiredLabel(string Text)
{
    public required string Text { get; init; } = Text;
}

public sealed record ObsoleteInitLabel(string Text)
{
    public string Text { get; [System.Obsolete("Use the constructor", true)] init; } = Text.Trim();
}

public sealed record ObsoletePropertyLabel([property: System.Obsolete("Use the constructor", true)] string Text);

public record struct MutableReading(int Value);

public sealed record ReferencedPrivateSetter(int Value)
{
    public int Computed { get => Value; private set { } }
}

public abstract record Row(string Key)
{
    public sealed record Card(string Key, string Title) : Row(Key)
    {
        public new string Key { get; init; } = Key;
    }
}

public sealed record InternalSetter(string Name)
{
    public string Name { get; internal set; } = Name;
    public void Rename(string name) => Name = name;
}
