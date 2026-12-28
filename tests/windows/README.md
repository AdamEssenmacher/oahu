# Check the WinUI loop host

The experimental [WinUI 3 host](../../src/windows/AdamE.Oahu.WinUI) targets .NET 11 and Windows 11 24H2
(build 26100) or later. It builds in `Oahu.slnx` on every platform. Use a project reference while the
[Windows milestones](../../docs/roadmap.md#windows) are in progress.

Call `OahuScreens.Initialize()` in `App.OnLaunched` before creating view models. Each UI thread has one
loop. Windows on that thread share it. Close a window's subscriptions when it closes and leave the loop
running for other windows. The host uses WinUI's dispatch queue and requires its
`DispatcherQueueSynchronizationContext`, which the standard WinUI startup code installs.

A call with `OahuHostOptions` must be the first call on that thread. A later parameterless call is harmless.
The loop reports failures and fatal faults to the Windows debugger by default. A fatal fault ends the
process on the thread that raised it, including during shutdown. A view that calls a contract directly
handles its own exceptions and awaits its tasks.

## On any development machine

Run the real Oahu loop with a queue that the tests can advance or close by hand.

```sh
dotnet test --project tests/windows/AdamE.Oahu.WinUI.Tests -c Release
```

The tests cover ordered UI and worker posts, deferred delivery, failure reporting, an observer that throws
and a worker reporting a fault after the dispatcher refuses a post.

## On Windows

From the repository root on the Windows machine, including a Windows 11 Arm64 guest in UTM, run

```powershell
dotnet run --project tests/windows/AdamE.Oahu.WinUI.DispatcherProbe -c Release
```

The [probe](AdamE.Oahu.WinUI.DispatcherProbe/Program.cs) runs its own Windows App SDK event loop on the
calling thread. It needs no window or interactive desktop. It checks initialization, a change delivered
after the caller returns, resumption on the same thread after an await and a change during shutdown.
Expect a line beginning with `PASS WinUI` and exit code zero. A hung probe fails after 30 seconds.
The Windows build job runs this separately from the portable tests.

## Repeating the check in UTM

The Windows 11 Arm64 test guest used UTM 5.0.9 with four virtual CPUs, 8 GiB of memory, the hypervisor
enabled and the default QEMU machine properties. The Release probe passed on five consecutive cold
starts. With eight virtual CPUs this guest repeatedly stalled at Windows Boot Manager. If that happens,
stop the guest and try four cores under **System → CPU Cores**.

Check `dotnet --version` from the checkout so that the SDK is selected against [global.json](../../global.json).
After the first successful Release run, shut Windows down fully, start the guest again and repeat the
probe with the same build.

```powershell
dotnet run --project tests/windows/AdamE.Oahu.WinUI.DispatcherProbe -c Release --no-build
```

Count a cold start as successful only when the guest boots and the probe prints its pass line and exits
with code zero. UTM can report a running VM while the firmware is still on the boot screen.
