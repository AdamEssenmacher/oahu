# How do I validate two secure fields?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example) and open **Explore → Password form**. Use synthetic text only. This form demonstrates matching two entries. It creates no account and sends nothing to a server.

1. Type `abc` in Password and press Next. The confirmation field receives focus.
2. Type `ab`. Submit stays disabled. Add `c` and Submit becomes available. Press Done to leave the field without submitting.
3. Show and hide the first entry. Both controls bind to the same editable, so the match should survive.
4. Submit. Both fields clear and the first field is secure again. Try Reset with just one entry, or leave the screen and return.

## Share the decision

[PasswordForm.cs](../Shared/Examples/PasswordForm.cs) exposes two editable strings. `OahuState.Derive` computes whether they match and are nonempty. The action rechecks that decision before clearing the fields. Reset is available while either value is nonempty. No status label needs to display the underlying values.

## Keep focus and visibility local

[PasswordFormViewModelScreen.swift](../iOS/Screens/Sources/Screens/PasswordFormViewModelScreen.swift) uses SwiftUI focus to move between fields and local state to choose between a secure field and a text field. Both receive the binding from `OahuSettled`. The confirmation field always stays secure.

[PasswordFormViewModelScreen.kt](../Android/Screens/src/main/kotlin/PasswordFormViewModelScreen.kt) passes each editable’s `rememberOahuTextFieldState` state and input transformation to a Material `OutlinedSecureTextField`. The Next action requests focus on confirmation. Done clears focus. The Show button changes only the first field’s `TextObfuscationMode`. Compose remembers visibility for this visit, and both buttons take their enabled state directly from C#.

The gallery retains the model between visits. SwiftUI calls `reset()` on disappearance, including tab switches. Compose calls it from `DisposableEffect` when the form leaves composition. Return to Explore with the password visible and reopen the form to check that both entries are empty and hidden.

The values cross the seam as strings. Clearing the form is a UI reset and gives no guarantee of erasing string copies from memory. For flows where shared code only needs the outcome, keep the input native and pass back the result.

## Keep the secure fields distinguishable

The iOS confirmation prompt reads Confirm to fit large text. Its accessibility label remains Confirm password. On both platforms, check that Show password affects only the first entry and that an empty form still exposes Submit as disabled. Use sample text when testing with a screen reader.
