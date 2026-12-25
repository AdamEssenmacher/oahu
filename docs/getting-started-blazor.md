# Show a C# counter in Blazor

The iOS and Android guides connect a C# counter to SwiftUI and to Compose. This walkthrough shows the same counter in a browser, and then a shopping list with a text field, a keyed list and an event. A Razor component is C#, so it reads the view model through its contract: there is no generated model to write a screen against.

Use .NET SDK 11.0.101 or later. No .NET workload is needed. In Visual Studio, use version 18.11 or later, the oldest that the 11.0.101 SDK accepts. Its editor runs Oahu's analyzer and generator, as inferred from .NET SDK bands, which pair MSBuild 18.N with Roslyn 5.N.

The host runs in a standalone Blazor WebAssembly app on the single-threaded runtime, and nowhere else. [What is left out](#what-is-left-out) lists the rest.

## Pack the host

`AdamE.Oahu.Blazor` is not on NuGet.org, and it is not among the packages of the first previews. The [roadmap](roadmap.md#browser) says when it follows. Until then, pack it from a checkout. Set `FEED` to the absolute path of an empty folder and run these commands from the repository root. The first one leaves any symbolic link on the way there, because a checkout reached through one packs the host without its dependency on the core.

```sh
cd -P .
dotnet pack src/core/AdamE.Oahu -c Release -o "$FEED"
dotnet pack src/blazor/AdamE.Oahu.Blazor -c Release -o "$FEED"
```

## Create the project

Start in an empty directory outside the checkout. Put the `NuGet.config` of [Follow a setup guide before publication](release.md#follow-a-setup-guide-before-publication) in it, with your folder's path, and set `NUGET_PACKAGES` as that section says. Then create the app and reference the host.

```sh
dotnet new blazorwasm --empty -n ReferenceApp
cd ReferenceApp
dotnet add package AdamE.Oahu.Blazor --version 0.0.0-local
```

The host's package brings the core, `AdamE.Oahu`, with its analyzer and the generator of the exporters. An app that shares its contracts with a phone app keeps them, and the view models, in a library of their own. That library must reference `AdamE.Oahu` itself.

From the reference app, copy these two files into the new project, keeping their relative paths. They are the ones the iOS and Android guides use.

- [Contracts/Counter.cs](../samples/ReferenceApp/Contracts/Counter.cs) marks the interface with `[OahuContract]`.
- [Shared/Examples/Counter.cs](../samples/ReferenceApp/Shared/Examples/Counter.cs) implements the counter with a `StateSource<int>`.

Add this line to `_Imports.razor`:

```razor
@using AdamE.Oahu
```

## Start the host

Call `OahuScreens.Initialize` first, before any code that makes a view model. Replace `Program.cs`:

```csharp
using AdamE.Oahu;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using ReferenceApp;

OahuScreens.Initialize(new OahuHostOptions
{
    OnFailure = failure => Console.WriteLine($"{failure.ContractName} failed: {failure.Exception}"),
    OnFault = fault => Console.Error.WriteLine(fault),
});

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
await builder.Build().RunAsync();
```

The options are not required, and `OahuScreens.Initialize()` takes none. [When something goes wrong](#when-something-goes-wrong) says what the two handlers add. A third, `OnTrace`, receives the opening and closing of each mount.

## Show the counter

A component that shows a view model derives from `OahuComponent` and takes the contract as a parameter. It observes each source that its markup reads, once, in `OnInitialized`. Create `CounterView.razor`:

```razor
@inherits OahuComponent

<p>Count: @Model.Count.Current</p>
<button @onclick="Model.Increment">Increment</button>
<button @onclick="Model.Reset">Reset</button>

@code {
    [Parameter, EditorRequired]
    public required ICounterViewModel Model { get; set; }

    protected override void OnInitialized() => Observe(Model.Count);
}
```

The markup reads the current value, and the component renders again after the count changes, whatever changed it. Without the `Observe` call, it would show only what Blazor happens to render, such as after a click in this component.

The page makes the view model and gives it to the component. Replace `Pages/Home.razor`:

```razor
@page "/"

<h1>Counter</h1>
<CounterView Model="_counter" />
<a href="shopping">Shopping list</a>

@code {
    private readonly ICounterViewModel _counter = new Counter();
}
```

A component cannot stop observing a source, or observe another in its place. It goes on observing the model it was given first. If a parent can replace the model, set a `@key` on the component that changes with it. Blazor then makes a new component, which observes the new model.

A page with a route parameter needs the same care. When only the parameter changes, Blazor keeps the page's instance and calls `OnParametersSet`, not `OnInitialized`. So let the page hold the model and replace it in `OnParametersSet`, and let a child component with the `@key` observe it. Or [mount](#mount-a-screen) the new model there, dispose the old mount, and give `OahuMountView` the new ID. Do either only when the parameter differs from the one the page last used, because Blazor calls `OnParametersSet` for other reasons too.

A component can also load its view model in `OnInitializedAsync` and call `Observe` after the `await`. If the user has left the page meanwhile, the component is closed, and `Observe` does nothing: it throws nothing, and its callback never runs. A view model created that late is the component's own to dispose, because `OnClosed` has already run. So check `Closed.IsCancellationRequested` after the `await`, and dispose a model that came too late. Do so even when the load was given `Closed`: a load can end just before the user leaves, and the code after the `await` then runs once `OnClosed` has.

A layout can show a view model too. C# allows one base class, so it derives from `OahuComponent` in place of `LayoutComponentBase`, and declares the content that Blazor gives it: `[Parameter] public RenderFragment? Body { get; set; }`. Or leave the layout as it is, and put a small component that observes inside it.

## Edit text and draw a list

The second screen has an editable, a keyed list, an event and a method that can be cancelled. Create `Contracts/ShoppingList.cs`:

```csharp
using AdamE.Oahu;

namespace ReferenceApp;

public sealed record ShoppingItem(string Key, string Name) : IOahuKeyed;

[OahuContract]
public interface IShoppingListViewModel
{
    IOahuEditable<string> NewItem { get; }
    IOahuKeyedList<ShoppingItem> Basket { get; }
    IOahuEvents<string> Added { get; }

    void Add();
    Task LoadUsual(CancellationToken cancellationToken);
}
```

The view model trims each proposed text. The delay stands in for a request. Create `Shared/ShoppingList.cs`:

```csharp
using AdamE.Oahu;

namespace ReferenceApp;

public sealed class ShoppingList : IShoppingListViewModel
{
    private readonly EditableSource<string> _newItem = new("", (_, proposed) => proposed.Trim());
    private readonly KeyedListSource<ShoppingItem> _basket = new();
    private readonly EventSource<string> _added = new();
    private int _lastKey;

    public IOahuEditable<string> NewItem => _newItem;
    public IOahuKeyedList<ShoppingItem> Basket => _basket;
    public IOahuEvents<string> Added => _added;

    public void Add()
    {
        var name = _newItem.Current;
        if (name.Length == 0)
            return;

        Insert(name);
        _newItem.Set("");
        _added.Publish(name);
    }

    public async Task LoadUsual(CancellationToken cancellationToken)
    {
        await Task.Delay(500, cancellationToken);
        Insert("Bread");
        Insert("Milk");
    }

    private void Insert(string name) =>
        _basket.Apply([new ListOp<ShoppingItem>.Insert(0, new ShoppingItem($"{++_lastKey}", name))]);
}
```

Create `ShoppingListView.razor`:

```razor
@inherits OahuComponent

<label for="new-item">New item</label>
<input id="new-item" @bind:get="Model.NewItem.Current" @bind:set="value => Model.NewItem.Edit(value!)" />
<button @onclick="Model.Add">Add</button>
<button @onclick="LoadUsual">Load the usual</button>
<p role="status">@_message</p>
<ul>
    @foreach (var item in Model.Basket.Items)
    {
        <li @key="item.Key">@item.Name</li>
    }
</ul>

@code {
    private string? _message;
    private int _messages;

    [Parameter, EditorRequired]
    public required IShoppingListViewModel Model { get; set; }

    protected override void OnInitialized()
    {
        Observe(Model.NewItem);
        Observe(Model.Basket);
        Observe(Model.Added, async name =>
        {
            var message = ++_messages;
            _message = $"{name} was added.";
            await Task.Delay(3000, Closed);
            if (message == _messages)
                _message = null;
        });
    }

    private async Task LoadUsual() => await Model.LoadUsual(Closed);
}
```

- **An edit is a proposal.** `@bind:get` shows what the view model holds, and `@bind:set` proposes what the user typed. The lambda is there for its `!`: Blazor gives the new text the type `string?`, though a text input gives no `null`. After the edit the input shows the text the view model settled on, here without the spaces around it. Blazor proposes the text when the user leaves the field or presses Enter. To propose it at each key, add `@bind:event="oninput"`. The view model must then not trim the text, because a space at its end would go as the user types it.
- **A keyed list needs `@key`.** With the row's key there, a row that moves keeps its element, and what the user typed or selected in it. For a long list in Blazor's `Virtualize`, pass `Items="Model.Basket.Items.ToList()"`, because it does not take the type of `Items`. Do not use its `ItemsProvider` for a keyed list: Blazor does not call it again when the component renders after a delivery.
- **An event has no value to read**, so `Observe` takes a callback for it. The callback runs for each occurrence, and the component renders after it, and again when a callback that awaits has ended. Callbacks can overlap, so this one clears only its own message. A state or an editable can have a callback too, which runs for each later change and not for the value it has now.
- **`Closed` is cancelled when the component leaves the page.** Give it to a contract method that takes a token and whose work is only for this component. The cancelled call ends the event handler and the callback above, and Blazor ignores the cancellation. To clean up, override `OnClosed`. A subclass must not implement `IDisposable`.

## Mount a screen

A component can be given its view model as a parameter, as the counter is. A **mount** registers a view model as a screen with an ID instead. `OnTrace` then reports the screen's life, and `OahuScreens.OpenScreens` lists it until it closes, which finds a mount that was never disposed. A view model can also open child screens without knowing about Blazor. `OahuMountView` shows a mount by its ID. It observes nothing itself, so its content is a component that does. Create `Pages/ShoppingPage.razor`:

```razor
@page "/shopping"
@implements IDisposable

<h1>Shopping list</h1>
<OahuMountView TContract="IShoppingListViewModel" Id="_screen.Id" Context="list">
    <ShoppingListView Model="list" />
</OahuMountView>
<a href="">Counter</a>

@code {
    private readonly OahuMount _screen = OahuScreens.Mount<IShoppingListViewModel>(new ShoppingList());

    public void Dispose() => _screen.Dispose();
}
```

`Mount` needs the exporter that Oahu's generator writes in the contract's project. If it reports that the contract has no registration, that project does not reference `AdamE.Oahu`, or `AdamE.Oahu.Blazor`, itself. `Mount` can also take an object to dispose with the screen, or a function that builds the view model with a scope. [A stack of child screens](child-screens.md) uses that form.

## Run and publish

```sh
dotnet run
dotnet publish -c Release
```

Open the address that `dotnet run` prints. Increment should change 41 to 42, and Reset should restore 41. In the shopping list, type an item with a space before it and choose Add: the item appears without the space, and the message goes after three seconds. The second command writes a trimmed app to `bin/Release/net11.0/publish/wwwroot`, as static files for any web server. For a page other than the first to load by its own address, the server must answer an unknown path with `index.html`.

## When something goes wrong

- **A contract method that throws** when a component calls it throws an ordinary C# exception into the component. Blazor gives it to the nearest error boundary, or shows its error bar, `#blazor-error-ui`, if there is none. So it does with what a render or an `Observe` callback throws. The other components go on, and Oahu reports nothing, because the call crossed no seam. When a method returns a `Task`, await it or return it to Blazor, as `LoadUsual` above does. Otherwise nothing reports that it failed.
- **A failure** is what closing a mount threw, such as the disposal of an object the mount owns, or what that disposal threw after a mount could not be created. The app goes on, and the error bar stays hidden. Without an `OnFailure`, the host writes the exception's type to the browser's console, and not its message, which can hold the user's data. The handler above writes the whole exception.
- **A fault** is a broken rule of Oahu, such as an `OnFailure` that throws, or an observer of the app's own, subscribed to a source, that throws. The host writes it to the console as an error, for which Blazor shows its error bar, then calls `OnFault`, and then ends the app. In a browser that ends the page's .NET runtime and not the tab: the page stays as it was drawn, and nothing in it answers until the user reloads it. The C# code that raised the fault does not go on. One kind of caller does: a method that called JavaScript with `InvokeAsync` or `InvokeVoidAsync`, if that JavaScript at once called the C# that raised the fault. The method sees no exception, and runs until it returns or needs JavaScript again. So keep the `#blazor-error-ui` element of `wwwroot/index.html`, and its link to reload.

`OnFault` cannot keep the app alive, and a request it starts may never be sent.

## What is left out

- **Threads.** With `WasmEnableThreads` set to `true` the build stops with [`OAHU267`](diagnostics.md#previews-the-gradle-modules-src-app-extensions-and-webassembly-threads-oahu260-to-oahu267), and the host refuses to start on the multithreaded runtime.
- **Blazor Server and static server rendering**, where a component is not tied to one thread, and **Blazor Hybrid**. The host starts only in a browser.
- **Component tests outside a browser.** A component that observes or mounts cannot be rendered in a component test on the desktop: it throws `PlatformNotSupportedException`. [Test the view model](getting-started-testing.md) with the test loop on the desktop, and the component in a browser.
- **Previews.** [Preview fixtures](previews.md) are for SwiftUI and Compose, and not for Razor components.

Continue with [a stack of child screens](child-screens.md#the-screen-in-blazor) or [test the counter](getting-started-testing.md) on the desktop. That guide tests the view model, and not a component that observes it, which needs a browser. For the model behind these pieces, read [How Oahu fits together](concepts.md), and for the host's rules, [Architecture](architecture.md#packages).
