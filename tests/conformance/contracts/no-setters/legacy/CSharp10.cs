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
