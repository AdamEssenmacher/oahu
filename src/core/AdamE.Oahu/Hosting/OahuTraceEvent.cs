namespace AdamE.Oahu.Hosting;

/// <summary>A point in the life of a screen, as the loop's <see cref="OahuLoop.OnTrace"/> receives it.</summary>
/// <remarks>
/// It holds no value of the view model's and names no member: only the contract's native name, which the app's logs may
/// write.
/// </remarks>
/// <param name="Kind">What happened.</param>
/// <param name="ContractName">The native name of the screen's contract, as <see cref="OahuExporter.ContractName"/> gives it.</param>
/// <param name="ScreenId">
/// The screen's number, issued by the loop at <see cref="OahuTraceKind.ScreenOpening"/>: positive, and never issued
/// twice by one loop. The same number names the screen in each of its events and in <see cref="OahuLoop.OpenScreens"/>.
/// </param>
/// <param name="MountId">
/// The screen's <see cref="OahuMount.Id"/> once the native registry has returned it, and <see langword="null"/> before
/// that and for a screen that is not a mount. So it is always <see langword="null"/> for the three opening kinds, and
/// for a close requested while the mount was still being registered.
/// </param>
/// <param name="Elapsed">
/// <see langword="null"/> for <see cref="OahuTraceKind.ScreenOpening"/>. For <see cref="OahuTraceKind.ScreenOpened"/>
/// and <see cref="OahuTraceKind.ScreenOpenFailed"/>, the time since the opening began. For
/// <see cref="OahuTraceKind.ScreenCloseRequested"/>, how long the screen was open. For
/// <see cref="OahuTraceKind.ScreenClosed"/>, the time since the close was requested, a wait for a later pass included.
/// </param>
public readonly record struct OahuTraceEvent(
    OahuTraceKind Kind, string ContractName, long ScreenId, long? MountId, TimeSpan? Elapsed);
