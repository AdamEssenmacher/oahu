using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ReferenceApp;
using Windows.Graphics;

namespace AdamE.Oahu.WinUI.Conformance;

public sealed partial class MainWindow : Window
{
    internal ICounterViewModel Model { get; }
    internal int Deliveries { get; private set; }
    internal string Displayed => CountText.Text;
    internal Button IncrementControl => IncrementButton;
    internal event Action? Incremented;

    internal MainWindow(ICounterViewModel model)
    {
        Model = model;
        InitializeComponent();
        Title = $"Oahu Counter ({App.BuildName})";
        AppWindow.Resize(new SizeInt32(440, 360));
        var subscription = model.Count.Subscribe(new CountObserver(this));
        Closed += (_, _) => subscription.Dispose();
    }

    private void IncrementClicked(object sender, RoutedEventArgs args)
    {
        Model.Increment();
        Incremented?.Invoke();
    }

    private void ResetClicked(object sender, RoutedEventArgs args) => Model.Reset();

    private sealed class CountObserver(MainWindow window) : IObserver<int>
    {
        public void OnNext(int value)
        {
            window.Deliveries++;
            window.CountText.Text = value.ToString(CultureInfo.InvariantCulture);
        }

        public void OnError(Exception error) => throw error;
        public void OnCompleted() { }
    }
}
