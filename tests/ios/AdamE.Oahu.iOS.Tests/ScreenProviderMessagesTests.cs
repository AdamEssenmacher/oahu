using AdamE.Oahu.Apple;
using Xunit;

namespace AdamE.Oahu.iOS.Tests;

public sealed class ScreenProviderMessagesTests
{
    [Fact]
    public void The_class_name_wraps_the_contracts_native_name() =>
        Assert.Equal("OAHUTasksScreenProvider", ScreenProviderMessages.ClassName("Tasks"));

    [Fact]
    public void A_missing_class_names_the_contract_the_class_and_the_likely_cause() =>
        Assert.Equal(
            "Contract Tasks has no screen provider in the app: the class OAHUTasksScreenProvider was not found. " +
            "The app's Swift package for its native screens was probably not generated, or not built into the app.",
            ScreenProviderMessages.Missing("Tasks"));

    [Fact]
    public void A_missing_protocol_names_the_contract_the_class_and_the_library() =>
        Assert.Equal(
            "Contract Tasks has no usable screen provider: the class OAHUTasksScreenProvider could not be checked, " +
            "because the OAHUScreenProvider protocol is not in the app. Oahu's SwiftUI library may not be built into " +
            "the app.",
            ScreenProviderMessages.NoProtocol("Tasks"));

    [Fact]
    public void A_class_that_is_not_a_provider_is_named_with_its_contract() =>
        Assert.Equal(
            "Contract Tasks has no usable screen provider: the class OAHUTasksScreenProvider is not an " +
            "OAHUScreenProvider.",
            ScreenProviderMessages.NotProvider("Tasks"));

    [Fact]
    public void A_nil_instance_is_named_with_its_contract() =>
        Assert.Equal(
            "Contract Tasks has no usable screen provider: the class OAHUTasksScreenProvider returned nil from init.",
            ScreenProviderMessages.NilInstance("Tasks"));

    [Fact]
    public void A_nil_screen_is_named_with_its_contract() =>
        Assert.Equal(
            "Contract Tasks has no usable screen provider: the class OAHUTasksScreenProvider returned no screen " +
            "from createScreenWithPort:.",
            ScreenProviderMessages.NilScreen("Tasks"));
}
