# UIKit stack probe

This standalone simulator app uses the checkout's SwiftUI mount sources, one `UIHostingController` per key and a `UINavigationController`. It runs without the .NET host. The target, synchronous response and guard are fixtures. Letters name visits so `abc` means the three controllers a, b and c in order.

## Reproduce

From this directory, use Xcode 26 or newer and a booted iPhone simulator on iOS 17 or newer.

```sh
./run.sh "$UDID"
```

The script builds in a temporary directory, installs and starts `org.oahu.probe.uikit` and prints the trace location. Relaunching replaces the trace. Wait for `ready` before interacting. The script's first six revisions exercise same-top and non-prefix replacement and an animated pop. The delays separate these inputs. Inspect the delegate and full controller path for evidence of adoption.

1. Tap **Queue aby**. Begin a short Back swipe, pause and release to cancel. Look for `queued aby`, `interaction cancelled=true`, one `drain` and `matched`. Tap **Reset abc** and repeat with a completed swipe. A run without `queued aby` missed the interactive window.
2. Reset and choose **Next pop → aby**. Begin Back slowly. Repeat from reset with **Next pop → axy**. These cases intentionally call the setter during a pop. Check for `replacement while interactive=true`.
3. Reset and select **Queue aby then axz**. Begin a swipe. A second main-actor task replaces the pending value before completion. Check for `supersede aby with axz`, one `drain`, then `matched` for axz. A run reporting `missed second update` did not exercise overlap.
4. Reset and choose **Detach before drain**. Begin a swipe. The fixture schedules the old update, then immediately installs a fresh navigation controller with axz and new mounts. Look for `discard detached drain`.
5. Try steps 3 and 4 with both a cancelled and completed swipe. After each replacement, verify an ordinary Back gives ax and one observation.
6. Reset and turn on **Toggle guard**. The fixture treats b as an unsaved editor. Try edge Back, a content swipe, then long press **Request Back**. No history menu should appear. A request can remove c but must stop on b. Try both swipes and another request on b. Repeat after resetting with Escape and with **Invoke accessibility escape**. Toggle the guard off and cancel a swipe, then complete one.
7. Reset. Long press the stock Back button and select a to pop two visits at once. Reset and complete an ordinary Back swipe. Inspect `observe`, the synchronous model update and `observe returned`. An observation matching the native stack avoids a second setter call.

## Findings

Tested in Xcode 27.2 (27B52). The startup sequence was identical on iPhone 15 Pro with iOS 17.5 and iPhone 17 Pro with iOS 27.2. The interactive cases below used the latter simulator.

- Reusing top c in `abc → axc` changed the controller list by setter return. No `willShow` or `didShow` fired. An acknowledgement based on `didShow` alone could wait forever.
- Animated `abc → axy` exposed the transient list `caxy` at setter return and `willShow`. The list was `axy` at `didShow`. Similarly `axy → ax` exposed `yax`. Publishing those temporary lists as user changes would corrupt history. No scripted changes produced observations.
- The fixture closed y at removal. Its mounted text reported disappearance after transition completion. This establishes callback order only. Check visual continuity separately.
- Cancellation briefly exposed `ab`, then restored `abc` before `didShow c`. Two `willShow` calls registered two completion handlers for that cancellation. Drain a pending update only once.
- Immediate replacement with `axy` produced a nested old `didShow b` for `ab`. The prefix check rejected it. Replacement with `aby` produced the same nested callback carrying the new revision **and a valid prefix**. The setter-in-progress check caught it. Revision and prefix alone would have falsely removed y.
- Staging the replacement until transition completion avoided that ambiguity. The completed swipe produced one observation on the old revision. Cancellation produced none. In each case one subsequent main-actor task applied `aby`, read back the full matching list and saw `didShow y`. With a second pending update, only axz was applied. The fixture creates mounts upon application, so skipping aby allocates nothing for it. This tests two writes before completion. A third write between completion and the deferred task is outside this probe.
- Detaching the host before drain closed all three old mounts and prevented the obsolete action from applying aby to the new controller. A fresh Back worked after replacement. Check attachment identity even after a task has been scheduled.
- A stock Back menu selection of a in an earlier fixture run removed b and c with one observation. Some automated long presses instead behaved as taps. Check that the menu appeared. A single Back on both versions also delivered one observation. Its simulated coordinator reentered synchronously and issued no redundant setter.
- Interactive gestures could not be reliably driven on 17.5. Results for the queue, guard and cancellation are limited to 27.2. Real generated model delivery, OS-driven host reconstruction, fresh placements of retired IDs and physical devices remain untested here.

### Guard experiment on iOS 27.2

The default probe hides the navigation bar while b is guarded, disables both pop recognizers and exposes a single-step SwiftUI button. Neither edge nor content swipes changed the path. A long press exposed no history menu. The button, a simulated Escape key (HID 41) and a direct invocation of `accessibilityPerformEscape()` each accepted c → b and denied b → a. Removing the guard restored interactive Back. A cancellation left b in place and a completed swipe emitted one observation.

The direct invocation exercises the override only. Actual VoiceOver routing, `Command-[`, hardware keyboards and other system exits are unverified. Hiding the bar also sacrifices the standard title and toolbar. Do not promise a general guard on this evidence.

For a failing comparison, relaunch the installed fixture with the item-only variant.

```sh
xcrun simctl launch --terminate-running-process "$UDID" org.oahu.probe.uikit --item-only
```

Wait for `ready`, toggle the guard and tap **Request Back** twice. In this run UIKit exposed a stock Back button alongside the replacement once b became visible, despite setting `hidesBackButton`. The replacement correctly refused the second request. Tapping the stock button then removed b without permission.

```text
r7 target=ab actual=ab button request denied
r7 target=ab actual=a willShow a interactive=false
r7 target=ab actual=a didShow a
r7 target=ab actual=a guard bypassed
r7 target=ab actual=a observe
```

### Excerpts from the iOS 27.2 trace

These lines show the old callback arriving *inside* the replacement setter.

```text
r10 target=abc actual=ab replacement while interactive=true
r11 target=aby actual=ab apply
r11 target=aby actual=ab didShow b
r11 target=aby actual=ab suppressed nested prefix
r11 target=aby actual=ab completion cancelled=false
r11 target=aby actual=aby close c
r11 target=aby actual=aby returned
```

Staging the replacement retained the old revision through the observation.

```text
r8 target=abc actual=ab queued aby
r8 target=abc actual=ab interaction cancelled=false
r8 target=abc actual=ab didShow b
r8 target=abc actual=ab observe
r8 target=abc actual=ab superseded
r8 target=abc actual=ab observe returned
r8 target=abc actual=ab completion cancelled=false
r8 target=abc actual=ab disappear c
r8 target=abc actual=ab drain
r9 target=aby actual=ab apply
r9 target=aby actual=aby close c
r9 target=aby actual=aby returned
r9 target=aby actual=aby matched
r9 target=aby actual=aby willShow y interactive=false
r9 target=aby actual=aby didShow y
```

In a separate run, filtering for cancellation, pending work and the next observation produced these lines. These excerpts show a cancelled swipe with two queued inputs and a later completed swipe followed by detachment.

```text
r7 target=abc actual=ab supersede aby with axz
r7 target=abc actual=ab interaction cancelled=true
r7 target=abc actual=abc drain
r8 target=axz actual=axz matched
r8 target=axz actual=ax observe
r16 target=abc actual=ab interaction cancelled=false
r16 target=abc actual=ab detach
r17 target=axz actual=axz discard detached drain
r17 target=axz actual=ax observe
```

Keep this coordination local to a UIKit adapter. Reading the complete stable stack, serializing changes and retaining mounts until the queued change can be applied are concrete requirements to test further. The adapter also takes responsibility for the navigation delegate, gesture recognizers, hosting controllers and per-controller UI configuration. The results alone do not justify imposing UIKit or a transaction protocol on all SwiftUI consumers.
