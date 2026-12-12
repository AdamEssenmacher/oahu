# Navigation probe findings and implementation order

**Recommendation for review.** Keep navigation decisions in the app and handle overlap between Back and a path replacement on the native surface. The [brief](navigation.md) describes the intended behavior. The probes exercise a single stack with mounted content. No production API or package dependency has been added.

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
| Hold the replacement | Resetting stack identity kept the target in one verified overlap on 17.5. Test for lost view state, focus and transition continuity. | Waiting for transition completion protected the replacement on finish and cancellation. Drain once even if completion is reported twice. | Waiting for the navigation event dispatcher to return to idle and posting the update preserved `y`. |
| Unsaved edits | Treat as observation-only. Reassertion can visibly return to a screen after it has left. | Replacing the Back button and disabling both recognizers blocked the tested exits. This was a surface-wide toggle. | Refusing Back kept the editor but still allowed a preview. |
| Synchronous feedback | The fixture wrote the next snapshot inside the setter. | A delegate callback can occur inside controller installation. Suppress nested echoes. | The state changed before Back returned. Composition followed later. |

### What survives

- **Visits and registrations.** A stable key identifies a visit. Compose retained a stale ID when the entry captured it at construction. Reading the current registration inside entry content allowed a new mount to replace it without losing the edit.
- **Android saved state.** The Navigation 3 decorator and the mount's own holder restored the top edit on activity recreation. After process death all three visits recovered their edits under fresh registrations. Each test payload appeared once in the captured bundle. This covers the tested values and versions only.
- **Release.** SwiftUI showed an outgoing mount beside its replacement after close on 27.2. Compose drew both already resolved visits after closing them while a replacement was pending. UIKit recorded disappearance after close, which alone cannot prove visual continuity. That evidence does not guarantee that a new placement of an old ID will work while a replacement is queued. In particular, stage `abc → axy → aby` before the queue drains. The early-close fixture retains the slot for `b` after closing it. Reusing that slot could resurrect a dead ID. Require a fresh registration for the returning visit or retain the original registration until installation. This sequence is a code review finding to reproduce.
- **Model delivery.** A generated exporter delivered the revised snapshot between call and return. One multi-entry observation produced one delivery. The same entries with a fresh revision also reached the sink. Neither receipt nor a timer establishes that the view hierarchy adopted a path.

## What the fixtures did not establish

- Native probes used ASCII keys. Compare composed and decomposed Unicode keys through the generated contracts and each native path. Swift's ordinary `String` equality can collapse distinct visits.
- The [Compose registry](../src/android/oahu-compose/src/main/kotlin/com/adamessenmacher/oahu/compose/abi/OahuMounts.kt) has an internal resolver. A separate library cannot use it to preflight registration. Test validation inside the base module with a public operation usable by any adapter, including a fresh check when installing queued input. Do not expose the registered view to solve a liveness check.
- No universal exit guard has been demonstrated. Include keyboard and accessibility actions and a menu crossing a guarded visit below the top. The one-step request in the brief cannot name a menu target.
- Repeat the Android cases on the release selected for shipping. The 1.2.1 results do not establish behavior on 1.2.2. Include physical devices and adaptive layout changes in end-to-end coverage.

## Proposed implementation sequence

The [tracking issue](https://github.com/AdamEssenmacher/oahu/issues/676) is independent of the original preview gates. Keep the work in small changes with local tests and documentation for each.

| Step | Prerequisite and deliverable |
| --- | --- |
| N1 and N2 | Review the [platform probes](https://github.com/AdamEssenmacher/oahu/issues/677) and [consumer](https://github.com/AdamEssenmacher/oahu/issues/678) together. Reproduce the race before judging a mitigation. |
| N3 | Decide which surfaces support guarded exits and simultaneous replacement. Test a second update while one is queued, detachment before drain, registration loss and a guard below the top. Verify a follow-up Back reaches the new owner. Document unsupported cases explicitly. |
| N4 | After review and the corresponding native runtime work, land one helper per platform with conformance tests. Start with a controller-backed iOS candidate for overlapping operations and a separate Navigation 3 adapter on Android. Keep a stock SwiftUI binding available for evaluation without promising it can enforce a guard. |
| N5 | After both host milestones 11 and 17, agree ownership with the host maintainers. Land the shared mount creation contract and test fixture, then each host implementation, then generated lookup and trimming checks. |
| N6 | Exercise actual generated catalog apps with native ownership and with the small coordinator. Re-run the probes through the packaged hosts, including Android restoration, reentrant model publication and host replacement. |
| N7 | Verify a separate presenter against public packages, alongside clean consumers without a router. Update the architecture and release documentation only for guarantees the applications demonstrated. |

Keep routing, history and recovery policy in the consumer. The evidence supports native interaction coordination. It supplies no independent reason to add a transaction protocol, path stream, generator changes or router-specific exceptions.
