using AdamE.Oahu;
using Microsoft.UI.Xaml;

namespace FirstWinUI;

public partial class App : Application
{
    private MainWindow? _window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        OahuScreens.Initialize();
        _window = new MainWindow();
        _window.Activate();
    }
}
