#nullable enable

public sealed record LegacyItem(string Name)
{
    public void Deconstruct(out int Length) => Length = Name.Length;
}

public abstract record LegacyUnion(string Name)
{
    protected LegacyUnion(int Count) : this(Count.ToString()) { }

    public int Count => Name.Length;
    public void Deconstruct(out int Count) => Count = this.Count;

    public sealed record Case(string Name) : LegacyUnion(Name);
}

public abstract record LegacyMarkedUnion(string Name)
{
    protected LegacyMarkedUnion(int Count) : this(Count.ToString()) { }

    [System.Runtime.CompilerServices.CompilerGenerated]
    public void Deconstruct(out int Count) => Count = Name.Length;
}

public abstract record LegacySubsetUnion(string Name, int Count)
{
    protected LegacySubsetUnion(string Name) : this(Name, 0) { }

    public void Deconstruct(out string Name) => Name = this.Name;
}

public abstract record LegacySubsetEnvelope(string Name, LegacyDetail Detail)
{
    protected LegacySubsetEnvelope(string Name) : this(Name, new LegacyDetail()) { }

    public void Deconstruct(out string Name) => Name = this.Name;
}

public sealed record LegacyEnvelope(LegacyDetail Detail);

public sealed record LegacyDetail
{
    public int Value { get; set; }
}
