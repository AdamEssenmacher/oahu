namespace AdamE.Oahu.TerminalGui.Tests;

// A stack of child screens, as docs/child-screens.md builds one: a library that mounts a book for each title it opens.

[OahuContract]
public interface IBookViewModel
{
    IOahuState<string> Title { get; }
}

public sealed class Book(string title) : IBookViewModel
{
    public IOahuState<string> Title { get; } = new StateSource<string>(title);
}

[OahuContract]
public interface ILibraryViewModel
{
    IOahuState<OahuList<long>> Path { get; }

    void Open(string title);
    void PopTo(int count);
}

public sealed class Library(OahuScope scope, Func<string, OahuMount> mountBook) : ILibraryViewModel
{
    private readonly StateSource<OahuList<long>> _path = new([]);
    private readonly List<OahuMount> _books = [];

    public IOahuState<OahuList<long>> Path => _path;

    public void Open(string title)
    {
        _books.Add(scope.Add(mountBook(title)));
        Publish();
    }

    public void PopTo(int count)
    {
        if (count < 0 || count >= _books.Count)
            return;

        var popped = _books[count..];
        _books.RemoveRange(count, popped.Count);
        Publish();
        for (var index = popped.Count - 1; index >= 0; index--)
            popped[index].Dispose();
    }

    private void Publish() => _path.Set(_books.Select(book => book.Id).ToOahuList());
}

internal sealed class Cleanup(Action close) : IDisposable
{
    public void Dispose() => close();
}
