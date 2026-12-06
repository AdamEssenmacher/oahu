using AdamE.Oahu;

namespace Vectors.Depth;

// A field's type, and every type that one reaches, is listed before the type of the next field: Left and Inner come
// before Right, and Near and Deep before Last, though Right and Last are nearer the contract.
[OahuContract]
public interface IPairViewModel
{
    IOahuState<Pair> Pair { get; }

    void Choose(Pick pick);
}

public sealed record Pair(Left Left, Right Right);

public sealed record Left(Inner Inner);

public sealed record Inner(int Depth);

public sealed record Right(Inner Inner, Far Far);

public sealed record Far(bool Flag);

public abstract record Pick
{
    public sealed record First(Near Near) : Pick;

    public sealed record Second(Last Last) : Pick;
}

public sealed record Near(Deep Deep);

public sealed record Deep(int Depth);

public sealed record Last(int Depth);
