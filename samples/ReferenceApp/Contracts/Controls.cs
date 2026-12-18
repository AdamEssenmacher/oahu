using AdamE.Oahu;

namespace ReferenceApp;

public enum Delivery
{
    Daily,
    Weekly
}

[OahuContract]
public interface IControlsViewModel
{
    IOahuEditable<bool> Enabled { get; }
    IOahuEditable<Delivery> Frequency { get; }
    IOahuEditable<double> Volume { get; }
    IOahuEditable<int> Repeats { get; }
    IOahuState<bool> Allowed { get; }
    IOahuState<double> Limit { get; }
    IOahuState<string> Summary { get; }

    void Grant();
    void LowerLimit();
    void Reset();
}

public sealed class Controls : IControlsViewModel
{
    private readonly StateSource<bool> _allowed = new(false);
    private readonly StateSource<double> _limit = new(100);
    private readonly EditableSource<bool> _enabled;
    private readonly EditableSource<Delivery> _frequency = new(Delivery.Daily);
    private readonly EditableSource<double> _volume;
    private readonly EditableSource<int> _repeats = new(1, (_, value) => Math.Clamp(value, 1, 5));

    public Controls()
    {
        _enabled = new(false, (_, proposed) => proposed && _allowed.Current);
        _volume = new(50, (current, proposed) => double.IsFinite(proposed)
            ? Math.Clamp(Math.Round(proposed / 5, MidpointRounding.AwayFromZero) * 5, 0, _limit.Current)
            : current);
        Summary = OahuState.Derive(_enabled, _frequency, _volume, _repeats,
            (enabled, frequency, volume, repeats) => enabled
                ? $"{frequency} · {volume:0}% · {repeats}x"
                : "Alerts off");
    }

    public IOahuEditable<bool> Enabled => _enabled;
    public IOahuEditable<Delivery> Frequency => _frequency;
    public IOahuEditable<double> Volume => _volume;
    public IOahuEditable<int> Repeats => _repeats;
    public IOahuState<bool> Allowed => _allowed;
    public IOahuState<double> Limit => _limit;
    public IOahuState<string> Summary { get; }

    public void Grant() => _allowed.Set(true);

    public void LowerLimit()
    {
        _limit.Set(30);
        _volume.Edit(_volume.Current);
    }

    public void Reset()
    {
        _enabled.Set(false);
        _allowed.Set(false);
        _limit.Set(100);
        _frequency.Set(Delivery.Daily);
        _volume.Set(50);
        _repeats.Set(1);
    }
}
