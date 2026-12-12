# Stock SwiftUI stack probe

This is a native fixture for the [navigation brief](../../../docs/navigation.md). It links the repository's `OahuSwiftUI` package. The shell registers real `OahuScreen` instances and displays them with `OahuMountView`. A Swift observable stands in for the C# coordinator and generated model. Its binding setter applies a new revision synchronously, so we can test SwiftUI's reaction to a nested update before the host ships.

## Reproduce

Use an iPhone simulator with a Home indicator and English locale. In this directory run the following with Xcode selected. Substitute an installed runtime and compatible device type from `xcrun simctl list` if needed.

```sh
device=$(xcrun simctl create Oahu-Nav-SwiftUI com.apple.CoreSimulator.SimDeviceType.iPhone-15-Pro com.apple.CoreSimulator.SimRuntime.iOS-17-5)
xcrun simctl boot "$device"
xcrun simctl bootstatus "$device"
./run.sh "$device"
xcrun simctl shutdown "$device"
xcrun simctl delete "$device"
```

The runner uses `xcodebuild test` without parallel clones. Pass an optional second argument for derived data. It prints the location, XCTest output and a timestamped trace in seconds since launch. The result bundle in `Logs/Test` includes screenshots after each exercise. To inspect the moving views too, run `xcrun simctl io "$device" recordVideo exit.mov` in another terminal while testing and stop it with Control-C.

Read `apply` as the fixture's intended stack, `setter` as SwiftUI writing the path binding and `return` as the end of the nested publication. The root `a` is explicit in the trace but implicit in SwiftUI. Letters identify visits. Numeric suffixes on mounted labels count registrations so a remount is visible. The bottom status line is the model. Inspect the upper screen and its navigation title separately. The XCTest `visible` field lists accessible mounted labels and can include covered views. Appearance callbacks alone cannot establish either adoption or removal.

## Observations

Xcode 27.2 (27B52), Debug, iPhone 15 Pro simulator on iOS 17.5 and iPhone 17e simulator on iOS 27.2. These are observations on these runtimes. The XCTest assertions cover the repeatable controls, cancellation and menu. Race and reassertion outcomes are recorded for comparison. A passing test alone does not indicate that all scenarios are safe.

| Exercise | Evidence |
| --- | --- |
| Programmatic changes | Both showed `c3` after push, `y5` after `abc → axy`, `y6` after replacing the registration under the same key, then `x4` after pop. No binding setter ran. |
| Retire during animated pop | Both logged `close y6` before `disappear y6`. A simulator recording on 27.2 showed the outgoing `y6` sliding alongside `x4`. The fixture keeps the previous ID available to that placement without retaining the handle. |
| Rebuild | Changing stack identity and registering fresh mounts kept path `ax`, showed `x8` and produced no pop. This simulates a new surface within a running process. |
| Edge drags | The short drag revealed the underlying visit then cancelled. Its appearance callback ran but the path stayed `abc` and no setter ran. The longer drag yielded one setter for `ab`. |
| Native Back menu | Hold the Back button, slide down one row and release over the root. Both produced a single setter for `a`. Releasing in place chose the nearer destination instead. Menu coordinates depend on device and text size. |
| Synchronous publication | The setter applied the next revision before returning. No recursion or SwiftUI state-during-update warning was observed in the captured XCTest logs. Recheck with a generated model and the C# delivery loop. |
| Reassertion | After the Back tap the setter reported `ab`, then the fixture synchronously reapplied `abc`. Both showed `c13` at the second sample. On 17.5 the first screenshot caught `b12` during the return transition. Decline guards on this surface. A correction is observable and cannot prevent an exit. |

## Collision with a native gesture

The Race action schedules `abc → axy` after 1.5 seconds. XCTest drags from the leading edge to 80% of the screen and holds for two seconds. Look for an appearance of the previous destination before the replacement to confirm overlap. Repeat if scheduling missed the gesture.

The compact trace below retains the fixture's revision numbers and sample timestamps. On 17.5, the original drag removed the replacement's top entry. The callback's input revision was current and its remaining keys were a proper prefix. Neither check detected that it was the wrong visit. On 27.2 the same exercise retained the intended destination.

```text
17.5                           27.2
15.192 race armed             16.626 race armed
15.672 appear b12             17.128 appear b12
16.771 apply r14 axy          18.128 apply r14 axy
19.185 setter r14 ax          18.181 appear y15
19.185 apply r15 ax
19.185 close y15
19.190 appear x14
screenshot x14                screenshot y15
```

The Detach variant changes the stack's SwiftUI identity at replacement and rejects callbacks from the old attachment. Both final screenshots showed `y19`. On 17.5 the trace included `appear b16` between arming the race and applying the replacement. On 27.2 the trace does not establish overlap for this variant. Recreating a stack can discard view-local state, focus and transition continuity. Test those costs before considering this workaround. The current binding alone cannot safely promise arbitrary replacement under interaction.

The timing depends on simulator load. Trace writes also cost time. These runs do not prove a general completion signal, a veto for native Back, preservation of local edits during reset, or rendering throughout every exit frame.
