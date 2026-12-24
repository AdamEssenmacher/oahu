global using PlatformViewController = AppKit.NSViewController;

namespace AdamE.Oahu.Apple;

/// <summary>
/// The words of the shared host's messages that differ by platform. This file is what the shared sources in
/// <c>src/hosts/apple</c> need from each host's project, with the alias above for the platform's view controller type.
/// </summary>
internal static class ApplePlatform
{
    /// <summary>The platform's name.</summary>
    internal const string Name = "macOS";

    /// <summary>The app delegate's method in which an app first calls <see cref="OahuScreens.Initialize()"/>.</summary>
    internal const string LaunchCallback = "DidFinishLaunching";
}
