namespace AdamE.Oahu.Web;

/// <summary>
/// What the host asks of the page: the functions the page's <c>OahuWebHost</c>, of the npm package
/// <c>@oahu/runtime</c>, gives the .NET runtime as the module <c>oahu</c>. <see cref="JsPage"/> calls them; a test
/// plays the page.
/// </summary>
/// <remarks>
/// A screen is named by a number the host issues, positive and never issued again while the page is loaded. Every
/// member is called on the browser's thread. The page may call <see cref="OahuPort"/> before a member returns, as it
/// does to connect and subscribe inside <see cref="Open"/> and to unsubscribe inside <see cref="Close"/>.
/// </remarks>
internal interface IOahuPage
{
    /// <summary>
    /// The contract hash the page's model of the contract was generated from, as 16 hexadecimal digits, or null if the
    /// page has no model of that name.
    /// </summary>
    string? ContractHash(string contract);

    /// <summary>
    /// Opens the page's model of the contract on a port for the screen. The model connects its sink and subscribes its
    /// streams through <see cref="OahuPort"/> before this returns.
    /// </summary>
    void Open(int screen, string contract);

    /// <summary>Closes the screen's model, which unsubscribes its streams, and forgets the screen.</summary>
    void Close(int screen);

    /// <summary>Registers the screen as a mount and returns the ID the page issued, a positive whole number.</summary>
    long Register(int screen);

    /// <summary>Removes a mount ID, so that no new placement of it finds a screen.</summary>
    void Unregister(long mount);

    /// <summary>Names the mount the page shows first.</summary>
    void ShowRoot(long mount);

    /// <summary>Delivers a message to the screen's sink. The bytes are the exporter's, valid only during the call.</summary>
    void Receive(int screen, int stream, ReadOnlySpan<byte> message);

    /// <summary>Tells the screen's sink that a call run awaited has ended.</summary>
    void Complete(int screen, long call);

    /// <summary>
    /// Tells the page that the .NET runtime ends now, for a fault: no call into .NET is answered from here on. The host
    /// calls it once it has written the fault, before the call that ends the process.
    /// </summary>
    void End();
}
