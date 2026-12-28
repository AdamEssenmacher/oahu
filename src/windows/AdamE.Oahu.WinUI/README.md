# Oahu for WinUI 3

Experimental Windows host for .NET 11 and Windows 11 24H2 or later. Use the Windows App SDK
in your WinUI app. This package brings in the Oahu core and its contract analyzer.

Call `OahuScreens.Initialize()` from `App.OnLaunched` before creating your view models.
A WinUI window reads the C# contract directly. Subscribe to each state you display and update
your compiled bindings on delivery. Dispose the subscriptions when the window closes.
Windows on the same UI thread share one loop.

For several sources, use `OahuObservations.Attach(Bindings.Update, view => { view.Observe(Model.Count); })`.
Register each source in the callback. The group refreshes once at attachment and once for related
changes in each host turn. Dispose the group when the view detaches.

For a string editable, call `OahuTextBox.Bind(Draft, Model.DraftTitle)` after initializing the
controls. Keep the returned attachment and dispose it when the view closes or the row is recycled.
Use its `CompositionChanged` event and `IsComposing` property to pause Save during text composition.

To set diagnostics, pass `OahuHostOptions` on the first call. By default, failures and faults
go to the Windows debugger. A loop fault ends the process. Handle exceptions from direct
calls to your view model in the calling code.

[Build your first WinUI screen](https://github.com/AdamEssenmacher/oahu/blob/windows/docs/getting-started-winui.md)
or explore the [reference planner](https://github.com/AdamEssenmacher/oahu/tree/windows/samples/ReferenceApp/WinUI).
