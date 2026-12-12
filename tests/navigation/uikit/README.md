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
3. Reset and turn on **Toggle guard**. Try edge Back, a content swipe where supported, a long press on the replacement button and a tap. Check the stack stays on c. Toggle the guard off before continuing.
4. Long press the stock Back button and select a to pop two visits at once. Reset and complete an ordinary Back swipe. Inspect `observe`, the synchronous model update and `observe returned`. An observation matching the native stack avoids a second setter call.

## Findings

Tested in Xcode 27.2 (27B52). The startup sequence was identical on iPhone 15 Pro with iOS 17.5 and iPhone 17 Pro with iOS 27.2. The interactive cases below used the latter simulator.

- Reusing top c in `abc → axc` changed the controller list by setter return. No `willShow` or `didShow` fired. An acknowledgement based on `didShow` alone could wait forever.
- Animated `abc → axy` exposed the transient list `caxy` at setter return and `willShow`. The list was `axy` at `didShow`. Similarly `axy → ax` exposed `yax`. Publishing those temporary lists as user changes would corrupt history. No scripted changes produced observations.
- The fixture closed y at removal. Its mounted text reported disappearance after transition completion. This establishes callback order only. Check visual continuity separately.
- Cancellation briefly exposed `ab`, then restored `abc` before `didShow c`. Two `willShow` calls registered two completion handlers for that cancellation. Drain a pending update only once.
- Immediate replacement with `axy` produced a nested old `didShow b` for `ab`. The prefix check rejected it. Replacement with `aby` produced the same nested callback carrying the new revision **and a valid prefix**. The setter-in-progress check caught it. Revision and prefix alone would have falsely removed y.
- Staging the replacement until transition completion avoided that ambiguity. The completed swipe produced one observation on the old revision. Cancellation produced none. In each case one subsequent main-actor task applied `aby`, read back the full matching list and saw `didShow y`. This checks a single outstanding replacement. It does not prove arbitrary concurrent updates are safe.
- A stock Back menu selection of a in an earlier fixture run removed b and c with one observation. Some automated long presses instead behaved as taps. Check that the menu appeared. A single Back on both versions also delivered one observation. Its simulated coordinator reentered synchronously and issued no redundant setter.
- With both pop recognizers disabled and the stock Back item replaced, attempts at edge and content swipes left c visible. A tap and a long press on **Request Back** both logged the denial and kept c. This test blocks all native shortcuts while guarding. It does not establish interception of every keyboard, accessibility or system exit. Decline a universal guard until those paths are covered.
- Interactive gestures could not be reliably driven on 17.5. Results for the queue, guard and cancellation are limited to 27.2. Real generated model delivery, host reconstruction, fresh placements after retirement and physical devices remain untested here.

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

Keep this coordination local to a UIKit adapter. Reading the complete stable stack, serializing changes and retaining mounts until the queued change can be applied are concrete requirements to test further. The adapter also takes responsibility for the navigation delegate, gesture recognizers, hosting controllers and per-controller UI configuration. The results alone do not justify imposing UIKit or a transaction protocol on all SwiftUI consumers.
