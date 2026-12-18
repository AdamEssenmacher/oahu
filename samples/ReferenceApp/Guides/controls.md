# How do I bind controls that depend on one another?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example) and choose **Explore → Dependent controls**. The example simulates an alert setting. It never asks the device for notification permission.

1. Turn on Alerts before choosing Allow alerts. The toggle should settle back to off and the dependent controls should stay hidden.
2. Tap Allow alerts, then turn on Alerts. The initial summary is **Daily · 50% · 1x**.
3. Choose Weekly and increment Plays. Drag Volume toward three quarters. The summary should follow in steps of five and show two plays.
4. Tap Lower maximum to 30%. The slider is now at the upper end of its shorter range. The summary should read **Weekly · 30% · 2x**.
5. Reset hides the controls and clears the simulated grant. Grant it again and turn alerts on. Verify the original daily summary and a maximum of 100%.

## Put the rules behind the editable

[Controls.cs](../Shared/Examples/Controls.cs) uses an accept function for each constrained value. The toggle checks the current permission. The volume function receives a continuous proposal from the slider, rounds it and bounds it using the current maximum. The stepper and its managed source both bound the number of plays.

Changing a limit does not itself propose another volume. `LowerLimit` sets the limit and calls `Edit` with the current volume to apply the same rule again. Reset uses `Set` with known valid defaults. One derived state reads the four values to produce the summary.

## Let SwiftUI build the form

[ControlsViewModelScreen.swift](../iOS/Screens/Sources/Screens/ControlsViewModelScreen.swift) binds a Toggle, Picker, Slider and Stepper to the generated model. Reading `model.enabled` decides whether the dependent sections appear. The slider range comes from `model.limit`. SwiftUI handles the gesture and the layout. No second volume field or change listener is required.

## Build the same form in Compose

[ControlsViewModelScreen.kt](../Android/Screens/src/main/kotlin/ControlsViewModelScreen.kt) makes the Alerts row a single switch. Leave it interactive before permission is granted. Tapping it proposes a change to `model.enabled`. C# refuses the proposal, so the switch stays off. **Allow alerts** grants permission without turning alerts on.

The segmented buttons set `model.frequency`. The minus and plus buttons change `model.repeats` and disable at one and five. The continuous Material slider converts between Compose’s `Float` and the generated property’s `Double`. Its range comes from `model.limit`. C# rounds the value and supplies the summary, so Compose needs no second copy of the settings.

After lowering the maximum, drag the slider to the middle. It should now read 15%. Switch Alerts off and back on. The choices survive while the controls are hidden. **Reset** clears them.
