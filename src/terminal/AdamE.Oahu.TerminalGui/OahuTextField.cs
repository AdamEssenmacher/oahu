using System.Globalization;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.TerminalGui;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace AdamE.Oahu;

/// <summary>One Terminal.Gui text field's attachment to a string editable.</summary>
/// <remarks>
/// <para>
/// The field proposes each change with <c>Edit</c> before it takes it, and shows what the editable settled on:
/// the proposal, another text such as a trimmed one, or the text it had when the edit is refused. No second edit
/// is proposed for the correction. A change the view model makes later replaces the field's text. After a
/// correction or a replacement the insertion point stays where it was, clamped to the new text.
/// </para>
/// <para>
/// An exception from <c>Edit</c> is reported as a failure to the host running on the thread, and the field shows
/// the editable's current value. Outside <see cref="OahuScreens.Run"/> it reaches the code that changed the field.
/// </para>
/// <para>
/// A terminal delivers composed text only when the input method commits it, so the field never holds a
/// composition.
/// </para>
/// </remarks>
public sealed class OahuTextField : IDisposable
{
    private static readonly ConditionalWeakTable<TextField, OahuTextField> s_bindings = new();
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly TextField _field;
    private readonly IOahuEditable<string> _source;
    private IDisposable? _subscription;
    private int _pointBeforeKey;
    private int? _pointAfterChange;
    private bool _writing;
    private bool _disposed;

    private OahuTextField(TextField field, IOahuEditable<string> source)
    {
        _field = field;
        _source = source;
    }

    /// <summary>Shows the current value and proposes the field's changes as edits, on the UI thread.</summary>
    /// <param name="field">The text field. Leave its text to the attachment.</param>
    /// <param name="source">The editable the field shows and edits.</param>
    /// <returns>The attachment. Dispose it before reusing the field for another source.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The text field already has an Oahu attachment.</exception>
    public static OahuTextField Bind(TextField field, IOahuEditable<string> source)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(source);
        var binding = new OahuTextField(field, source);
        if (!s_bindings.TryAdd(field, binding))
            throw new InvalidOperationException("Dispose the current text attachment before binding again.");

        try
        {
            // The replay shows the current value before the field proposes anything.
            binding._subscription = source.Subscribe(new Observer(binding));
            field.InsertionPoint = Elements(field.Text);
            field.KeyDown += binding.KeyDown;
            field.TextChanging += binding.Changing;
            field.ValueChanged += binding.Changed;
            return binding;
        }
        catch
        {
            binding.Dispose();
            throw;
        }
    }

    // The field moves its insertion point for a change before it asks whether the change stands. This is where the
    // point was, to put it back when the editable keeps the text as it is.
    private void KeyDown(object? sender, Key key)
    {
        if (!_disposed)
            _pointBeforeKey = _field.InsertionPoint;
    }

    private void Changing(object? sender, ResultEventArgs<string> args)
    {
        if (_writing || _disposed || args.Handled)
            return;

        var proposed = args.Result ?? "";
        var before = _source.Current;
        if (proposed == before)
            return;

        try
        {
            _source.Edit(proposed);
        }
        catch (Exception failure) when (TerminalGuiThreadHost.Active is { } host)
        {
            host.ReportCleanupFailure(new OahuFailure(failure, null, null));
        }

        if (_disposed)
            return;

        // Refusal can leave Current unchanged and send no notification, so read what the edit settled on.
        var settled = _source.Current;
        if (settled == proposed)
            return;

        // A refusal, or a correction that comes to the same text, leaves the insertion point where it was before the
        // key. After any other correction it stays where the field put it for the proposal.
        _pointAfterChange = settled == _field.Text ? _pointBeforeKey : _field.InsertionPoint;
        args.Result = settled;
    }

    private void Changed(object? sender, ValueChangedEventArgs<string?> args)
    {
        if (_pointAfterChange is not { } point)
            return;
        _pointAfterChange = null;
        if (!_disposed)
            _field.InsertionPoint = Math.Min(point, Elements(_field.Text));
    }

    private void Show(string value)
    {
        if (_field.Text == value)
            return;

        var point = _field.InsertionPoint;
        _writing = true;
        try
        {
            _field.Text = value;
        }
        finally
        {
            _writing = false;
        }

        if (!_disposed)
            _field.InsertionPoint = Math.Min(point, Elements(value));
    }

    // The insertion point counts text elements, not chars.
    private static int Elements(string text) => new StringInfo(text).LengthInTextElements;

    /// <summary>Detaches the field and the subscription on the UI thread. The field keeps its text.</summary>
    /// <exception cref="InvalidOperationException">The call is not on the thread that bound the field.</exception>
    public void Dispose()
    {
        if (_disposed)
            return;
        if (_thread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Detach the text field on its UI thread.");
        _disposed = true;
        _pointAfterChange = null;
        _field.KeyDown -= KeyDown;
        _field.TextChanging -= Changing;
        _field.ValueChanged -= Changed;
        s_bindings.Remove(_field);
        var subscription = _subscription;
        _subscription = null;
        subscription?.Dispose();
    }

    private sealed class Observer(OahuTextField binding) : IObserver<string>
    {
        public void OnNext(string value)
        {
            if (!binding._disposed)
                binding.Show(binding._source.Current);
        }

        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }
}
