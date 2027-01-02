# Tests of the Terminal.Gui host

The tests of [`AdamE.Oahu.TerminalGui`](../../src/terminal/AdamE.Oahu.TerminalGui) are three projects of the solution. They run with `dotnet test Oahu.slnx -c Release` on Linux, macOS and Windows, and need no terminal.

- [`AdamE.Oahu.TerminalGui.Tests`](AdamE.Oahu.TerminalGui.Tests) sees the host's internals. It runs the passes of the host's queue by hand, where Terminal.Gui's main loop would run them at the start of each iteration, and covers the dispatcher, the synchronization context, the sinks, mounts and leases, grouped observations, the list source and the text attachment.
- [`AdamE.Oahu.TerminalGui.Conformance`](AdamE.Oahu.TerminalGui.Conformance) uses the public API only, as an app does. Each test runs a real Terminal.Gui application on a UI thread of its own. The library's ansi driver draws to memory when the environment variable `DisableRealDriverIO` is set, so the tests inject keys and read the screen as text through [`Headless`](AdamE.Oahu.TerminalGui.Conformance/Headless.cs). These tests also pin what the host relies on in the library: that its own context runs a post at once on the UI thread, and that its main loop reaches a worker's post with no input.
- [`AdamE.Oahu.TerminalGui.FaultProbe`](AdamE.Oahu.TerminalGui.FaultProbe) is not a test project. A fault ends the process it happens in, so the conformance tests start this app with the name of a scenario and read what it wrote and how it ended.

To run one project:

```sh
dotnet test --project tests/terminal/AdamE.Oahu.TerminalGui.Conformance -c Release
```

## The packaged sample in a pseudo-terminal

[`run-guide.sh`](run-guide.sh) does what the [first-screen guide](../../docs/getting-started-terminal.md) describes. It packs the core and the host, builds [`samples/FirstTerminal`](../../samples/FirstTerminal) from those packages outside the checkout, in Debug and from a Native AOT publish with warnings as errors, and hands each build to [`drive.py`](drive.py).

```sh
bash tests/terminal/run-guide.sh
```

The driver starts the app in a pseudo-terminal of 80 columns and 24 rows, so the app uses Terminal.Gui's real driver. It keeps a picture of the screen from what the app writes, presses the guide's keys, and checks the counter, the text field and the list after each. At the end it checks that the app left the alternate screen, stopped mouse reports and restored the terminal's modes. It needs `python3` and runs on Linux and macOS. The [workflow](../../.github/workflows/terminal.yml) runs it on Linux X64 and ARM64, and runs the tests above on Windows as well.

## A fault in a pseudo-terminal

The same driver starts the fault probe in a pseudo-terminal, once for a fault on the UI thread, once for one on a worker, and once for one on a worker whose fault handler takes most of a second while the app draws in every iteration.

```sh
dotnet build tests/terminal/AdamE.Oahu.TerminalGui.FaultProbe -c Release
python3 -I tests/terminal/drive.py --fault dotnet \
    tests/terminal/AdamE.Oahu.TerminalGui.FaultProbe/bin/Release/net11.0/AdamE.Oahu.TerminalGui.FaultProbe.dll
```

For each it checks that the process ended with the abort of a fail-fast, and that the host first left the alternate screen, stopped mouse reports and showed the cursor. It also checks that the app drew nothing after that, so the fault handler's lines stay on the screen the shell has back. Expect three `PASS` lines. It does not check the terminal's input mode, which a fault leaves raw: see milestone 60 of the [roadmap](../../docs/roadmap.md).
