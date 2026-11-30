using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

/// <summary>
/// A loop on a thread of its own, with a state source bound to it, kept until disposed. Setting <see cref="Source"/>
/// on any other thread is a fault of that loop, and throws an <see cref="OahuFaultException"/> to the caller.
/// </summary>
internal sealed class ForeignLoop : IDisposable
{
    private readonly ManualResetEventSlim _ready = new();
    private readonly ManualResetEventSlim _done = new();
    private readonly Thread _thread;
    private LoopHarness? _harness;

    public ForeignLoop()
    {
        _thread = new Thread(() =>
        {
            _harness = new LoopHarness();
            using (Source.Subscribe(new RecordingObserver<int>()))
            {
                _ready.Set();
                _done.WaitHandle.WaitOne();
            }

            _harness.Dispose();
        })
        {
            // So that a test that never disposes this, such as a cancelled one, does not keep the process alive.
            IsBackground = true,
        };
        _thread.Start();
        _ready.Wait(TestContext.Current.CancellationToken);
    }

    public StateSource<int> Source { get; } = new(0);

    public LoopHarness Harness => _harness!;

    public void Dispose()
    {
        _done.Set();
        _thread.Join();
        _ready.Dispose();
        _done.Dispose();
    }
}
