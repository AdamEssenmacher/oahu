namespace AdamE.Oahu.Hosting;

/// <summary>The platform host's adapter for a native screen provider.</summary>
/// <typeparam name="TScreen">The handle the platform returns for a created screen.</typeparam>
public interface IOahuScreenProvider<out TScreen> where TScreen : class
{
    /// <summary>The contract hash the native provider was generated for.</summary>
    ulong ContractHash { get; }

    /// <summary>Creates the screen for the exporter whose hash the core has checked.</summary>
    /// <remarks>
    /// The adapter wraps the exporter in the platform port and gives that port to the same native provider
    /// that supplied <see cref="ContractHash"/>. Implement this callback explicitly. A platform host starts creation through
    /// <see cref="OahuExporter.CreateScreen{TScreen}"/>.
    /// </remarks>
    /// <param name="exporter">The exporter the port uses for this screen.</param>
    /// <returns>The created screen's handle.</returns>
    protected internal TScreen CreateScreen(OahuExporter exporter);
}
