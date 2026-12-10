using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using Vectors.Rows;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

public sealed class ScreenContractTests
{
    // From the states-of-a-record-and-a-row conformance vector, independent of the generated exporter.
    private const ulong ProviderHash = 0xb27d497f8f652532;

    [Fact]
    public void Only_the_matching_provider_receives_the_generated_exporter_and_its_replay()
    {
        using var loop = new OahuTestLoop();
        using var exporter = new ItemViewModelExporter(new ViewModel());
        var stale = new Provider(ProviderHash ^ (1UL << 63));
        var current = new Provider(ProviderHash);

        var error = Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(stale));

        Assert.Equal("Contract ItemViewModel has exporter hash b27d497f8f652532 and screen provider hash 327d497f8f652532.", error.Message);
        Assert.Equal(1, stale.HashReads);
        Assert.Equal(0, stale.Creations);
        Assert.Empty(stale.Sink.Messages);

        var handle = exporter.CreateScreen(current);

        Assert.Same(current.Sink, handle);
        Assert.Equal(1, current.HashReads);
        Assert.Equal(1, current.Creations);
        var (stream, bytes) = Assert.Single(handle.Messages);
        Assert.Equal(0, stream);
        Assert.Equal(new byte[] { 1, (byte)'A' }, bytes);
        loop.Finish();
    }

    [Fact]
    public void Closing_the_owner_detaches_the_generated_exporter_from_the_view_model()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        var exporter = new ItemViewModelExporter(model);
        var provider = new Provider(ProviderHash);
        var closed = new List<RecordingSink>();
        var screen = exporter.CreateOwnedScreen(provider, closed.Add);
        Assert.Same(provider.Sink, screen.Handle);
        model.Source.Set(new Item("B"));
        loop.RunPosted();
        Assert.Equal(2, provider.Sink.Messages.Count);

        screen.Dispose();
        model.Source.Set(new Item("C"));
        loop.RunPosted();

        Assert.Same(provider.Sink, Assert.Single(closed));
        Assert.Equal(2, provider.Sink.Messages.Count);
        loop.Finish();
    }

    [Fact]
    public void A_container_presents_the_checked_handle_and_uses_the_screen_owners_lifetime()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        var exporter = new ItemViewModelExporter(model);
        var stale = new Provider(ProviderHash ^ (1UL << 63));
        var current = new Provider(ProviderHash);
        var closed = new List<RecordingSink>();
        Assert.Throws<InvalidOperationException>(() => exporter.CreateOwnedScreen(stale, closed.Add));
        Assert.Equal(0, stale.Creations);

        var screen = exporter.CreateOwnedScreen(current, closed.Add);
        var controller = screen.CreateContainer(handle =>
        {
            Assert.Single(handle.Messages);
            model.Source.Set(new Item("B"));
            return new Controller(handle);
        }, _ => { });

        Assert.Same(current.Sink, controller.Content);
        Assert.Equal(2, controller.Content.Messages.Count);
        screen.Dispose();
        model.Source.Set(new Item("C"));
        loop.RunPosted();
        Assert.Same(controller.Content, Assert.Single(closed));
        Assert.Equal(2, controller.Content.Messages.Count);
        Assert.Empty(stale.Sink.Messages);
        loop.Finish();
    }

    [Fact]
    public void A_native_view_can_resolve_the_checked_screen_until_its_owner_unmounts_it()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        var exporter = new ItemViewModelExporter(model);
        var registry = new Dictionary<Guid, RecordingSink>();
        var provider = new Provider(ProviderHash);
        var closed = new List<RecordingSink>();
        var stale = new Provider(ProviderHash ^ 1);
        Assert.Throws<InvalidOperationException>(() => exporter.CreateOwnedScreen(stale, closed.Add));
        Assert.Equal(0, stale.Creations);

        var screen = exporter.CreateOwnedScreen(provider, closed.Add);
        var id = screen.RegisterMount(handle =>
        {
            var key = Guid.NewGuid();
            registry.Add(key, handle);
            return key;
        }, key => registry.Remove(key));
        var view = registry[id];
        Assert.Same(provider.Sink, view);
        model.Source.Set(new Item("B"));
        loop.RunPosted();
        Assert.Equal(2, view.Messages.Count);

        screen.Dispose();
        Assert.Empty(registry);
        Assert.Same(view, Assert.Single(closed));
        model.Source.Set(new Item("C"));
        loop.RunPosted();
        Assert.Equal(2, view.Messages.Count);
        loop.Finish();
    }

    [Fact]
    public void Registration_selects_the_declared_contract_and_creates_an_independent_exporter_for_each_call()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        using var first = OahuExporter.Create<IItemViewModel>(model);
        using var second = OahuExporter.Create<IItemViewModel>(model);
        using var empty = OahuExporter.Create<App.Outer.IEmptyViewModel>(model);

        Assert.Equal("ItemViewModel", first.ContractName);
        Assert.Equal(ProviderHash, first.ContractHash);
        Assert.Equal("EmptyViewModel", empty.ContractName);
        Assert.NotEqual(first.ContractHash, empty.ContractHash);
        Assert.NotSame(first, second);
        first.Dispose();

        var provider = new Provider(ProviderHash);
        var handle = second.CreateScreen(provider);
        model.Source.Set(new Item("B"));
        loop.RunPosted();
        Assert.Equal(new byte[] { 1, (byte)'B' }, handle.Messages.Last().Bytes);
        loop.Finish();
    }

    [Fact]
    public void Lookup_names_an_unregistered_type_even_when_the_model_implements_a_registered_contract()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        var error = Assert.Throws<InvalidOperationException>(() => OahuExporter.Create(model));
        Assert.Contains(typeof(ViewModel).FullName!, error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => OahuExporter.Create<IItemViewModel>(null!));
        loop.Finish();
    }

    [Fact]
    public void Lookup_names_each_registration_of_a_contract_registered_twice_on_every_call()
    {
        using var loop = new OahuTestLoop();
        var model = new TwiceRegistered();
        const string expected = "2 exporters are registered for contract 'App.Twice.ITwiceRegisteredViewModel': " +
            "'App.Twice.TwiceRegisteredViewModelExporter+RegistrationAttribute', 'App.Twice.UserRegistrationAttribute'.";

        // A second call reports the same, so the lookup did not fail the registration's initialization.
        for (var call = 0; call < 2; call++)
        {
            var error = Assert.Throws<InvalidOperationException>(() => OahuExporter.Create<App.Twice.ITwiceRegisteredViewModel>(model));
            Assert.Equal(expected, error.Message);
        }

        loop.Finish();
    }

    private sealed class TwiceRegistered : App.Twice.ITwiceRegisteredViewModel;

    [Fact]
    public void A_registration_that_cannot_be_read_is_reported_naming_the_contract_and_read_again_on_the_next_call()
    {
        using var loop = new OahuTestLoop();
        var model = new BrokenlyRegistered();

        // Each call reads the registrations again, so the failure was not kept as the type's initialization.
        for (var call = 1; call <= 2; call++)
        {
            var error = Assert.Throws<InvalidOperationException>(() => OahuExporter.Create<App.Broken.IThrowingRegistrationViewModel>(model));
            Assert.Equal("The exporter registrations for contract 'App.Broken.IThrowingRegistrationViewModel' could not be read.", error.Message);
            Assert.IsType<NotSupportedException>(Innermost(error));
            Assert.Equal(call, App.Broken.ThrowingRegistrationAttribute.Constructed);
        }

        loop.Finish();
    }

    [Fact]
    public void A_registration_that_creates_no_exporter_is_reported_naming_it_and_the_contract()
    {
        using var loop = new OahuTestLoop();
        var error = Assert.Throws<InvalidOperationException>(() => OahuExporter.Create<App.Broken.INullRegistrationViewModel>(new BrokenlyRegistered()));
        Assert.Equal("Exporter registration 'App.Broken.NullRegistrationAttribute' for contract " +
            "'App.Broken.INullRegistrationViewModel' created no exporter.", error.Message);
        loop.Finish();
    }

    private static Exception Innermost(Exception exception)
    {
        while (exception.InnerException is { } inner)
            exception = inner;
        return exception;
    }

    private sealed class BrokenlyRegistered : App.Broken.IThrowingRegistrationViewModel, App.Broken.INullRegistrationViewModel;

    private sealed record Controller(RecordingSink Content);

    private sealed class ViewModel : IItemViewModel, App.Outer.IEmptyViewModel
    {
        public StateSource<Item> Source { get; } = new(new Item("A"));
        public IOahuState<Item> Item => Source;
        public IOahuState<ItemRow> Row { get; } = new StateSource<ItemRow>(new ItemRow("B"));
    }

    private sealed class Provider(ulong hash) : IOahuScreenProvider<RecordingSink>
    {
        public RecordingSink Sink { get; } = new();
        public int HashReads { get; private set; }
        public int Creations { get; private set; }

        public ulong ContractHash
        {
            get
            {
                HashReads++;
                return hash;
            }
        }

        RecordingSink IOahuScreenProvider<RecordingSink>.CreateScreen(OahuExporter exporter)
        {
            Creations++;
            exporter.Connect(Sink);
            exporter.Subscribe(0);
            return Sink;
        }
    }
}
