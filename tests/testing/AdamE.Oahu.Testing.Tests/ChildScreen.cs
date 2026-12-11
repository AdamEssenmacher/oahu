using AdamE.Oahu.Hosting;
using AdamE.Oahu.Wire;
using AdamE.Oahu.Testing.Tests;

[assembly: ChildRegistration]
[assembly: RegisteredClassChildRegistration]
[assembly: DisposedClassChildRegistration]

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
    public const int ReadsThroughCallback = 2;
    public const int CallsBack = 3;

    /// <summary>What the method of <see cref="CallsBack"/> calls.</summary>
    public Action? Calling { get; set; }

    /// <summary>What the argument reader of <see cref="ReadsThroughCallback"/> calls, as value code.</summary>
    public Action? Reading { get; set; }

    /// <summary>Whether the method of <see cref="ReadsThroughCallback"/> ran.</summary>
    public bool ReadMethodRan { get; set; }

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
            case Child.ReadsThroughCallback:
                Call(argument, (ref OahuReader _) =>
                {
                    child.Reading?.Invoke();
                    return 0;
                }, _ => child.ReadMethodRan = true);
                break;
            case Child.CallsBack:
                Call(argument, () => child.Calling?.Invoke());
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

/// <summary>A class given as its own contract, which a hand-written exporter is registered for.</summary>
internal sealed class RegisteredClassChild;

/// <summary>The hand-written exporter of <see cref="RegisteredClassChild"/>.</summary>
internal sealed class RegisteredClassChildExporter() : OahuExporter("RegisteredClassChildViewModel", 0x434C415353UL)
{
    protected override IDisposable? OpenStream(int stream) => null;

    protected override void CallMember(int member, ReadOnlySpan<byte> argument)
    {
    }
}

/// <summary>The registration <see cref="OahuExporter.Create{TContract}"/> finds for <see cref="RegisteredClassChild"/>.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class RegisteredClassChildRegistrationAttribute : OahuExporterRegistrationAttribute<RegisteredClassChild>
{
    public override OahuExporter CreateExporter(RegisteredClassChild viewModel) => new RegisteredClassChildExporter();
}

/// <summary>A class given as its own contract, whose registration throws.</summary>
internal sealed class DisposedClassChild;

/// <summary>A registration for <see cref="DisposedClassChild"/> that throws an <see cref="ObjectDisposedException"/>.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class DisposedClassChildRegistrationAttribute : OahuExporterRegistrationAttribute<DisposedClassChild>
{
    public static ObjectDisposedException Thrown { get; } = new(null, "The registration's service was disposed.");

    public override OahuExporter CreateExporter(DisposedClassChild viewModel) => throw Thrown;
}
