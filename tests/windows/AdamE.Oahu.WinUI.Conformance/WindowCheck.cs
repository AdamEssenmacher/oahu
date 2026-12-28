using Microsoft.UI.Xaml.Automation.Peers;

namespace AdamE.Oahu.WinUI.Conformance;

internal sealed class WindowCheck(string result, bool fault)
{
    private readonly Exception _expected = new InvalidOperationException("Deliberate WinUI observer fault.");

    internal static WindowCheck? FromArguments()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length != 2 || args[1] is not ("--check" or "--fault"))
            return null;
        var result = Environment.GetEnvironmentVariable("OAHU_WINUI_RESULT")
            ?? throw new InvalidOperationException("Set OAHU_WINUI_RESULT to the result file.");
        return new WindowCheck(result, args[1] == "--fault");
    }

    internal void OnFault(Exception cause)
    {
        // Only the exact exception thrown by this process's observer counts. The runner also checks process death.
        File.WriteAllText(result, fault && ReferenceEquals(cause, _expected)
            ? $"FAULT {App.BuildName} observer"
            : $"FAIL unexpected fault {cause.GetType().Name}");
    }

    internal void Start(MainWindow first)
    {
        first.IncrementControl.Loaded += async (_, _) =>
        {
            try
            {
                await Task.Yield();
                Require(first.Deliveries == 1 && first.Displayed == "41", "initial replay");
                var clicked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                first.Incremented += () => clicked.TrySetResult(
                    first.Model.Count.Current == 42 && first.Deliveries == 1 && first.Displayed == "41");

                using var faultSubscription = fault ? first.Model.Count.Subscribe(new ThrowOnChange(_expected)) : null;
                new ButtonAutomationPeer(first.IncrementControl).Invoke();
                Require(await clicked.Task, "immediate model change and deferred label");
                await Task.Yield();
                Require(!fault, "the process survived the observer fault");
                Require(first.Deliveries == 2 && first.Displayed == "42", "label after delivery");

                // Keep the dispatcher alive and prove a real delivery occurred after the first window closed.
                var second = new MainWindow(first.Model);
                second.Activate();
                first.Close();
                second.Model.Increment();
                await Task.Yield();
                Require(second.Deliveries == 2 && second.Displayed == "43", "remaining window");
                Require(first.Deliveries == 2, "closed window still observing");
                File.WriteAllText(result, $"PASS {App.BuildName} replay click delivery close");
                second.Close();
            }
            catch (Exception error)
            {
                File.WriteAllText(result, $"FAIL {error}");
                Environment.Exit(1);
            }
        };
    }

    private static void Require(bool condition, string check)
    {
        if (!condition)
            throw new InvalidOperationException(check);
    }

    private sealed class ThrowOnChange(Exception error) : IObserver<int>
    {
        public void OnNext(int value)
        {
            if (value == 42)
                throw error;
        }

        public void OnError(Exception cause) => throw cause;
        public void OnCompleted() { }
    }
}
