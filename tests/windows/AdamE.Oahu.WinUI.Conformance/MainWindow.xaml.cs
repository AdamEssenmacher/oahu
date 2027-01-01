using AdamE.Oahu.Generated.Tests;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace AdamE.Oahu.WinUI.Conformance;

public sealed partial class MainWindow : Window
{
    internal CounterView View { get; }

    internal MainWindow(CounterSession model)
    {
        InitializeComponent();
        Title = $"Oahu Counter and history ({App.BuildName})";
        AppWindow.Resize(new SizeInt32(820, 530));
        View = new CounterView(model);
        Root.Children.Add(View);
        Closed += (_, _) => View.Close();
    }

    private void OpenEditor(object sender, RoutedEventArgs args) => new EditingWindow().Activate();

    private void OpenLibrary(object sender, RoutedEventArgs args)
    {
        var library = new LibraryWindow(title => OahuScreens.Mount<IBookViewModel>(new Book(title)));
        library.Activate();
    }

    internal void UnloadView() => Root.Children.Remove(View);
    internal void ReloadView() => Root.Children.Add(View);
}
