namespace AdamE.Oahu.Hosting;

/// <summary>The platform host's adapter for a native screen provider.</summary>
/// <typeparam name="TScreen">The handle the platform returns for a created screen.</typeparam>
public interface IOahuScreenProvider<out TScreen> where TScreen : class
{
    /// <summary>The contract hash the native provider was generated for.</summary>
    ulong ContractHash { get; }

    // PublicApiAnalyzers omits protected internal interface members (RS0017 if listed). The generated-exporter
    // tests compile a platform adapter's explicit implementation of this signature from another assembly.
    /// <summary>Creates the screen for the exporter whose hash the core has checked.</summary>
    /// <remarks>
    /// The adapter wraps the exporter in the platform port and gives that port to the same native provider
    /// that supplied <see cref="ContractHash"/>. Implement this callback explicitly. A platform host starts creation through
    /// <see cref="OahuExporter.CreateScreen{TScreen}"/>. A null result means no native screen was created. If creation
    /// fails after acquiring native resources, the adapter must release anything the host would need the missing handle
    /// to clean up. The host still owns disposal of the exporter.
    /// </remarks>
    /// <param name="exporter">The exporter the port uses for this screen.</param>
    /// <returns>The created screen's non-null handle. The exporter throws if the adapter returns null.</returns>
    protected internal TScreen CreateScreen(OahuExporter exporter);
}
