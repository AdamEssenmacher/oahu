namespace AdamE.Oahu.Hosting;

/// <summary>Registers the generated exporter factory in the contract's assembly.</summary>
/// <typeparam name="TContract">The declared contract interface.</typeparam>
[AttributeUsage(AttributeTargets.Assembly)]
public abstract class OahuExporterRegistrationAttribute<TContract> : Attribute where TContract : class
{
    /// <summary>
    /// The contract's canonical signature, which the native code generator reads from the compiled assembly. The core
    /// does not read it.
    /// </summary>
    public string Signature { get; init; } = "";

    /// <summary>Creates a fresh exporter for the supplied view model on its owning loop thread.</summary>
    public abstract OahuExporter CreateExporter(TContract viewModel);
}
