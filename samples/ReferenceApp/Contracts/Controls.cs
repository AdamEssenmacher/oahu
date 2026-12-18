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
