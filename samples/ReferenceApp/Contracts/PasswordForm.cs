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
public sealed class PasswordForm : IPasswordFormViewModel
{
    private readonly EditableSource<string> _password = new("");
    private readonly EditableSource<string> _confirmation = new("");

    public PasswordForm()
    {
        CanSubmit = OahuState.Derive(_password, _confirmation,
            (first, second) => first.Length > 0 && first == second);
        IsEmpty = OahuState.Derive(_password, _confirmation,
            (first, second) => first.Length == 0 && second.Length == 0);
    }

    public IOahuEditable<string> Password => _password;
    public IOahuEditable<string> Confirmation => _confirmation;
    public IOahuState<bool> CanSubmit { get; }
    public IOahuState<bool> IsEmpty { get; }

    public void Submit()
    {
        if (CanSubmit.Current)
            Reset();
    }

    public void Reset()
    {
        _password.Set("");
        _confirmation.Set("");
    }
}
