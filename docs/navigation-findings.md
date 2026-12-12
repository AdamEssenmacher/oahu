# Navigation probe findings and implementation order

**N3 recommendation for review.** Keep navigation decisions in the app and handle overlap between Back and a path replacement on the native surface. The [brief](navigation.md) describes the intended behavior. The probes exercise a single stack with mounted content. A separate [registration check](https://github.com/AdamEssenmacher/oahu/pull/686) is under review. No routing library or C# API is required by these fixtures.

## One swipe can remove the wrong screen

1. Start a swipe on reviews in `[catalog, product, reviews]`.
2. During the swipe, install `[catalog, cart, checkout]`.
3. Complete the original swipe. A callback can now carry the **new** revision and ask to go Back, or report the apparently valid prefix `[catalog, cart]`.

The same message could come from an intentional swipe on checkout. The [C# coordinator](https://github.com/AdamEssenmacher/oahu/pull/681) demonstrates that it would close checkout in either case. Another equality check or a second read of the current revision cannot recover which screen the gesture began on.

Where the toolkit exposes the interaction, keep the applied path and its revision stable during the gesture. Stage the newest application snapshot separately. Handle completion or cancellation once, then apply the newest pending input on a safe UI turn. Check that the surface is still attached and the pending revision is still current. A superseded Back request cannot pop the replacement. If the user already changed the old surface, reconcile it to the owner's latest decision. Never send a programmatic echo back through that loop.

## Evidence by surface

The [SwiftUI](https://github.com/AdamEssenmacher/oahu/pull/683), [UIKit](https://github.com/AdamEssenmacher/oahu/pull/682) and [Compose](https://github.com/AdamEssenmacher/oahu/pull/684) probes include reproduction steps and trace excerpts. In the table, `abc` means the ordered visits `[a,b,c]` with `a` at the root. UIKit startup replacements also ran on 17.5. Its interactive findings below are limited to 27.2.

These observations cover the listed simulator and emulator runs. The native fixtures use Oahu mounts with local models. The C# fixture separately exercises a generated exporter with stand-in mounts. The experiments do not yet run through a packaged C# host.

| Exercise | SwiftUI, iOS 17.5 and 27.2 | UIKit, iOS 27.2 | Compose, Android API 36 |
| --- | --- | --- | --- |
| Programmatic replacement | `abc → axy` produced no user pop. | The same top in `abc → axc` produced no display callbacks. An animated replacement exposed transient `caxy` before `axy`. | No Back request on replacement. The next Back reached `x`. |
| End a gesture | A short drag produced no setter. A completed drag produced one. | Cancellation returned to `c`. A completed pop reported the remaining stack. | Cancellation previewed `b` without a request. Completion called Back. |
| Back menu | A single press, slide and release to root produced one setter. | One observation for two removed entries. | No equivalent menu tested. |
| Replace during Back | On 17.5 the old swipe popped the new `y`. The same timing kept `y` on 27.2. | For `abc → aby`, a nested callback exposed `ab` tagged with the new revision. | With Navigation 3 1.2.1, the pending gesture reached the new Back callback and popped `y`. |
| Hold the replacement | Resetting stack identity kept the target in one overlap on 17.5 but erased retained drafts on both versions. | Waiting for transition completion protected the replacement on finish and cancellation. Drain once even if completion is reported twice. | Waiting for the navigation event dispatcher to return to idle and posting the update preserved `y`. |
| Unsaved edits | Treat as observation-only. Reassertion can visibly return to a screen after it has left. | Changing the Back item alone allowed a bypass after the top changed. Hiding the bar blocked the tested shortcuts at a cost to the UI. | Refusing Back kept the editor but still allowed a preview. |
| Synchronous feedback | The fixture wrote the next snapshot inside the setter. | A delegate callback can occur inside controller installation. Suppress nested echoes. | The state changed before Back returned. Composition followed later. |

### What survives

- **Visits and registrations.** A stable key identifies a visit. Compose retained a stale ID when the entry captured it at construction. Reading the current registration inside entry content allowed a new mount to replace it without losing the edit.
- **Android saved state.** The Navigation 3 decorator and the mount's own holder restored the top edit on activity recreation. After process death all three visits recovered their edits under fresh registrations. Each test payload appeared once in the captured bundle. This covers the tested values and versions only.
- **Release.** SwiftUI showed an outgoing mount beside its replacement after close on 27.2. Compose drew both already resolved visits after closing them while a replacement was pending. UIKit recorded disappearance after close, which alone cannot prove visual continuity. That evidence does not guarantee that a new placement of an old ID will work while a replacement is queued. The second replacement experiment below reproduced a blank destination with a retired ID.
- **Model delivery.** A generated exporter delivered the revised snapshot between call and return. One multi-entry observation produced one delivery. The same entries with a fresh revision also reached the sink. Neither receipt nor a timer establishes that the view hierarchy adopted a path.

## What changed after the second round

**Keep a single pending input per attachment.** UIKit on 27.2 held `abc` through a swipe while `aby` and then `axz` arrived. Completion and cancellation both installed only `axz`. Replacing the controller before the scheduled update discarded the old work. A following Back reached `ax`. On Compose, two Back requests before the new path was installed both carried the old revision. Activity recreation restored the newest path with fresh registrations and discarded the old callback.

**Compare registrations even for retained keys.** In `abc → axy → aby`, the first change retired `b`. The surface skipped the intermediate path. Reusing the old registration for the apparently retained key left a blank destination when the user went Back from `y`. Updating the slot with a fresh registration before installing the final path rendered `b`. The repeated-update cases ran on Navigation 3 UI 1.2.1 and 1.2.2 on API 36. The original process-death exercise used 1.2.1.

**Do not repair a gesture collision by resetting SwiftUI identity.** On both simulators the normal replacement preserved local edits on the root and a retained visit. Resetting the stack cleared both drafts even though their mounts were still registered. An explicit late binding write was rejected by attachment identity. That test alone cannot tell which binding a real gesture will call. The same fixture used `OahuKey` to keep the two spellings of é distinct, matching the C# wire tests.

**Decline a general guard.** Starting on `abc` with `b` guarded, UIKit allowed a requested step to `b`. It then exposed a stock Back item alongside the replacement. Tapping it bypassed the denial. Hiding the entire bar and disabling both recognizers prevented the tested bypass. The custom button, simulated Escape and direct accessibility escape callback each allowed the first step and refused the second. This sacrifices the standard toolbar. Actual VoiceOver dispatch, `Command-[` and hardware keyboards remain unverified. Compose refused Back on the guarded top after replacement but still allowed predictive preview. Do not equate refusal with hiding the previous screen.

**Use a narrow registration check.** Both native libraries hide their resolvers. The proposed `OahuMounts.isRegistered(id)` lets external helpers validate without taking a reference to the view. The Android smoke app now uses the check instead of reflecting into its registry in that draft. Its .NET host mounted a child by delegate and verified that unregistering inside a native call precedes deferred teardown. The check applies only at the instant of lookup.

**Keep construction in the host.** The [catalog consumer](https://github.com/AdamEssenmacher/oahu/pull/681) takes a typed function. Android already supplies that shape. Revisit a new shared factory only if another consumer identifies a gap. Registration loss during assembly, a guarded menu bypass and superseded requests have separate C# regression cases. A recovery publication cannot reverse the visual effects of a dismissal.

## Remaining limits

Run the same sequences through generated models on both packaged hosts. Include physical devices, keyboard and accessibility exits, layout changes, another update or gesture between completion and scheduled work, and fresh placement after registration loss. Verify failures cause a visible rejection to the owner without recursively retrying the same snapshot. The observations cover one surface and do not establish behavior of nested dispatchers or a general presentation acknowledgement.

## Proposed implementation sequence

The [tracking issue](https://github.com/AdamEssenmacher/oahu/issues/676) is independent of the original preview gates. Keep the work in small changes with local tests and documentation for each.

| Step | Prerequisite and deliverable |
| --- | --- |
| N1 and N2 | Review the [platform probes](https://github.com/AdamEssenmacher/oahu/issues/677) and [consumer](https://github.com/AdamEssenmacher/oahu/issues/678) together. Reproduce the race before judging a mitigation. |
| N3 | Review the [helper design](navigation.md#first-native-helper-design) against the second round above. Limit coordination to dedicated surfaces that can isolate the gesture. Decline universal guards. |
| N4 | After review and the corresponding native runtime work, land one helper per platform with conformance tests. Start with a controller-backed iOS candidate for overlapping operations and a separate Navigation 3 adapter on Android. Keep a stock SwiftUI binding available for evaluation without promising it can enforce a guard. |
| N5 | After host milestones 11 and 17, verify typed mount functions, borrowed and owned lifetimes, generated lookup and trimming on both platforms. Confirm a common factory adds value before proposing one. |
| N6 | Exercise actual generated catalog apps with native ownership and with the small coordinator. Re-run the probes through the packaged hosts, including Android restoration, reentrant model publication and host replacement. |
| N7 | Verify a separate presenter against public packages, alongside clean consumers without a router. Update the architecture and release documentation only for guarantees the applications demonstrated. |

Keep routing, history and recovery policy in the consumer. The evidence supports native interaction coordination. It supplies no independent reason to add a transaction protocol, path stream, generator changes or router-specific exceptions.
