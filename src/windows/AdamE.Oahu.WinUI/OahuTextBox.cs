using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdamE.Oahu;

/// <summary>One WinUI text box's attachment to a string editable.</summary>
/// <remarks>
/// The editable settles each proposal synchronously. A correction writes back the settled text
/// without another proposal and restores the selection, clamped to the new text. The input method
/// owns the control during composition. At commit, a different current model value takes precedence.
/// </remarks>
public sealed class OahuTextBox : IDisposable
{
    private static readonly ConditionalWeakTable<TextBox, OahuTextBox> s_bindings = new();
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly TextBox _box;
    private readonly IOahuEditable<string> _source;
    private IDisposable? _subscription;
    private string? _compositionBase;
    private bool _writing;
    private bool _disposed;
    private int _start;
    private int _length;

    private OahuTextBox(TextBox box, IOahuEditable<string> source)
    {
        _box = box;
        _source = source;
    }

    /// <summary>Show the current value and submit edits on the control's UI thread.</summary>
    /// <remarks>
    /// Leave Text unbound in XAML. Dispose the attachment before reusing the control for another
    /// source, including when an items repeater clears an element.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The text box already has an Oahu attachment.</exception>
    public static OahuTextBox Bind(TextBox box, IOahuEditable<string> source)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(source);
        var binding = new OahuTextBox(box, source);
        if (!s_bindings.TryAdd(box, binding))
            throw new InvalidOperationException("Dispose the current text attachment before binding again.");

        try
        {
            binding._subscription = source.Subscribe(new Observer(binding));
            box.Select(box.Text.Length, 0);
            binding.RememberSelection();
            box.SelectionChanged += binding.Selected;
            box.TextChanging += binding.Changing;
            box.TextCompositionStarted += binding.Started;
            box.TextCompositionEnded += binding.Ended;
            return binding;
        }
        catch
        {
            binding.Dispose();
            throw;
        }
    }

    /// <summary>True while the input method owns uncommitted text.</summary>
    public bool IsComposing => _compositionBase != null;

    /// <summary>Raised at composition start and after the committed text has settled.</summary>
    public event EventHandler? CompositionChanged;

    private void RememberSelection() => (_start, _length) = (_box.SelectionStart, _box.SelectionLength);

    private void Selected(object sender, RoutedEventArgs args)
    {
        if (!_writing && !IsComposing && _box.Text == _source.Current) RememberSelection();
    }

    private void Changing(TextBox sender, TextBoxTextChangingEventArgs args)
    {
        if (args.IsContentChanging && !_writing && !IsComposing) Submit();
    }

    private void Started(TextBox sender, TextCompositionStartedEventArgs args)
    {
        RememberSelection();
        _compositionBase = _source.Current;
        CompositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Ended(TextBox sender, TextCompositionEndedEventArgs args)
    {
        if (_compositionBase is not { } before) return;
        _compositionBase = null;
        if (before == _source.Current) Submit();
        else Show(_source.Current);
        CompositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Submit()
    {
        var before = _source.Current;
        if (_box.Text == before) return;
        _source.Edit(_box.Text);
        if (_disposed) return;
        var settled = _source.Current;
        // Refusal can leave Current unchanged and send no notification. Keep the replaced selection.
        if (settled != before) RememberSelection();
        Show(settled);
    }

    private void Show(string value)
    {
        if (_box.Text == value) return;
        _writing = true;
        try
        {
            _box.Text = value;
            if (_disposed) return;
            int start = Math.Min(_start, value.Length);
            _box.Select(start, Math.Min(_length, value.Length - start));
            RememberSelection();
        }
        finally { _writing = false; }
    }

    private sealed class Observer(OahuTextBox binding) : IObserver<string>
    {
        public void OnNext(string value)
        {
            if (binding.IsComposing || binding._disposed) return;
            binding.RememberSelection();
            binding.Show(binding._source.Current);
        }

        public void OnError(Exception error) => throw error;
        public void OnCompleted() { }
    }

    /// <summary>Detach the control and subscription on the UI thread without committing pending input.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        if (_thread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Detach the text box on its UI thread.");
        _disposed = true;
        _compositionBase = null;
        CompositionChanged = null;
        _box.SelectionChanged -= Selected;
        _box.TextChanging -= Changing;
        _box.TextCompositionStarted -= Started;
        _box.TextCompositionEnded -= Ended;
        s_bindings.Remove(_box);
        _subscription?.Dispose();
        _subscription = null;
    }
}
