using AdamE.Oahu.Blazor.Tests;

namespace AdamE.Oahu.Blazor.Conformance.Components;

/// <summary>
/// A book whose title can change. It is also what its mount owns, and logs when its observer leaves and when it is
/// disposed.
/// </summary>
internal sealed class LoggedBook(string title, List<string> log) : IBookViewModel, IOahuState<string>, IDisposable
{
    private readonly StateSource<string> _title = new(title);

    public IOahuState<string> Title => this;

    public string Current => _title.Current;

    internal void Rename() => _title.Set(Current + ", revised");

    public IDisposable Subscribe(IObserver<string> observer) => new Handle(log, _title.Subscribe(observer));

    public void Dispose() => log.Add("owned disposed");

    private sealed class Handle(List<string> log, IDisposable subscription) : IDisposable
    {
        public void Dispose()
        {
            subscription.Dispose();
            log.Add("component unsubscribed");
        }
    }
}
