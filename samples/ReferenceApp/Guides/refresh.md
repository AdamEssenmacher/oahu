# How do I refresh, cancel and report errors?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example) and open **Projects → Task inbox**. Each workspace has a separate inbox. The service runs locally and numbers each request, including failed and cancelled requests. Start with a fresh launch to match these numbers.

1. Tap **Hold next reply**. This starts request 1 and keeps it pending. Tap **Refresh inbox** and wait for **Review delivery 2**. Check that **Completed refreshes** is 1 and **Held calls returned** is still 0. Tap **Release reply**. The held count reaches 1 even though the superseded request publishes no event. The suggestion stays at 2 and the completed count stays at 1.
2. Tap **Simulate offline**. The last suggestion stays visible alongside the error. Tap **Retry**. Delivery 4 replaces delivery 2 and the count reaches 2. Both successes sent the same event.
3. Tap **Add to project**, then go back. Open **Field guide → Review delivery 4**. You can favorite this [keyed task](collections.md) on either platform.

Return to the inbox and pull down to refresh. Hold another reply and cancel it. The spinner should stop without losing the suggestion. Hold another reply, switch to Favorites, then return to Projects. The request stops and the count stays at one. Hold one more reply and go Back. Reopen the inbox. The suggestion survives, the held request is gone and the count for this visit starts at zero.

## Separate a result from an occurrence

[Inbox.cs](../Shared/Planner/Inbox.cs) implements [the contract](../Contracts/Inbox.cs) using a service that can pause one response. The suggestion, busy indicator, pending reply and error have current values. A view that opens later needs those values. The generated Swift and Kotlin models expose them as observable properties.

Each outcome of the current refresh goes through `IOahuEvents<RefreshOutcome>`. [InboxViewModelScreen.swift](../iOS/Screens/Sources/Screens/InboxViewModelScreen.swift) listens with SwiftUI’s `.task` and counts successes in `@State`. The [Projects stack](workspaces.md#keep-one-projects-stack-in-swiftui) stays mounted when the sidebar appears, so rotation keeps the counts. Two equal successes count twice. Going Back and reopening the inbox starts a new visit at zero. Keep information that must survive a missed event in managed state.

## Await one invocation in SwiftUI

The C# contract declares `Task Refresh(ReplyMode mode, CancellationToken cancellation)`. Oahu generates two Swift overloads. The **Refresh inbox** button calls `model.refresh(.normal)` and returns immediately. For pull-to-refresh, let SwiftUI keep its indicator active for this call.

```swift
.refreshable { await model.refresh(.normal) }
```

Include `await` explicitly. A closure that only calls `model.refresh(.normal)` starts the work and finishes immediately, even inside `.refreshable`. In an async function or a closure that already uses `await` in its own statements, omitting `await` on this call is a compile error. If you deliberately want to start work without waiting there, select the synchronous overload with `let start: (ReplyMode) -> Void = model.refresh` and call `start(.normal)`.

**Hold next reply** starts a Swift task and increments a local counter after `await model.refresh(.held)`. A later call can publish a success while the first is still waiting. C# checks the request identity before updating the suggestion, so releasing an older reply ends its wait without overwriting the newer result.

The Swift await returns no value and does not throw. It ends when that invocation finishes or the mounted screen closes. For an action that depends on success, read an explicit managed outcome as in the [task editor](journey.md). The event counter here measures successful refreshes only.

## Refresh in Compose

[InboxViewModelScreen.kt](../Android/Screens/src/main/kotlin/InboxViewModelScreen.kt) wraps a scrolling column in Material 3’s `PullToRefreshBox`. The refresh button calls `model.refresh(ReplyMode.Normal)` and stays available while a reply is held. A pull runs this code in a scope from `rememberCoroutineScope()`.

```kotlin
scope.launch {
    pulling = true
    try {
        model.awaitRefresh(ReplyMode.Normal)
    } finally {
        pulling = false
    }
}
```

The pull indicator follows that invocation. The Cancel button follows `model.busy`, which describes the latest request. **Hold next reply** awaits its own call too. Releasing a superseded reply increments its return count but produces no success event.

Collect the generated flow directly in a `LaunchedEffect(model)` so consecutive successes both count.

```kotlin
model.finished.collect { outcome ->
    if (outcome == RefreshOutcome.Succeeded) completions++
}
```

The [gallery](../Android/Screens/src/main/kotlin/GalleryViewModelScreen.kt) keeps the destination and saves the two counters across tab changes. Back or Up discards that visit. The suggestion belongs to the mounted C# model and survives both actions.

Leaving the composition cancels the remembered scope. A cancelled Kotlin await can throw `CancellationException` after managed cleanup, so the pull resets its indicator in `finally`. The plain button calls use the screen token. A `DisposableEffect` calls `model.cancel()` on disposal to stop those requests too.

## Cancel a request or leave the screen

[Gallery.cs](../Shared/Gallery.cs) keeps the workspace inbox registered for the scene. When Swift awaits a token-taking method, Oahu supplies a token for that invocation. Cancelling the awaiting task requests cancellation in C#. The caller still waits for the method to finish or the mount to close. The [preview example](cancellation.md) shows SwiftUI cancelling one such task automatically.

The inbox also starts work from buttons. **Refresh inbox** uses the synchronous overload, whose token lasts until screen close. **Hold next reply** creates an independent Swift task. Removing the inbox view alone does not cancel either of those calls. The model links each request to its supplied token so **Cancel** can stop work too. [ProjectNavigation](../iOS/Screens/Sources/Screens/ProjectNavigation.swift) calls `cancel()` when you leave Projects or remove the inbox route by going Back or changing workspace. Switching tabs preserves the visit. Removing the route ends it. The navigation owner knows when the user leaves. A layout change alone should not cancel work. The workspace keeps the last successful suggestion.

This policy fits an inbox with one visible placement. For a shared task displayed in two tabs, leaving one tab should not cancel work the other still needs. Put that decision with the owner of the shared work.

The service simulates a recoverable connection error. The model exposes that error as state so the screen can offer Retry. It handles cancellation separately and leaves unexpected exceptions to Oahu's failure reporting.
