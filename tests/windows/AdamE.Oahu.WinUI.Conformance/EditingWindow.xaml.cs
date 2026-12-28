using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ReferenceApp;
using Windows.Graphics;

namespace AdamE.Oahu.WinUI.Conformance;

public sealed record Draft(string Key, IEditingViewModel Model);

public sealed partial class EditingWindow : Window
{
    internal IEditingViewModel Model { get; } = new Editing();
    internal ObservableCollection<Draft> Rows { get; } = [];
    internal TextBox Editor => TitleBox;
    internal int Proposals { get; private set; }
    internal ItemsRepeater List => Drafts;
    internal ScrollViewer Scroller => Scroll;
    private readonly Dictionary<TextBox, Field> _fields = [];

    internal EditingWindow()
    {
        for (int i = 1; i <= 60; i++)
        {
            var row = new Editing();
            row.Title.Edit($"Chapter {i}");
            Rows.Add(new Draft($"Draft {i}", row));
        }
        InitializeComponent();
        Title = $"Oahu Text editing ({App.BuildName})";
        AppWindow.Resize(new SizeInt32(600, 560));
        Attach(TitleBox, Model.Title);
        Closed += (_, _) =>
        {
            Drafts.ElementPrepared -= PrepareRow;
            foreach (var box in _fields.Keys.ToArray()) Detach(box);
        };
    }

    internal void SelectPolicy(EditPolicy policy) => Policy.SelectedIndex = (int)policy;

    private void ChangePolicy(object sender, SelectionChangedEventArgs args)
    {
        int index = ((ComboBox)sender).SelectedIndex;
        if (index < 0) return;
        Model.Policy.Edit((EditPolicy)index);
        foreach (var row in Rows) row.Model.Policy.Edit((EditPolicy)index);
    }

    private void MoveFirst(object sender, RoutedEventArgs args) => MoveToEnd(Rows[0]);

    internal void MoveToEnd(Draft draft)
    {
        // A Move notification left the old editor at this index in the WinUI test.
        // Remove and add the same draft so the repeater clears the old attachment.
        if (Rows.Remove(draft)) Rows.Add(draft);
    }

    internal static TextBox Box(UIElement element) => (TextBox)((FrameworkElement)element).FindName("DraftTitle");

    private void PrepareRow(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args) =>
        Attach(Box(args.Element), Rows[args.Index].Model.Title);

    private void ClearRow(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args) =>
        Detach(Box(args.Element));

    private void Attach(TextBox box, IOahuEditable<string> title) =>
        _fields.Add(box, new Field(this, box, title));

    private void Detach(TextBox box)
    {
        if (_fields.Remove(box, out var field)) field.Dispose();
    }

    // One attachment per realized TextBox. Its source stays with the draft even if the list moves it.
    private sealed class Field : IObserver<string>, IDisposable
    {
        private readonly EditingWindow _window;
        private readonly TextBox _box;
        private readonly IOahuEditable<string> _title;
        private readonly IDisposable _subscription;
        private string? _compositionBase;
        private bool _writing;
        private int _start;
        private int _length;

        internal Field(EditingWindow window, TextBox box, IOahuEditable<string> title)
        {
            _window = window;
            _box = box;
            _title = title;
            _subscription = title.Subscribe(this);
            box.Select(box.Text.Length, 0);
            RememberSelection();
            box.SelectionChanged += Selected;
            box.TextChanging += Changing;
            box.TextCompositionStarted += Started;
            box.TextCompositionEnded += Ended;
        }

        public void Dispose()
        {
            _subscription.Dispose();
            _box.SelectionChanged -= Selected;
            _box.TextChanging -= Changing;
            _box.TextCompositionStarted -= Started;
            _box.TextCompositionEnded -= Ended;
        }

        private void Selected(object sender, RoutedEventArgs args)
        {
            if (!_writing && _compositionBase == null && _box.Text == _title.Current)
                RememberSelection();
        }

        private void RememberSelection() => (_start, _length) = (_box.SelectionStart, _box.SelectionLength);

        private void Changing(TextBox sender, TextBoxTextChangingEventArgs args)
        {
            if (args.IsContentChanging && !_writing && _compositionBase == null)
                Submit();
        }

        private void Started(TextBox sender, TextCompositionStartedEventArgs args)
        {
            RememberSelection();
            _compositionBase = _title.Current;
        }

        private void Ended(TextBox sender, TextCompositionEndedEventArgs args)
        {
            var before = _compositionBase;
            _compositionBase = null;
            // Preserve an external replacement that arrived while the IME owned the text.
            if (before == _title.Current) Submit();
            else Show(_title.Current);
        }

        private void Submit()
        {
            var before = _title.Current;
            if (_box.Text == before) return;
            _window.Proposals++;
            _title.Edit(_box.Text);
            var settled = _title.Current;
            // A refusal sends no notification. Restore the selection that the input replaced.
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
                int start = Math.Min(_start, value.Length);
                _box.Select(start, Math.Min(_length, value.Length - start));
                RememberSelection();
            }
            finally { _writing = false; }
        }

        public void OnNext(string value)
        {
            if (_box == _window.TitleBox) _window.Status.Text = $"Model · {value}";
            if (_compositionBase == null)
            {
                RememberSelection();
                Show(_title.Current);
            }
        }

        public void OnError(Exception error) => throw error;
        public void OnCompleted() { }
    }
}
