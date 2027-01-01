# Text editing on macOS

An app that shows SwiftUI's text controls bound to a model, types into them, and checks what each shows and what the model holds. It is the macOS counterpart of the [iOS text-editing tests](../../swift/TextEditing), whose model, answers and stand-in exporter it uses: `Sources/TextEditing/Note.swift` is a link to theirs.

The controls are `TextField`, `TextField(axis: .vertical)`, `SecureField`, `TextEditor` and `.searchable`, called `field`, `vertical`, `secure`, `editor` and `search`. Each case opens a window of its own with one of them, bound through `OahuSettled` (`settled/…`) or straight to the model (`plain/…`).

## Run it

On a Mac with Xcode and Swift 6, from the repository root:

```sh
bash tests/macos/TextEditing/run.sh "$(mktemp -d)"
```

The script builds the app into the folder it is given, runs the cases, then the [measurements](#measurements). The app is not activated and takes neither the front nor the keyboard: its windows are transparent and let clicks through, so you can go on working. The two runs take about two minutes.

`run.sh --active` runs the cases a second time with the app active and its window key, as when a person types, and measures in that state. CI does. The app then receives what is typed at the Mac, so do this only on a machine nobody is using. No case needs it: every case runs in both states.

`build-app.sh` builds alone. The app's executable, `TextEditing.app/Contents/MacOS/TextEditing`, takes these arguments:

- `--list` prints the names of the cases.
- a name, or the start of one, runs the cases it matches: `settled/refused/field`, or `settled/refused` for two groups in every control. Several can be given.
- `--active` activates the app first.
- `--measure` measures instead of running cases.

It prints `PASS` or `FAIL` for each case. A `FAIL` says what was expected and what was seen, and the trace of the case follows: each key, change of the text storage, report from AppKit, set of the binding and edit of the model, with its time. `PASS macOS text editing` comes last, only if nothing failed. The run stops after ten failures.

## How it types

The app posts key events to itself, so it needs no permission. With a key window, `NSApplication` sends a key event there as it does a typed one. An app that is not active has no key window, and `NSApplication` then drops the event (measured on macOS 27.2), so the harness's application sends it to the window itself. From the window on the way is the same: the text view, its input context, `insertText`, the change of the text storage, AppKit's reports and SwiftUI's sets of the binding. A composition is made by calling `setMarkedText` and `insertText` on the text view, and a paste by having it read a pasteboard of the harness's own, so your clipboard is neither read nor changed.

Keys follow each other in one of three ways: each once the control has settled, 5 ms apart, or all in one main-queue turn. Some cases place a key or a paste where typing seldom does: `a-key-…-is-released` and `a-paste-…-is-released` block the main thread until the release of a hold and the key or paste are both due, so the main queue runs them in that order and SwiftUI looks at nothing in between, and `a-key-as-a-refusal-is-written` sends the key in the turn after SwiftUI wrote the settled value. A wait for something that must happen ends after 15 seconds, and a state that must last is watched for 300 ms. No case checks how long something took.

## What the cases check

The numbers are the promises that the iOS tests list at the top of [their file](../../swift/TextEditing/TextEditingUITests/TextEditingUITests.swift). A case runs in all five controls unless the table says otherwise. "Shows" is said of the focused control, and includes the caret, at the end unless the table says otherwise.

| Case, after `settled/` | Promise | Checks |
|---|---|---|
| `accepted-in-the-middle` | 1 | "b" typed into "a\|c" and accepted leaves the caret after the "b" |
| `slow-answer-in-one-turn` | 1 | four keys in one turn, each accepted after 40 ms, are all kept |
| `accepted-composition` | 1, 4 | marked text stays marked, and what is committed is accepted; not `secure`, which held no marked text on macOS 27.2 |
| `composition-after-an-uppercased-key` | 2, 4 | text marked as soon as the settled value of the key before it shows stays marked, only what is committed is proposed, and the caret is after it; not `secure` |
| `uppercased` | 2 | "ab" shows "AB" |
| `refused` | 2 | "a1b" with digits refused shows "ab" |
| `cut` | 2 | "ef" after "abcd", cut to five characters, shows "abcde" |
| `refused-backspace` | 2 | a refused backspace shows the text as it was |
| `left-inside-a-hold` | 2 | a control left right after the key shows the settled value |
| `uppercased-in-the-middle` | 2 | "b" typed into "A\|C" shows "ABC", the caret after the "B" |
| `refused-in-the-middle` | 2 | "1" typed into "a\|b" and refused leaves the caret between the letters |
| `refused-backspace-in-the-middle` | 2 | a refused backspace puts the caret back after the character |
| `cut-at-the-end` | 2 | "f" typed into "ab\|cde", cut to five characters, leaves the caret after the "f" |
| `dollar-added`, `dollar-added-before-the-caret` | 2 | "1" settled as "$1" leaves the caret after the "1", and "1\|3" settled as "$13" between the digits |
| `selection-kept` | 2 | two characters selected inside a hold are the ones selected after it |
| `return-inside-a-hold` | 2 | the text Return selected right after a key is selected still once the settled value shows, and the next key replaces it; not `editor`, where Return breaks the line |
| `return-inside-a-hold-dollar-added` | 2 | "1" and Return, settled as "$1", leave the "1" selected and not the "$", which the user did not select; not `editor` |
| `left-for-another-field-inside-a-hold` | 2 | the settled value of the field left does not move the selection in the one gone to, though one text view edits both; `field` only |
| `refused-in-one-turn`, `refused-5-ms-apart` | 2 | "a1b2c3d4" typed fast with digits refused shows "abcd": no letter is lost |
| `uppercased-in-one-turn`, `uppercased-5-ms-apart` | 2 | "abcdefgh" typed fast shows "ABCDEFGH" |
| `uppercased-in-the-middle-5-ms-apart`, `refused-in-the-middle-5-ms-apart` | 2 | the same keys typed between two letters keep every letter and the caret |
| `a-key-as-a-refusal-is-released`, `a-key-as-an-uppercased-text-is-released` | 2 | a key that comes after a hold ended and before SwiftUI wrote the settled value is made to that value, and the caret is after it |
| `a-key-over-all-the-text-as-it-is-released` | 2 | a key typed over the whole text then, which makes the very text SwiftUI is about to write, has the caret after it, and the next key does not replace it |
| `a-paste-over-all-the-text-as-it-is-released` | 2 | so has a paste of that text over the whole text |
| `a-key-as-a-refusal-is-written` | 2 | a key that comes right after that write is made to the settled value too |
| `changed-by-the-view-model` | 3 | a change of the view model's own shows while editing, and typing goes on from it |
| `one-edit-per-key`, `one-edit-per-key-in-one-turn` | 5 | three keys are three edits; sets of the text from before a key, which SwiftUI makes as some controls take focus, are not counted |
| `retried-after-a-refusal` | 5 | the same key typed again after a refusal is proposed again |
| `styled-by-the-settled-value` | 6 | a `foregroundStyle` that reads the settled value is drawn while editing |

`styled-by-the-settled-value` checks what the user sees and not how it comes about: `OahuSettled` asks for no read after an accepted edit on macOS, as it does on iOS, and on macOS 27.2 the case passed without one, also with the style on the wrapper. It is the check that no other version needs the read. The color it looks at is the text storage's.

The cases after `plain/` have names that start with `platform-` and check nothing of the library. They record what SwiftUI does with a control bound straight to the model, which is why `OahuSettled` exists: `field`, `vertical` and `secure` go on showing the typed text while the model holds another, a refused key stays there and in `search` and takes the letters after it with it, while `editor` shows the settled value by itself, and so does `search` where the model's value changed. They were measured on macOS 27.2. On another major version of macOS an outcome that differs is printed as `DIFFERS`, with its trace, and does not fail the run.

## Measurements

`--measure` prints facts about the platform that the design of text editing on macOS depends on, so that the CI log has them for each macOS version. It checks nothing, and ends with `Measured.` For each control it prints:

- the classes of the first responder, its text storage and its delegate. The private names in them are printed and never compared;
- the order of the change of the text storage, `NSText.didChangeNotification`, `NSControl.textDidChangeNotification` and the sets of the binding, for the first and the second key after the focus;
- how SwiftUI writes a settled value into the focused control: the processing of the text storage with the Objective-C methods it came through, the setters called, and, in a second run, what key-value observing reports; and where the caret is after it. A method that ends by calling another can be missing from the first list, as `setString:` is for `editor`; the setters show it;
- the setters called for a change of the view model while the control has no focus;
- the time from a key to the settled value in the control, for ten keys typed slowly and for the last of ten typed 10 ms apart, or `never`. With `OahuSettled` about 100 ms, where others take less than 30, says that the control did not take the first release and showed the value at the second: the hold is then too short for that version of macOS.

Then it prints whether two fields of a window, and fields of two windows, are edited by one text view.

## CI

The jobs `Test text editing on macOS 15`, `26` and `27` run `run.sh --active` on `main` and on a pull request that is not a draft, when `src/swift/`, this folder, the linked file, `run-smoke.sh`, the CI workflow or the scripts in `tests/ci/` changed, and when the workflow is started by hand. No hosted image has macOS 14, the oldest macOS the library supports, so nothing here covers it.

## What it does not check

These are known to be wrong with `OahuSettled` on macOS. The changes that correct them add their cases here:

- a settled value that shows while the control composes, or a change of the view model then, ends the composition;
- Undo brings back the typed text, which is proposed and settled again, so the user never gets behind it (all but `editor`).

Not covered at all: a real input method, dictation, autocorrection, focus given by a click or by `@FocusState`, rows of a `List`, sheets, an edit in one window while another is key, the Paste command, and a paste other than the one above.
