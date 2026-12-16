using AdamE.Oahu;
using System.Collections.ObjectModel;

namespace ReferenceApp;

// The gallery can change the original model without calling through the form's adapter.
internal sealed partial class Gallery
{
    private readonly DigestSettings _settings = new();
    private readonly StateSource<string> _previousDevices = new("");
    private ObservableCollection<DigestDevice>? _previous;

    public IOahuState<long> DigestId { get; }
    public IOahuState<string> PreviousDevices => _previousDevices;

    public void ApplyPreset()
    {
        _previous = _settings.Devices;
        _settings.ApplyPreset();
        DescribePrevious(_previous);
    }

    public void UpdatePreviousDevices()
    {
        if (_previous is null)
            return;

        UpdateDevices(_previous, "Old phone", "Old watch");
        DescribePrevious(_previous);
    }

    public void UpdateCurrentDevices() => UpdateDevices(_settings.Devices, "New phone", "New watch");

    private void DescribePrevious(IEnumerable<DigestDevice> devices) =>
        _previousDevices.Set(string.Join(", ", devices.Select(device => device.Name)));

    private static void UpdateDevices(ObservableCollection<DigestDevice> devices, string phone, string watch)
    {
        devices.Single(device => device.Id == "phone").Rename(phone);
        if (!devices.Any(device => device.Id == "watch"))
            devices.Add(new("watch", watch));
    }
}
