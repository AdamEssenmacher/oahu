using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing.Tests;

[assembly: ChildRegistration]

namespace AdamE.Oahu.Testing.Tests;

/// <summary>The contract of a child screen, which a hand-written exporter is registered for.</summary>
internal interface IChild;

/// <summary>A contract no exporter is registered for.</summary>
internal interface IUnregistered;

/// <summary>A class no exporter is registered for, given as the contract.</summary>
internal sealed class UnregisteredChild;

/// <summary>A child view model, which records what its exporter is asked to do.</summary>
internal sealed class Child : IChild, IUnregistered
{
    public const int TakesToken = 0;
    public const int Fails = 1;

    public ChildExporter? Exporter { get; set; }

    public int OpenedStreams { get; set; }

    public CancellationToken Token { get; set; }
}

/// <summary>What a test gives a mount to own: it counts its disposals and runs what the test gives it.</summary>
internal sealed class Owned(Action? disposing = null) : IDisposable
{
    public int Disposals { get; private set; }

    public void Dispose()
    {
        Disposals++;
        disposing?.Invoke();
    }
}

/// <summary>The hand-written exporter of <see cref="IChild"/>.</summary>
internal sealed class ChildExporter(Child child) : OahuExporter(ContractNativeName, 0x4348494C44UL)
{
    public const string ContractNativeName = "ChildViewModel";

    protected override IDisposable? OpenStream(int stream)
    {
        child.OpenedStreams++;
        return null;
    }

    protected override void CallMember(int member, ReadOnlySpan<byte> argument)
    {
        switch (member)
        {
            case Child.TakesToken:
                CallTask(argument, token =>
                {
                    child.Token = token;
                    return Task.CompletedTask;
                });
                break;
            case Child.Fails:
                Call(argument, () => throw new InvalidOperationException("The child broke."));
                break;
            default:
                break;
        }
    }
}

/// <summary>The registration <see cref="OahuExporter.Create{TContract}"/> finds for <see cref="IChild"/>.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class ChildRegistrationAttribute : OahuExporterRegistrationAttribute<IChild>
{
    public override OahuExporter CreateExporter(IChild viewModel)
    {
        var child = (Child)viewModel;
        return child.Exporter = new ChildExporter(child);
    }
}
