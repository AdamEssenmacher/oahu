namespace AdamE.Oahu.Testing.Previews;

/// <summary>A second contract, with a state only, for the tests' own fixtures.</summary>
[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }
}
