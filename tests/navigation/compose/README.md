# Navigation 3 with Compose mounts

This [navigation probe](../../../docs/navigation.md) is a stand-alone Android app. It uses the repository's real
`OahuComposeScreen`, `OahuMounts` and `OahuMount`. Its activity supplies a synchronous Kotlin owner in place of
the future generated shell. There are no changes to the shipping Android build.

## Reproduce

From this directory, with JDK 21, SDK 37, Python 3 and an unlocked, dedicated API 36 emulator in gesture mode
at 1080 × 2400, run the following. Select the serial from `adb devices`. Use a disposable emulator because the
script sends system gestures, launches Home and kills the probe's background process. It does not clear logcat.

```sh
export ANDROID_SERIAL=emulator-5554
../../../src/android/gradlew :assembleDebug
adb -s "$ANDROID_SERIAL" install -r build/outputs/apk/debug/navigation-probe-debug.apk
python3 run.py
```

The driver prints the device fingerprint, process IDs and trace. Use normal animation speeds. Its timings allow
a short wait for each transition. Gesture delivery is device dependent. To interpret the race, verify that the
preview of `b` begins before the scheduled replacement and that the Back request follows it. A missed overlap
is inconclusive and fails the timing check. The immediate replacement is a negative control. The driver reports
if the race no longer removes the new top on another build. Keep the app in the foreground except during the scripted process death.

## Observations

Tested on Android 16 API 36, arm64 emulator build BE2A.250530.026.F3/13894323, gesture mode 2.
The debug build uses Navigation 3 UI 1.2.1, Compose 1.11.3, Activity Compose 1.13.0 and Navigation Event 1.1.1.
The only explicit entry decorator is `rememberSaveableStateHolderNavEntryDecorator()`.
The same visit string is both `NavEntry.contentKey` and `OahuMount.destinationKey`.

| Exercise | Observation |
| --- | --- |
| Programmatic updates | Push, pop and replacement produced no `onBack` echo. Replacing `[a,b,c]` with `[a,x,y]` composed `y`. One system Back then showed `x`. |
| Predictive Back | Injecting DOWN, MOVE and CANCEL composed the previous screen, then disposed that preview with no request. A completed swipe delivered one request. |
| Guard | Rejecting both a swipe and a Back key kept the editor mounted. The swipe still previewed the previous screen. This only exercises the two system exits, with a guard on the top entry. |
| Same key, new registration | Capturing an ID in the entry provider left the old screen drawing after its close. Reasserting identical keys with a new revision did not replace it. Reading observable registration state **inside** entry content entered the new ID and restored the edit. Keep that slot available to an outgoing placement. |
| Nested state | The standalone mount serialized its edit sentinel once. With three edited visits, the parcel of the activity bundle contained one sentinel per visit, including covered entries. No provider collisions occurred. The check measures copies of the tested payloads. Registry metadata overhead remains unmeasured. |
| Recreation | Recreating the activity restored the top edit under a new registration. After Home and `am kill`, a different PID restored the path from saved keys with fresh IDs. Revisiting all three screens recovered their own edits. Removing and adding a visit again started blank. |
| Commit and exit | Closing and unregistering a retired visit before callback return still allowed its existing placement to draw before disposal. The probe deliberately invalidates drawing on close. A draw callback alone cannot establish visual continuity for every frame. |

### Callback order

On a completed Back, the synchronous owner updated its state inside the callback. The composition's
`SideEffect` followed callback return. For example, the trace below omits the mount IDs and unrelated draws.

```text
request rev=5 owner=5 guarded=false
submit Input(revision=6, path=[a, b], guarded=false)
close c
return rev=6
applied Input(revision=6, path=[a, b], guarded=false)
draw-after-close c
```

### Replacement during predictive Back

Starting on `[a,b,c]`, the probe schedules `[a,x,y]` 850 ms later and immediately starts an 1800 ms edge swipe.
Applying the replacement immediately allowed the old gesture to remove `y`. The callback had the **new**
revision and the **new** keys. A check against the current revision or a prefix test would accept this request.

On this single surface, checking [the public dispatcher transition state](https://developer.android.com/reference/kotlin/androidx/navigationevent/NavigationEventDispatcher)
when a new path arrives avoided that failure. The owner kept the latest input pending during the gesture.
After Idle it posted the installation to the main queue so that the old interaction could finish first.
The old request saw a newer pending revision and made no change. The next user Back correctly showed `x`.

The first deferred variant holds the old registrations until `applyInput`. The second variant,
`releaseOnQueue`, unregisters and closes retired screens when the owner publishes its replacement, keeping
the slots for the existing placements. In that run the trace included these events in order.

```text
queue Input(revision=3, path=[a, x, y], guarded=false)
close b
close c
draw-after-close c
draw-after-close b
request rev=2 owner=3 guarded=false
return rev=2
submit Input(revision=3, path=[a, x, y], guarded=false)
applied Input(revision=3, path=[a, x, y], guarded=false)
```

Both screens had resolved before close. This single replacement provides no assurance about a fresh placement
during a gesture or another update that restores a retired visit while the queue is pending.

This is evidence for separating the owner's decision from the helper's applied snapshot. It does not establish
a universal callback order, support for nested dispatchers or a transaction protocol. Repeat on the target
Navigation 3 version before selecting a dependency. Toolbar or menu exits, restoration by a C# host, layout
changes and reattachment mid-gesture remain unverified.
