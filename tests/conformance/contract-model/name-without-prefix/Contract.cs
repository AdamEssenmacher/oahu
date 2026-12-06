using AdamE.Oahu;

namespace Vectors.Names;

// A contract whose name has no I prefix keeps its name. One with an I before an upper-case letter loses the I: see
// the download vector.
[OahuContract]
internal interface Index
{
    IOahuState<int> Page { get; }
}
