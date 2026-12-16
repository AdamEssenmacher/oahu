namespace AdamE.Oahu.Hosting;

/// <summary>A screen whose close has not finished, as <see cref="OahuLoop.OpenScreens"/> lists it.</summary>
/// <param name="ContractName">The native name of the screen's contract.</param>
/// <param name="ScreenId">The screen's number, as its <see cref="OahuTraceEvent.ScreenId"/> gives it.</param>
/// <param name="MountId">
/// The screen's <see cref="OahuMount.Id"/> once the native registry has returned it, else <see langword="null"/>.
/// </param>
/// <param name="State">Where the screen has got to.</param>
public readonly record struct OahuOpenScreen(string ContractName, long ScreenId, long? MountId, OahuScreenState State);
