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
    private readonly Dictionary<TextBox, OahuTextBox> _fields = [];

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
        var status = OahuObservations.Attach(() => Status.Text = $"Model · {Model.Title.Current}",
            view => view.Observe(Model.Title));
        Closed += (_, _) =>
        {
            status.Dispose();
            Drafts.ElementPrepared -= PrepareRow;
            Drafts.ElementClearing -= ClearRow;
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
        _fields.Add(box, OahuTextBox.Bind(box, new CountedTitle(this, title)));

    private void Detach(TextBox box)
    {
        if (_fields.Remove(box, out var field)) field.Dispose();
    }

    // Count proposals at the contract boundary, including refusals that produce no notification.
    private sealed class CountedTitle(EditingWindow window, IOahuEditable<string> title) : IOahuEditable<string>
    {
        public string Current => title.Current;
        public IDisposable Subscribe(IObserver<string> observer) => title.Subscribe(observer);

        public void Edit(string value)
        {
            window.Proposals++;
            title.Edit(value);
        }
    }
}
