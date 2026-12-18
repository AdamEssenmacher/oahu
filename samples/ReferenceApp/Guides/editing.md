# How do I settle typed text while a field has focus?

[Run on Android](../README.md#run-on-android) or [run on iOS](../README.md#run-the-example) and choose **Explore → Text editing**. Select **Uppercase**, type `abc` quickly in Title and tap Save immediately. The field, Managed and Saved should all read `ABC`. Select **Refuse** and try typing a fourth character twice. Both times the field should return to `ABC`. Tap **Replace from C#**. Title and Managed become `From C#`. Saved stays at `ABC` until the next save.

## Keep the key after a refused edit

Start with an empty Title, choose **Letters** and type `ab1c` in one burst. Tap Save. The field, Managed and Saved should all read `abc`. The model refuses the proposal containing a digit. The following letter still reaches the accepted text. A paste is one proposal, so pasting the same four characters refuses the entire paste.

Try the same edit between two letters. Switch to **Refuse**, press Backspace twice, switch to **Accept** and type a letter. The two refused deletions should leave the insertion point in place. On Android, the [editing check](../../../tests/android/ReferenceApp/check_editing.py) verifies the caret by reading the resulting text.

## Decide in the view model

In [Editing.cs](../Shared/Examples/Editing.cs), an editable's accept function receives the current string and the proposal. Return the proposal to accept it, a transformed string to normalize it or the current string to refuse it. Changing the policy affects future proposals. The model can still set its own value directly with `_title.Set(...)`. Save reads `_title.Current`, so it sees the settled value even while the field is finishing an edit.

## Bind a SwiftUI control

[EditingViewModelScreen.swift](../iOS/Screens/Sources/Screens/EditingViewModelScreen.swift) uses `@Bindable` with the generated model. Pass `$model.title` to `OahuSettled` and give its closure's binding to the field. Use a regular binding for the policy picker. The Managed label reads the generated model. The Saved label shows an independent snapshot taken by C#.

The managed decision is synchronous. The field can briefly show proposed text while typing. The wrapper reconciles the displayed text after a short pause and applies intervening edits to the settled value. Accepted edits preserve the caret. Avoid writing the displayed value back from an extra `onChange` handler.

## Bind a Compose field

[EditingViewModelScreen.kt](../Android/Screens/src/main/kotlin/EditingViewModelScreen.kt) uses one `rememberOahuTextFieldState` per editable. Give the Material field both the remembered state and its input transformation.

```kotlin
val title = rememberOahuTextFieldState(model::title)
OutlinedTextField(
    state = title.state,
    inputTransformation = title.inputTransformation,
    label = { Text("Title") },
)
```

The transformation proposes each edit to C# and applies the settled text within the same edit. The binding also follows changes from C#, including **Replace from C#**. Keep the managed and saved labels bound to `model.title` and `model.savedTitle` so you can compare them with the visible field.

The sample makes Title single-line. Both the keyboard's **Done** action and **Save** call `model.save()`. Notes accepts line breaks and grows from two to five lines. Search has its own editable and filters the three examples using the settled `model.query`. Choose **Close search** or use Android Back after dismissing the keyboard. Reopening Search shows the same query while the gallery owns the model.

## Try the other input paths

- With **Accept**, enter `ac`, move the caret between the letters and paste `b`. Verify `abc` and the caret immediately after the insertion.
- Try Notes with a multiline paste under **Uppercase**. Check that line breaks survive. With **Refuse**, try deleting a line.
- With **Uppercase**, open Search and type `map` in one burst. The native search field and Query should show `MAP`. Only Pocket map remains. On iOS the wrapper encloses the view that applies `searchable`.
- On a keyboard with composition, begin composing in Title. Check that marked text survives until commit. Compare the field and Managed after committing.

## Let the native controls wrap

SwiftUI gives Save and Replace from C# separate rows at every text size so the labels can wrap without changing the actions. At accessibility sizes the policy menu replaces the segmented control. The [picker](../iOS/Screens/Sources/Screens/GalleryViewModelScreen.swift) takes the same binding in both layouts. In Compose, a FlowRow wraps the policy chips between words. Every chip reads its checked state from the same policy, so changing the layout needs no extra state in C#.

## Diagnose a failed search check

The example’s optional delivery observers are for the [iOS](../../../tests/ios/ReferenceApp/acceptance.md) and [Android](../../../tests/android/ReferenceApp/acceptance.md) acceptance harnesses. In your own search field, pass the binding straight to `OahuSettled` or use the Compose field’s `inputTransformation` directly. A repeated letter is valid user input. Leave it intact when diagnosing a keyboard timeout.
