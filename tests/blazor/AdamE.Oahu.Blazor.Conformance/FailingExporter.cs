using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Blazor.Conformance;

/// <summary>
/// A hand-written exporter of a contract whose one method throws. The loop reports failures only for an exporter's
/// calls, and the host opens no screen that would make one.
/// </summary>
internal sealed class FailingExporter() : OahuExporter("Probe", 1)
{
    protected override IDisposable? OpenStream(int stream) => null;

    protected override void CallMember(int member, ReadOnlySpan<byte> argument) =>
        Call(argument, static () => throw new InvalidOperationException("private"));
}
