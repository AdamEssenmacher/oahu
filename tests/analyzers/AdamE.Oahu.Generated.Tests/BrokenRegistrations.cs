using AdamE.Oahu.Hosting;

// Registrations the project wrote for interfaces that are not contracts, so the generator registers nothing beside them.
[assembly: App.Broken.ThrowingRegistrationAttribute]
[assembly: App.Broken.NullRegistrationAttribute]

namespace App.Broken;

/// <summary>An interface whose only registration cannot be constructed.</summary>
public interface IThrowingRegistrationViewModel
{
}

/// <summary>An interface whose only registration creates no exporter.</summary>
public interface INullRegistrationViewModel
{
}

/// <summary>A registration whose constructor throws.</summary>
internal sealed class ThrowingRegistrationAttribute : OahuExporterRegistrationAttribute<IThrowingRegistrationViewModel>
{
    /// <summary>The number of times the constructor ran.</summary>
    internal static int Constructed;

    public ThrowingRegistrationAttribute()
    {
        Interlocked.Increment(ref Constructed);
        throw new NotSupportedException("The registration cannot be constructed.");
    }

    public override OahuExporter CreateExporter(IThrowingRegistrationViewModel viewModel) =>
        throw new NotSupportedException("Unreachable.");
}

/// <summary>A registration that returns null.</summary>
internal sealed class NullRegistrationAttribute : OahuExporterRegistrationAttribute<INullRegistrationViewModel>
{
    public override OahuExporter CreateExporter(INullRegistrationViewModel viewModel) => null!;
}
