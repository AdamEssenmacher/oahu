# A stack of child screens

Oahu has no navigation layer. A view model that pushes screens holds their [mounts](architecture.md#other-operations) and publishes their IDs in an ordinary state, and the app's own navigation control draws them. This page shows that for a stack: the view model, the host's call, the screen in SwiftUI, in Compose and in Blazor, and how a .NET Android app gets Navigation 3.

To see navigation in a running app, the reference app's guides show [a stack in each tab](../samples/ReferenceApp/Guides/tabs.md), [a sheet](../samples/ReferenceApp/Guides/sheets.md) and [a flyout or sidebar](../samples/ReferenceApp/Guides/workspaces.md).

## The view model

Here a library opens books over itself. Each book is a screen of its own contract, and the library's `Path` holds the IDs of the books that are open:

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

## The host

The host builds the library with a scope, and gives it the function that mounts a book. On iOS:

```csharp
OahuContainer container = OahuScreens.CreateContainer<ILibraryViewModel>(scope =>
    new Library(scope, title => OahuScreens.Mount<IBookViewModel>(new Book(title))));
```

On Android, `CreateContainer` takes a `Context` before the factory. The book's contract has a native screen of its own, as any contract has.

Blazor has no container, so the library is a mount too. The app's root component makes it and disposes it:

```razor
@implements IDisposable

<OahuMountView TContract="ILibraryViewModel" Id="_library.Id" Context="library">
    <LibraryView Model="library" />
</OahuMountView>

@code {
    private readonly OahuMount _library = OahuScreens.Mount<ILibraryViewModel>(scope =>
        new Library(scope, title => OahuScreens.Mount<IBookViewModel>(new Book(title))));

    public void Dispose() => _library.Dispose();
}
```

## The screen in SwiftUI

The path drives a `NavigationStack`. The library's own view is the stack's root, outside the path, so the path can be empty:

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

## The screen in Compose

Navigation 3's `NavDisplay` can draw the same path. Its back stack may not be empty, so the app puts an entry for the library itself before the path's. The content of each other entry is `OahuMount(id)`, and `onBack` calls `model.popTo(model.path.size - 1)`. A book's `rememberSaveable` state then belongs to its registration: it survives an activity's recreation only if the book stays mounted. For a book that is mounted again, as a restored path's are, use `OahuMount(id, destinationKey)` with the entry's own key, as [Presenting a screen in Compose](architecture.md#presenting-a-screen-in-compose) says. [Getting Navigation 3 in a .NET Android app](#getting-navigation-3-in-a-net-android-app) says which libraries the app references.

## The screen in Blazor

A component observes the path and puts a mount view for each ID on the page. The content of the mount view is the app's own component for a book, which takes the book as a parameter. The mount view observes nothing. So `BookView` must derive from `OahuComponent` and observe the book's title, as this component observes the path. A title read in markup directly inside the mount view would go on showing the old value after a change:

```razor
@inherits OahuComponent

<button @onclick="@(() => Model.Open("Emma"))">Open a book</button>
<button @onclick="() => Model.PopTo(Model.Path.Current.Count - 1)">Go back</button>
@foreach (var id in Model.Path.Current)
{
    <OahuMountView TContract="IBookViewModel" Id="id" Context="book">
        <BookView Model="book" />
    </OahuMountView>
}

@code {
    [Parameter, EditorRequired] public required ILibraryViewModel Model { get; set; }

    protected override void OnInitialized() => Observe(Model.Path);
}
```

This page draws every open book. To draw only the top one, use one mount view with the last ID: when the ID changes, the mount view makes new components for the new book. Where a book can be removed from the middle of the path, set `@key="id"` on the mount view, so that the books after it keep their components.

A path can mix contracts. Put one mount view for each contract on the same ID, and the one whose contract it is shows it. The key then goes on an element around them, because Blazor refuses siblings with the same key:

```razor
@foreach (var id in Model.Path.Current)
{
    <div @key="id">
        <OahuMountView TContract="IBookViewModel" Id="id" Context="book">
            <BookView Model="book" />
        </OahuMountView>
        <OahuMountView TContract="IAuthorViewModel" Id="id" Context="author">
            <AuthorView Model="author" />
        </OahuMountView>
    </div>
}
```

The browser's own back button is not connected to the path: Oahu has no part in the page's address.

## How the stack behaves

- **The view model pushes.** `Open` mounts the book first and then publishes its ID, so the path never names a screen that is not there.
- **In SwiftUI, the screen reports a pop after it happened.** SwiftUI writes a shorter path when the user goes back, and the binding's setter passes the count that is left to `PopTo`, which can remove several books at once. `PopTo` accepts every shorter path. To refuse would come too late: a SwiftUI screen that must ask first, as for unsaved changes, has to ask before it goes back.
- **In Compose, `onBack` can ask first.** Navigation 3 does not change the back stack itself: it calls `onBack` when the user goes back, and here the path gets shorter only when `onBack` calls `popTo`. So a screen that must ask first can ask in `onBack`, and call `popTo` once the user agrees.
- **A popped mount can close at once.** A mount view that has found its screen goes on drawing it until it leaves, so the exit animation finishes. In Blazor, what the popped mount owns, such as the book's scope, is disposed only after the book's components have left. The books still open when the library's own screen closes are closed by the scope.
- **An ID is not saved.** It names a screen of this process only, and in Blazor of this page load. A path that is restored later needs a key of the app's own for each entry, in a record beside the ID, and a new mount for each key.

## Getting Navigation 3 in a .NET Android app

Navigation 3 has no Xamarin.AndroidX package, so no NuGet reference brings it. The app takes its two AARs from Google's Maven repository instead: its Gradle module compiles against them, and the .NET app packages them, as it does every library of the module's.

1. In the Gradle module's `build.gradle.kts`, the two libraries:

    ```kotlin
    dependencies {
        implementation("androidx.navigation3:navigation3-ui-android:1.2.2")
        implementation("androidx.navigation3:navigation3-runtime-android:1.2.2")
    }
    ```

2. In the app's project file, the same two, without a binding:

    ```xml
    <AndroidMavenLibrary Include="androidx.navigation3:navigation3-ui-android" Version="1.2.2" Repository="Google" Bind="false" />
    <AndroidMavenLibrary Include="androidx.navigation3:navigation3-runtime-android" Version="1.2.2" Repository="Google" Bind="false" />
    ```

3. In the app's project file, a package reference of its own to `Xamarin.AndroidX.Activity.Compose` and to `Xamarin.AndroidX.NavigationEvent.Compose.Android`. Navigation 3 needs both libraries, and `AdamE.Oahu.Android` brings neither. The SDK's Java dependency check counts only the project's own references, so a package that reaches the app through another, as NavigationEvent Compose does through Activity Compose, is still `XA4241` until the app references it itself.

- **Name the `-android` artifacts.** `navigation3-ui` and `navigation3-runtime` are the Kotlin Multiplatform root artifacts, which hold no Android classes, and the dependency check refuses them.
- **Say `Repository="Google"`.** Without it the SDK looks for the library in Maven Central, where no AndroidX library is, and the download fails with `XA4236`.
- **Take a version whose libraries the app has.** Each artifact's POM, such as [`navigation3-ui-android-1.2.2.pom`](https://dl.google.com/android/maven2/androidx/navigation3/navigation3-ui-android/1.2.2/navigation3-ui-android-1.2.2.pom), names the lowest version of each library it accepts, and the check fails with `XA4242` when a package of the app's carries an older one. Navigation 3 1.2.2 asks for Compose runtime 1.11.2, Lifecycle 2.10, SavedState 1.4, NavigationEvent 1.1.1 and Activity Compose 1.12. The packages `AdamE.Oahu.Android` references carry Compose 1.11.3, Lifecycle 2.11 and SavedState 1.5, and `Xamarin.AndroidX.NavigationEvent.Compose.Android` 1.1.2.1 and `Xamarin.AndroidX.Activity.Compose` 1.13.0.1 cover the other two.
