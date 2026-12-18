using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;

namespace ReferenceApp;

// A conventional .NET view model. The adapter is its only connection to Oahu.
public sealed class DigestSettings : INotifyPropertyChanged
{
    private bool _daily;
    private bool _saved;
    private bool _workPreset;
    private readonly SaveCommand _save;

    public DigestSettings() => _save = new SaveCommand(this);

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool Daily
    {
        get => _daily;
        set
        {
            if (_daily == value)
                return;

            _daily = value;
            PropertyChanged?.Invoke(this, new(nameof(Daily)));
            _save.Recheck();
        }
    }

    public string Summary => _saved ? "Saved daily digest" : "Saved weekly digest";
    public ICommand Save => _save;

    public ObservableCollection<DigestDevice> Devices { get; private set; } =
        [new("phone", "Personal phone"), new("tablet", "Tablet")];

    public void ApplyPreset()
    {
        Daily = !Daily;
        _workPreset = !_workPreset;
        Devices = _workPreset
            ? [new("computer", "Desktop"), new("phone", "Work phone")]
            : [new("phone", "Personal phone"), new("tablet", "Tablet")];
        PropertyChanged?.Invoke(this, new(nameof(Devices)));
    }

    private sealed class SaveCommand(DigestSettings owner) : ICommand
    {
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => owner._daily != owner._saved;
        public void Recheck() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

        public void Execute(object? parameter)
        {
            if (!CanExecute(parameter))
                return;

            owner.Commit();
            Recheck();
        }
    }

    private void Commit()
    {
        _saved = _daily;
        PropertyChanged?.Invoke(this, new(nameof(Summary)));
    }
}

public sealed class DigestDevice(string id, string name) : INotifyPropertyChanged
{
    public string Id { get; } = id;
    public string Name { get; private set; } = name;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Rename(string name)
    {
        Name = name;
        PropertyChanged?.Invoke(this, new(nameof(Name)));
    }
}
