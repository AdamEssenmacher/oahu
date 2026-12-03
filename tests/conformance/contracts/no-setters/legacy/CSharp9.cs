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

    public sealed record Case(string Name, int Count) : LegacySubsetUnion(Name, Count)
    {
        public Case() : this("", 0) { }
    }
}

public abstract record LegacyFieldlessUnion
{
    protected LegacyFieldlessUnion() { }
    protected LegacyFieldlessUnion(int Count) => this.Count = Count;

    public int Count { get; init; }
    public void Deconstruct(out int Count) => Count = this.Count;

    public sealed record Case : LegacyFieldlessUnion;
}

public abstract record LegacyFieldlessUnionWithDeconstruct
{
    protected LegacyFieldlessUnionWithDeconstruct() { }
    protected LegacyFieldlessUnionWithDeconstruct(int Count) => this.Count = Count;

    public int Count { get; init; }
    public void Deconstruct(out int Count) => Count = this.Count;

    public sealed record Case : LegacyFieldlessUnionWithDeconstruct
    {
        public Case() { }
        public Case(int Caption) { }

        public void Deconstruct(out string Caption) => Caption = "Default";
    }
}

public abstract record LegacyNonPositionalInit(string Name)
{
    protected LegacyNonPositionalInit(string Name, int Count) : this(Name) => this.Count = Count;

    public int Count { get; init; }
    public void Deconstruct(out string Name, out int Count) => (Name, Count) = (this.Name, this.Count);

    public sealed record Case(string Name) : LegacyNonPositionalInit(Name);
}

public abstract record LegacySubsetEnvelope(string Name, LegacyDetail Detail)
{
    protected LegacySubsetEnvelope(string Name) : this(Name, new LegacyDetail()) { }

    public void Deconstruct(out string Name) => Name = this.Name;
}

public abstract record LegacyReorderedUnion(string Name, int Count)
{
    protected LegacyReorderedUnion(int Count, string Name) : this(Name, Count) { }

    public void Deconstruct(out int Count, out string Name) => (Count, Name) = (this.Count, this.Name);
}

public abstract record LegacyReorderedEnvelope(string Name, LegacyDetail Detail)
{
    protected LegacyReorderedEnvelope(LegacyDetail Detail, string Name) : this(Name, Detail) { }
    protected LegacyReorderedEnvelope(string Name) : this(Name, new LegacyDetail()) { }

    public void Deconstruct(out LegacyDetail Detail, out string Name) => (Detail, Name) = (this.Detail, this.Name);
    public void Deconstruct(out string Name) => Name = this.Name;
}

public sealed record LegacyEnvelope(LegacyDetail Detail);

public sealed record LegacyDetail
{
    public int Value { get; set; }
}
