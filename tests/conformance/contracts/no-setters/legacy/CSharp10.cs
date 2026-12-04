#nullable enable

public record struct LegacyMutable(string Name);

public readonly record struct LegacyReading(int Value);

public struct Ordinary : System.IEquatable<Ordinary>
{
    public int Value { get; set; }
    public void Deconstruct(out int Count) => Count = Value;
    public bool Equals(Ordinary other) => Value == other.Value;
    public override bool Equals(object? other) => other is Ordinary value && Equals(value);
    public override int GetHashCode() => Value;
    public static bool operator ==(Ordinary left, Ordinary right) => left.Equals(right);
    public static bool operator !=(Ordinary left, Ordinary right) => !left.Equals(right);
}

public readonly record struct LegacyMarker;

public readonly struct Opaque : System.IEquatable<Opaque>
{
    private readonly int _value;
    public Opaque(int value) => _value = value;
    public bool Equals(Opaque other) => _value == other._value;
    public override bool Equals(object? other) => other is Opaque value && Equals(value);
    public override int GetHashCode() => _value;
    public override string ToString() => "Opaque";
    public static bool operator ==(Opaque left, Opaque right) => left.Equals(right);
    public static bool operator !=(Opaque left, Opaque right) => !left.Equals(right);
}
