# A stack of child screens

Oahu has no navigation layer. A view model that pushes screens holds their [mounts](architecture.md#other-operations) and publishes their IDs in an ordinary state, and the app's own navigation control draws them. Here a library opens books over itself:

```csharp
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
```

The host builds the library with a scope, and gives it the function that mounts a book. On iOS:

```csharp
OahuContainer container = OahuScreens.CreateContainer<ILibraryViewModel>(scope =>
    new Library(scope, title => OahuScreens.Mount<IBookViewModel>(new Book(title))));
```

On Android, `CreateContainer` takes a `Context` before the factory. The book's contract has a native screen of its own, as any contract has.

In SwiftUI the path drives a `NavigationStack`. The library's own view is the stack's root, outside the path, so the path can be empty:

```swift
struct LibraryViewModelScreen: View {
    let model: LibraryViewModel

    var body: some View {
        NavigationStack(path: Binding(get: { model.path }, set: { model.popTo(Int32($0.count)) })) {
            Button("Open a book") { model.open("Emma") }
                .navigationDestination(for: Int64.self) { OahuMountView(id: $0) }
        }
    }
}
```

- **The view model pushes.** `Open` mounts the book first and then publishes its ID, so the path never names a screen that is not there.
- **The screen reports a pop after it happened.** SwiftUI writes a shorter path when the user goes back, and the setter passes the count that is left to `PopTo`, which can remove several books at once. `PopTo` accepts every shorter path. To refuse would come too late: a screen that must ask first, as for unsaved changes, has to ask before it goes back.
- **A popped mount can close at once.** A mount view that has found its screen goes on drawing it until it leaves, so the exit animation finishes. The books still open when the library's own screen closes are closed by the scope.
- **An ID is not saved.** It names a screen of this process only. A path that is restored later needs a key of the app's own for each entry, in a record beside the ID, and a new mount for each key.

In Compose, Navigation 3's `NavDisplay` can draw the same path. Its back stack may not be empty, so the app puts an entry for the library itself before the path's. The content of each other entry is `OahuMount(id)`, and `onBack` calls `model.popTo(model.path.size - 1)`. A book's `rememberSaveable` state then belongs to its registration: it survives an activity's recreation only if the book stays mounted. For a book that is mounted again, as a restored path's are, use `OahuMount(id, destinationKey)` with the entry's own key, as [Presenting a screen in Compose](architecture.md#presenting-a-screen-in-compose) says.
