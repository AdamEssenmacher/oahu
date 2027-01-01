using AdamE.Oahu.Generated.Tests;
using Microsoft.UI.Xaml.Controls;

namespace AdamE.Oahu.WinUI.Conformance;

public sealed partial class BookView : UserControl, IObserver<string>, IDisposable
{
    private readonly OahuScreenLease<IBookViewModel> _lease;
    private readonly IDisposable _title;

    internal IBookViewModel Model => _lease.ViewModel;
    internal string Displayed => Heading.Text;

    internal BookView(OahuScreenLease<IBookViewModel> lease)
    {
        _lease = lease;
        try
        {
            InitializeComponent();
            _title = Model.Title.Subscribe(this);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    void IObserver<string>.OnNext(string value) => Bindings.Update();
    void IObserver<string>.OnCompleted() { }
    void IObserver<string>.OnError(Exception error) => throw error;

    public void Dispose()
    {
        _title.Dispose();
        _lease.Dispose();
    }
}
