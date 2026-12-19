using AdamE.Oahu;

namespace ExtensionMemorySpike;

[OahuContract]
public interface IMemoryViewModel
{
    IOahuState<string> Footprint { get; }

    IOahuState<string> Peak { get; }

    IOahuState<string> Available { get; }

    void Done();
}
