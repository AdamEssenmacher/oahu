using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Swift;

/// <summary>
/// The screen provider the Swift emitter writes for each contract, <c>&lt;N&gt;ScreenProvider.swift</c>, and the names it
/// declares for it and for the screen the app writes, <c>&lt;N&gt;Screen</c>, in the scope of the module.
/// </summary>
public sealed class SwiftScreenProviderTests
{
    [Fact]
    public void The_example_s_provider_is_the_design_s_file()
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(("App.IDownloadViewModel", SwiftEmitterTests.Download)));

        Assert.Empty(emitted.Diagnostics);
        Assert.Equal(DownloadViewModelScreenProviderSwift, SwiftEmitterTests.File(emitted, "DownloadViewModelScreenProvider"));
    }

    // A model named Preview, which its own handle hides inside the model, is named bare in its provider, outside it.
    [Fact]
    public void A_provider_names_a_model_named_Preview_bare()
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(("App.IPreview", SwiftModelTests.SelfNamed)));
        var provider = SwiftEmitterTests.File(emitted, "PreviewScreenProvider");

        Assert.Empty(emitted.Diagnostics);
        Assert.Contains("@objc(OAHUPreviewScreenProvider)\nfinal class PreviewScreenProvider: ", provider, StringComparison.Ordinal);
        Assert.Contains("\n    let _model = Preview(connection: OahuRuntime.OahuConnection(port: port))\n", provider, StringComparison.Ordinal);
        Assert.Contains("\n        PreviewScreen(model: _model)\n", provider, StringComparison.Ordinal);
    }

    // Inside the provider, an NSObject, a type nested in NSObject hides a model of its name, as Foundation's
    // KeyValueObservingPublisher does. The class names no model or screen: a function outside it makes both.
    [Fact]
    public void A_provider_makes_its_model_and_screen_outside_the_class()
    {
        var emitted = SwiftEmitterTests.Run(EmitContextTests.Set(
            ("App.IKeyValueObservingPublisher", "oahu 4 contract KeyValueObservingPublisher\nstream 0 state Count: int")));
        var provider = SwiftEmitterTests.File(emitted, "KeyValueObservingPublisherScreenProvider");

        Assert.Empty(emitted.Diagnostics);
        Assert.EndsWith(
            """
                @Swift.MainActor
                func createScreen(port: any OahuRuntime.OahuPort) -> any OahuSwiftUI.OahuScreenHandle {
                    _oahuCreateScreen(port: port)
                }
            }

            @Swift.MainActor
            fileprivate func _oahuCreateScreen(port: any OahuRuntime.OahuPort) -> any OahuSwiftUI.OahuScreenHandle {
                let _model = KeyValueObservingPublisher(connection: OahuRuntime.OahuConnection(port: port))
                return OahuSwiftUI.OahuScreen(onClose: { _model._close() }) {
                    KeyValueObservingPublisherScreen(model: _model)
                }
            }

            """,
            provider,
            StringComparison.Ordinal);
    }

    // A type named as a contract's screen or provider clashes with it, and the contract's model and provider are not
    // planned; the type is, as it was declared first. The message says which name the second one is.
    [Theory]
    [InlineData("ClockScreen", "the screen the app writes for contract Clock")]
    [InlineData("ClockScreenProvider", "the screen provider of contract Clock")]
    public void A_type_named_as_a_contract_s_screen_or_provider_clashes_and_the_model_is_not_planned(string type, string described)
    {
        var emitted = SwiftEmitterTests.Run(SwiftEmitterTests.Unchecked(
            ("App.IClock", $"oahu 4 contract Clock\nstream 0 state Now: {type}\ntype {type} = record {{Hour: int}}")));

        Assert.Equal(
            [SwiftEmitterTests.Error(EmitRules.NameClash, $"contract App.IClock: the name {type} of {described} is, in the Swift module, the name {type} too, generated for contract App.IClock, type {type}")],
            emitted.Diagnostics);
        Assert.Equal([$"{type}.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    // A contract named as another's screen clashes with that screen, which the other contract, first in the set's order,
    // declared: one diagnostic, which says the first name is the screen, and the second contract has no model and no
    // provider.
    [Fact]
    public void A_contract_named_as_another_s_screen_clashes()
    {
        var emitted = SwiftEmitterTests.Run(SwiftEmitterTests.Unchecked(
            ("App.IClock", "oahu 4 contract Clock\nstream 0 state Hour: int"),
            ("App.IClockScreen", "oahu 4 contract ClockScreen\nstream 0 state Hour: int")));

        Assert.Equal(
            [SwiftEmitterTests.Error(EmitRules.NameClash, "contract App.IClockScreen: the generated name ClockScreen is, in the Swift module, the name ClockScreen too, the name of the screen the app writes for contract Clock, generated for contract App.IClock")],
            emitted.Diagnostics);
        Assert.Equal(["Clock.swift", "ClockScreenProvider.swift"], emitted.Files.Select(file => file.Path.Relative));
    }

    private const string DownloadViewModelScreenProviderSwift = """
        // Generated by AdamE.Oahu.Build. Do not edit.
        //
        // oahu 4 contract DownloadViewModel
        // hash 0x46185a95a7e6f786
        //
        // The host finds this class by its Objective-C name and asks it for the contract's screen. The app writes the screen:
        // a SwiftUI view named DownloadViewModelScreen with init(model: DownloadViewModel).

        import Foundation
        import OahuRuntime
        import OahuSwiftUI

        @objc(OAHUDownloadViewModelScreenProvider)
        final class DownloadViewModelScreenProvider: Foundation.NSObject, OahuSwiftUI.OahuScreenProvider {
            override init() {
                super.init()
            }

            var contractHash: Swift.UInt64 { 0x4618_5a95_a7e6_f786 }

            @Swift.MainActor
            func createScreen(port: any OahuRuntime.OahuPort) -> any OahuSwiftUI.OahuScreenHandle {
                _oahuCreateScreen(port: port)
            }
        }

        @Swift.MainActor
        fileprivate func _oahuCreateScreen(port: any OahuRuntime.OahuPort) -> any OahuSwiftUI.OahuScreenHandle {
            let _model = DownloadViewModel(connection: OahuRuntime.OahuConnection(port: port))
            return OahuSwiftUI.OahuScreen(onClose: { _model._close() }) {
                DownloadViewModelScreen(model: _model)
            }
        }

        """;
}
