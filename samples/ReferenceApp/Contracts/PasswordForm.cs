using AdamE.Oahu;

namespace ReferenceApp;

[OahuContract]
public interface IPasswordFormViewModel
{
    IOahuEditable<string> Password { get; }
    IOahuEditable<string> Confirmation { get; }
    IOahuState<bool> CanSubmit { get; }
    IOahuState<bool> IsEmpty { get; }

    void Submit();
    void Reset();
}

// A local validation example using synthetic input. No account is created.
