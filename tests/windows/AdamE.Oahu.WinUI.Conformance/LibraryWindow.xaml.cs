using AdamE.Oahu.Generated.Tests;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace AdamE.Oahu.WinUI.Conformance;

public sealed partial class LibraryWindow : Window, IObserver<OahuList<long>>
{
    private readonly OahuMount _root;
    private readonly OahuScreenLease<ILibraryViewModel> _library;
    private readonly IDisposable _path;

    internal ILibraryViewModel Model => _library.ViewModel;
    internal BookView? ShownBook => Page.Content as BookView;
    internal Button BackControl => BackButton;
    internal bool HasBooks => !Model.Path.Current.IsEmpty;
    internal string Depth => $"Open books · {Model.Path.Current.Count}";

    internal LibraryWindow(Func<string, OahuMount> mountBook)
    {
        InitializeComponent();
        Title = $"Oahu Library ({App.BuildName})";
        AppWindow.Resize(new SizeInt32(540, 420));
        _root = OahuScreens.Mount<ILibraryViewModel>(scope => new Library(scope, mountBook));
        _library = OahuScreens.Resolve<ILibraryViewModel>(_root.Id)!;
        _path = Model.Path.Subscribe(this);
        Closed += (_, _) =>
        {
            _path.Dispose();
            ShownBook?.Dispose();
            _library.Dispose();
            _root.Dispose();
        };
    }

    private void OpenBook(object sender, RoutedEventArgs args) => Model.Open((string)((Button)sender).Content);
    private void Back(object sender, RoutedEventArgs args) => Model.PopTo(Model.Path.Current.Count - 1);
    private void ReturnToLibrary(object sender, RoutedEventArgs args) => Model.PopTo(0);

    void IObserver<OahuList<long>>.OnNext(OahuList<long> path)
    {
        var outgoing = ShownBook;
        // The app chooses the control for a contract. The stack owns the IDs, including covered books.
        if (path.IsEmpty)
            Page.Content = "Choose a book to open it.";
        else if (OahuScreens.Resolve<IBookViewModel>(path[^1]) is { } lease)
            Page.Content = new BookView(lease);
        else
            Page.Content = "This book is no longer open.";
        outgoing?.Dispose();
        Bindings.Update();
    }

    void IObserver<OahuList<long>>.OnCompleted() { }
    void IObserver<OahuList<long>>.OnError(Exception error) => throw error;
}
