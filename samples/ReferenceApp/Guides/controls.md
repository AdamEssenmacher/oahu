# How do I bind controls that depend on one another?

[Run the app](../README.md#run-the-example) and choose **Explore → Dependent controls**. The example simulates an alert setting. It never asks the device for notification permission.

1. Turn on Alerts before choosing Allow alerts. The toggle should settle back to off and the dependent controls should stay hidden.
2. Tap Allow alerts, then turn on Alerts. The initial summary is **Daily · 50% · 1x**.
3. Choose Weekly and increment Plays. Drag Volume toward three quarters. The summary should follow in steps of five and show two plays.
4. Tap Lower maximum to 30%. The slider is now at the upper end of its shorter range. The summary should read **Weekly · 30% · 2x**.
5. Reset hides the controls and clears the simulated grant. Grant it again and turn alerts on. Verify the original daily summary and a maximum of 100%.

## Put the rules behind the editable

[Controls.cs](../Contracts/Controls.cs) uses an accept function for each constrained value. The toggle checks the current permission. The volume function receives a continuous proposal from the slider, rounds it and bounds it using the current maximum. The stepper and its managed source both bound the number of plays.

Changing a limit does not itself propose another volume. `LowerLimit` sets the limit and calls `Edit` with the current volume to apply the same rule again. Reset uses `Set` with known valid defaults. One derived state reads the four values to produce the summary.

## Let SwiftUI build the form

[ControlsViewModelScreen.swift](../iOS/Screens/Sources/Screens/ControlsViewModelScreen.swift) binds a Toggle, Picker, Slider and Stepper to the generated model. Reading `model.enabled` decides whether the dependent sections appear. The slider range comes from `model.limit`. SwiftUI handles the gesture and the layout. No second volume field or change listener is required.
