#nullable enable

public sealed record LegacyItem(string Name)
{
    public void Deconstruct(out int Length) => Length = Name.Length;
}

public sealed record LegacyEnvelope(LegacyDetail Detail);

public sealed record LegacyDetail
{
    public int Value { get; set; }
}
