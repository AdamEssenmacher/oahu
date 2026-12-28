using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AdamE.Oahu;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace FirstWinUI;

public sealed partial class MainWindow : Window, IObserver<int>
{
    private ICounterViewModel Model { get; }

    public MainWindow()
    {
        var mount = OahuScreens.Mount<ICounterViewModel>(new Counter());
        var lease = OahuScreens.Resolve<ICounterViewModel>(mount.Id)!;
        Model = lease.ViewModel;
        InitializeComponent();

        var runtime = RuntimeFeature.IsDynamicCodeSupported ? "CoreCLR" : "Native AOT";
        Title = $"Oahu Counter ({RuntimeInformation.ProcessArchitecture}, {runtime})";
        AppWindow.Resize(new SizeInt32(460, 390));

        var subscription = Model.Count.Subscribe(this);
        Closed += (_, _) =>
        {
            subscription.Dispose();
            lease.Dispose();
            mount.Dispose();
        };
    }

    void IObserver<int>.OnNext(int value) => Bindings.Update();
    void IObserver<int>.OnCompleted() { }
    void IObserver<int>.OnError(Exception error) => throw error;
}
