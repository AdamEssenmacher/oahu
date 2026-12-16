# Android reference app acceptance

[Build and launch the packed consumer](../../../samples/ReferenceApp/README.md#run-on-android), then run the three Python checks with the serial of the same unlocked emulator. Each check restarts the app. The editing check uses Android input events and reads the installed app's accessibility tree. Keep the emulator's hardware keyboard enabled so the controls fit above the keyboard.

| Example | Check | Expected behavior |
| --- | --- | --- |
| [Counter](../../../samples/ReferenceApp/Guides/counter.md) | [check_counter.py](check_counter.py) | Increment from 41 to 42, leave and return at 42, then reset to 41. |
| [Text editing](../../../samples/ReferenceApp/Guides/editing.md) | [check_editing.py](check_editing.py) | Save immediately after typing, refuse edits, replace from C#, insert within a title, save from the keyboard, edit multiline notes and filter with a settled query. |
| [Password form](../../../samples/ReferenceApp/Guides/password.md) | [check_password.py](check_password.py) | Check focus, matching, visibility controls, Submit, Reset and clearing across visits. |

## December 16, 2026 · API 36 · arm64

The isolated Release build restored the following locally packed archives byte for byte. On the Pixel emulator, typing `abc` under Uppercase and immediately tapping Save showed `ABC` in the field and both labels. Two refused edits left it intact. Replace from C# changed the field and managed label while Saved stayed at `ABC`. In Accept, typing in the middle preserved the insertion position and Enter saved the title.

Notes kept two uppercase lines and refused a deletion. Typing `map` under Uppercase showed `MAP` in the search field and Query, leaving only Pocket map. Closing and reopening preserved the fields and query. Android Back returned to the editor.

Clipboard paste, real input method composition and accessibility-size layouts need separate hands-on checks.

```text
ab1c8aa6831909601a2eda65e69ef8f80edeb358f2aa928c09a2dd6642bc99cc  AdamE.Oahu.0.0.0-local.nupkg
d6d5fd040f9bcb46554a5bd89d6be671700defdeb3a2b122623a6551bef9aecb  AdamE.Oahu.Android.0.0.0-local.nupkg
6c9e17bf8378385ff598c4604ff79b0421aaec19545ea708df330b5fc02b9a2a  AdamE.Oahu.Build.0.0.0-local.nupkg
```

## Password form · December 16, 2026 · API 36 · arm64

The Pixel emulator ran the isolated Release APK built from the archives below. Next moved focus to confirmation. Incomplete and equal-length mismatched confirmations kept Submit disabled. Correcting the last character enabled it. Done cleared focus without submitting. Show and Hide preserved the match. Submitting while revealed, resetting one entry and leaving with two matching entries each returned the form to empty fields, disabled buttons and Show password.

The test inspects focus, secure field semantics, button states and the visibility toggle label. It does not inspect rendered characters. Verify masking and password manager AutoFill separately with disposable input. Keep field contents, UI dumps, screenshots and recordings out of acceptance artifacts.

```text
57e81deab49c5f88a32e849aad99089f2f6cfebdadcfa826bb1a4882253f47a7  AdamE.Oahu.0.0.0-local.nupkg
b4e5f0ba46daf4a8ea801c1bb0c691a7a78a00d6050349cd04e1fd3fd08a25c8  AdamE.Oahu.Android.0.0.0-local.nupkg
48dd5a9edc68b64fb2a40e4c2253b5c2db0a955bdf91c6cfffe945b693308973  AdamE.Oahu.Build.0.0.0-local.nupkg
```
