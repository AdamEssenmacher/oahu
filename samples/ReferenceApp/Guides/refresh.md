# How do I refresh, cancel and report errors?

[Run the app](../README.md#run-the-example) and open **Projects → Task inbox**. Each workspace has a separate inbox. The service runs locally and numbers each request, including failed and cancelled requests. Start with a fresh launch to match these numbers.

1. Tap **Hold next reply**. This starts request 1 and keeps it pending. Tap **Refresh inbox** and wait for **Review delivery 2**. Release the older reply. The suggestion stays at 2 and the completed count stays at 1.
2. Tap **Simulate offline**. The last suggestion stays visible alongside the error. Tap **Retry**. Delivery 4 replaces delivery 2 and the count reaches 2. Both successes sent the same event.
3. Tap **Add to project**, go back and open **Field guide**. Delivery 4 is now an ordinary [keyed task](collections.md) you can edit or favorite.

Return to the inbox and pull down to refresh. Hold another reply and cancel it. The spinner should stop without losing the suggestion. Hold another reply, switch to Favorites, then return to Projects. The request stops and the count stays at one. Hold one more reply and go Back. Reopen the inbox. The suggestion survives, the held request is gone and the count for this visit starts at zero.

## Separate a result from an occurrence

[Inbox.cs](../Contracts/Inbox.cs) defines the contract, its implementation and a service that can pause one response. The suggestion, busy indicator, pending reply and error have current values. A view that opens later needs those values. The generated Swift model exposes them as observable properties.

Each outcome of the current refresh goes through `IOahuEvents<RefreshOutcome>`. [InboxViewModelScreen.swift](../iOS/Screens/Sources/Screens/InboxViewModelScreen.swift) uses a SwiftUI task to count successful occurrences while the view is present. Two equal successes count twice. The counter belongs to that visit. Keep information that must survive a missed event in managed state.

## Wait for the right work

Calling the generated Swift method starts the C# operation and returns immediately. For pull-to-refresh, create a second iterator on `model.finished` before starting the request. Await its next outcome so SwiftUI keeps the refresh indicator active through the work. The two iterators each receive the occurrence. They do not consume it from each other.

There is one current refresh per inbox. A replacement takes over the indicator. Only the current request can publish a result or stop the spinner. The example deliberately allows a held reply to arrive late. Comparing the request identity after the await prevents that reply from overwriting a newer suggestion. A real service that allows several independent requests would need to identify which request each outcome belongs to.

## Cancel a request or leave the screen

[Gallery.cs](../iOS/Gallery.cs) keeps the workspace inbox registered for the scene. Oahu supplies a cancellation token for the screen that called the method. Linking a per-request token to it lets the Cancel button stop work while keeping the screen open. The screen token is cancelled when the mount closes. Going Back only removes the SwiftUI placement, so the view explicitly calls `cancel()` in `onDisappear`. That also stops work on a tab switch. The last successful suggestion stays with the workspace.

This policy fits an inbox with one visible placement. For a shared task displayed in two tabs, leaving one tab should not cancel work the other still needs. Put that decision with the owner of the shared work.

The service simulates a recoverable connection error. The model exposes that error as state so the screen can offer Retry. It handles cancellation separately and leaves unexpected exceptions to Oahu's failure reporting.
