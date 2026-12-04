using AdamE.Oahu;

namespace Vectors.Order;

// Each record, union and enum is listed where it is first reached: streams, then members, each type before the types
// its fields reach. A type that reaches itself, or one before it, is listed once. The streams come first even though
// the method is declared before them, so moving a method across a stream leaves the signature as it is.
[OahuContract]
public interface ITreeViewModel
{
    void Pick(Choice choice);
    IOahuState<Tree> Tree { get; }
    IOahuState<Leaf> Leaf { get; }
}

public sealed record Tree(Node Root, Leaf First);

public sealed record Node(string Name, OahuList<Node> Children, Leaf? Leaf);

public sealed record Leaf(Colour Colour, Tree? Back);

public enum Colour
{
    Red,
    Green,
}

public abstract record Choice
{
    public sealed record ByName(string Name) : Choice;
    public sealed record ByLeaf(Leaf Leaf, Extra Extra) : Choice;
}

public sealed record Extra(int Weight);
