# How do I settle typed text while a field has focus?

[Run the app](../README.md#run-the-example) and choose **Explore → Text editing**. Select **Uppercase**, type `abc` quickly in Title and tap Save immediately. The field, Managed and Saved should all read `ABC`. Select **Refuse** and try typing a fourth character twice. Both times the field should return to `ABC`. Tap **Replace from C#**. Title and Managed become `From C#`. Saved stays at `ABC` until the next save.

## Decide in the view model

In [Editing.cs](../Contracts/Editing.cs), an editable's accept function receives the current string and the proposal. Return the proposal to accept it, a transformed string to normalize it or the current string to refuse it. Changing the policy affects future proposals. The model can still set its own value directly with `_title.Set(...)`. Save reads `_title.Current`, so it sees the settled value even while the field is finishing an edit.

## Bind the actual control

[EditingViewModelScreen.swift](../iOS/Screens/Sources/Screens/EditingViewModelScreen.swift) uses `@Bindable` with the generated model. Pass `$model.title` to `OahuSettled` and give its closure's binding to the field. Use a regular binding for the policy picker. The Managed label reads the generated model. The Saved label shows an independent snapshot taken by C#.

The managed decision is synchronous. The field can briefly show proposed text while typing. When the answer differs, the wrapper waits for a pause before showing it. Accepted edits preserve the caret. Avoid writing the displayed value back from an extra `onChange` handler.

## Try the other input paths

- With **Accept**, enter `ac`, move the caret between the letters and paste `b`. Verify `abc` and the caret immediately after the insertion.
- Try Notes with a multiline paste under **Uppercase**. Check that line breaks survive. With **Refuse**, try deleting a line.
- With **Uppercase**, open Search and type `map` in one burst. The native search field and Query should show `MAP`. Only Pocket map remains. The wrapper encloses the view that applies `searchable`.
- On a keyboard with composition, begin composing in Title. Check that marked text survives until commit. Compare the field and Managed after committing.
