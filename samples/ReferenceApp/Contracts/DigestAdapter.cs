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

public sealed class DigestAdapter(DigestSettings settings) : IDigestViewModel
{
    public IOahuEditable<bool> Daily { get; } = OahuEditable.FromProperty(
        settings, nameof(DigestSettings.Daily), () => settings.Daily, value => settings.Daily = value);

    public IOahuState<string> Summary { get; } = OahuState.FromProperty(
        settings, nameof(DigestSettings.Summary), () => settings.Summary);

    public IOahuState<bool> CanSave { get; } = OahuState.FromCanExecute(settings.Save);

    public IOahuKeyedList<DeviceRow> Devices { get; } = OahuKeyedList.FromCollection(
        settings, nameof(DigestSettings.Devices), () => settings.Devices,
        device => new DeviceRow(device.Id, device.Name));

    public void Save() => settings.Save.Execute(null);
}
