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
        AppWindow.Resize(new SizeInt32(820, 470));
        View = new CounterView(model);
        Root.Children.Add(View);
        Closed += (_, _) => View.Close();
    }

    internal void UnloadView() => Root.Children.Remove(View);
    internal void ReloadView() => Root.Children.Add(View);
}
