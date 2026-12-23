using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>A hand-written exporter of a contract whose one method throws, and a screen provider for it.</summary>
internal sealed class ProbeExporter() : OahuExporter("Probe", Hash)
{
    private const ulong Hash = 1;

    internal static readonly Exception Thrown = new InvalidOperationException("The method threw.");

    protected override IDisposable? OpenStream(int stream) => null;

    protected override void CallMember(int member, ReadOnlySpan<byte> argument) =>
        Call(argument, static () => throw Thrown);

    internal sealed class Provider : IOahuScreenProvider<object>
    {
        public ulong ContractHash => Hash;

        object IOahuScreenProvider<object>.CreateScreen(OahuExporter exporter) => new();
    }
}
