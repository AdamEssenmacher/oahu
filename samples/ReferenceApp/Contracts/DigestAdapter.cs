using AdamE.Oahu;

namespace ReferenceApp;

public sealed record DeviceRow(string Key, string Name) : IOahuKeyed;

[OahuContract]
public interface IDigestViewModel
{
    IOahuEditable<bool> Daily { get; }
    IOahuState<string> Summary { get; }
    IOahuState<bool> CanSave { get; }
    IOahuKeyedList<DeviceRow> Devices { get; }
    void Save();
}
