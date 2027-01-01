# Tests of the Terminal.Gui host

The tests of [`AdamE.Oahu.TerminalGui`](../../src/terminal/AdamE.Oahu.TerminalGui) are three projects of the solution. They run with `dotnet test Oahu.slnx -c Release` on Linux, macOS and Windows, and need no terminal.

- [`AdamE.Oahu.TerminalGui.Tests`](AdamE.Oahu.TerminalGui.Tests) sees the host's internals. It runs the passes of the host's queue by hand, where Terminal.Gui's main loop would run them at the start of each iteration, and covers the dispatcher, the synchronization context, the sinks, mounts and leases, grouped observations, the list source and the text attachment.
- [`AdamE.Oahu.TerminalGui.Conformance`](AdamE.Oahu.TerminalGui.Conformance) uses the public API only, as an app does. Each test runs a real Terminal.Gui application on a UI thread of its own. The library's ansi driver draws to memory when the environment variable `DisableRealDriverIO` is set, so the tests inject keys and read the screen as text through [`Headless`](AdamE.Oahu.TerminalGui.Conformance/Headless.cs). These tests also pin what the host relies on in the library: that its own context runs a post at once on the UI thread, and that its main loop reaches a worker's post with no input.
- [`AdamE.Oahu.TerminalGui.FaultProbe`](AdamE.Oahu.TerminalGui.FaultProbe) is not a test project. A fault ends the process it happens in, so the conformance tests start this app with the name of a scenario and read what it wrote and how it ended.

To run one project:

```sh
dotnet test --project tests/terminal/AdamE.Oahu.TerminalGui.Conformance -c Release
```
