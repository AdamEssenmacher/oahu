using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using Vectors.Rows;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

public sealed class ScreenContractTests
{
    // From the states-of-a-record-and-a-row conformance vector, independent of the generated exporter.
    private const ulong ProviderHash = 0x09bcb5d6aa8ee52f;

    private const string RefusedMessage =
        "A screen provider's contract check refused this exporter, so it cannot be used for a screen. Create a new " +
        "exporter.";

    [Fact]
    public void Only_the_matching_provider_receives_the_generated_exporter_and_its_replay()
    {
        using var loop = new OahuTestLoop();
        var viewModel = new ViewModel();
        using var refused = new ItemViewModelExporter(viewModel);
        var stale = new Provider(ProviderHash ^ (1UL << 63));
        var current = new Provider(ProviderHash);

        var error = Assert.Throws<InvalidOperationException>(() => refused.CreateScreen(stale));

        Assert.Equal("Contract ItemViewModel has exporter hash 09bcb5d6aa8ee52f and screen provider hash 89bcb5d6aa8ee52f. " +
            "The native code was generated from another version of the contract: rebuild the app so that the native " +
            "code is generated and built again.", error.Message);
        Assert.Equal(1, stale.HashReads);
        Assert.Equal(0, stale.Creations);
        Assert.Empty(stale.Sink.Messages);
        Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() => refused.CreateScreen(current)).Message);
        Assert.Equal(0, current.HashReads);

        using var exporter = new ItemViewModelExporter(viewModel);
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
    public void A_registered_exporter_presents_the_checked_handle_and_stops_delivery_on_dismissal()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        var exporter = OahuExporter.Create<IItemViewModel>(model);
        var stale = new Provider(ProviderHash ^ (1UL << 63));
        var current = new Provider(ProviderHash);
        var closed = new List<RecordingSink>();
        var presentations = 0;
        Controller CreateController(RecordingSink handle)
        {
            presentations++;
            var (stream, bytes) = Assert.Single(handle.Messages);
            Assert.Equal(0, stream);
            Assert.Equal(new byte[] { 1, (byte)'A' }, bytes);
            model.Source.Set(new Item("B"));
            return new Controller(handle);
        }

        Assert.Throws<InvalidOperationException>(() => exporter.CreateOwnedScreen(stale, closed.Add));
        Assert.Equal(1, stale.HashReads);
        Assert.Equal(0, stale.Creations);
        Assert.Empty(closed);

        // The refused exporter is the caller's, and cannot be used for a screen again.
        exporter.Dispose();
        exporter = OahuExporter.Create<IItemViewModel>(model);
        var screen = exporter.CreateOwnedScreen(current, closed.Add);
        var controller = screen.CreateContainer(CreateController, _ => { });
        Assert.Equal(1, presentations);
        Assert.Same(current.Sink, controller.Content);
        Assert.Equal(new byte[] { 1, (byte)'B' }, controller.Content.Messages[1].Bytes);
        model.Source.Set(new Item("C"));
        loop.RunPosted();
        Assert.Equal(3, controller.Content.Messages.Count);
        Assert.Equal(new byte[] { 1, (byte)'C' }, controller.Content.Messages[2].Bytes);

        screen.Dispose();
        model.Source.Set(new Item("D"));
        loop.RunPosted();
        Assert.Same(controller.Content, Assert.Single(closed));
        Assert.Equal(3, controller.Content.Messages.Count);
        loop.Finish();
    }

    [Fact]
    public void A_registered_exporter_a_stale_provider_rejects_and_its_resource_stay_with_the_caller()
    {
        using var loop = new OahuTestLoop();
        var log = new List<string>();
        var exporter = OahuExporter.Create<IItemViewModel>(new LoggedViewModel(() => log.Add("exporter")));
        var owned = new Cleanup(() => log.Add("owned"));
        var stale = new Provider(ProviderHash ^ (1UL << 63));

        Assert.Throws<InvalidOperationException>(() => exporter.CreateOwnedScreen(stale, _ => log.Add("close"), owned));
        Assert.Equal(0, stale.Creations);
        Assert.Empty(log);

        // The rejected exporter never subscribed, so the empty log shows only that nothing was closed and `owned` was not
        // disposed. The ObjectDisposedException after it is what shows the caller's own disposal took effect.
        exporter.Dispose();
        Assert.Empty(log);
        Assert.Throws<ObjectDisposedException>(() => exporter.CreateOwnedScreen(new Provider(ProviderHash), _ => log.Add("close"), owned));
        Assert.Empty(log);
        loop.Finish();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void After_a_refusal_a_new_registered_exporter_passes_itself_and_the_resource_to_the_owner_for_one_ordered_close(bool throughOwner)
    {
        using var loop = new OahuTestLoop();
        var log = new List<string>();
        var viewModel = new LoggedViewModel(() => log.Add("exporter"));
        var refused = OahuExporter.Create<IItemViewModel>(viewModel);
        var owned = new Cleanup(() => log.Add("owned"));
        Assert.Throws<InvalidOperationException>(() =>
            refused.CreateOwnedScreen(new Provider(ProviderHash ^ (1UL << 63)), _ => log.Add("stale"), owned));
        Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() =>
            refused.CreateOwnedScreen(new Provider(ProviderHash), _ => log.Add("stale"), owned)).Message);
        refused.Dispose();
        Assert.Empty(log);

        var exporter = OahuExporter.Create<IItemViewModel>(viewModel);
        var screen = exporter.CreateOwnedScreen(new Provider(ProviderHash), _ => log.Add("close"), owned);
        Assert.Empty(log);

        if (throughOwner)
            screen.Dispose();
        else
            exporter.Dispose();
        Assert.Equal(["close", "exporter", "owned"], log);

        screen.Dispose();
        exporter.Dispose();
        Assert.Equal(["close", "exporter", "owned"], log);
        loop.Finish();
    }

    [Fact]
    public void Disposing_a_second_screens_mount_removes_its_ID_before_close_and_keeps_the_container_live()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        var first = OahuExporter.Create<IItemViewModel>(model);
        var containerScreen = first.CreateOwnedScreen(new Provider(ProviderHash), _ => { });
        var controller = containerScreen.CreateContainer(handle => new Controller(handle), _ => { });

        var second = OahuExporter.Create<IItemViewModel>(model);
        var registry = new Dictionary<long, RecordingSink>();
        var provider = new Provider(ProviderHash);
        var closed = new List<RecordingSink>();
        var removed = new List<long>();
        void Close(RecordingSink handle)
        {
            Assert.Empty(registry);
            closed.Add(handle);
        }
        // The registry never issues an ID again, even after a removal.
        var lastId = 0L;
        long Register(RecordingSink handle)
        {
            var key = ++lastId;
            registry.Add(key, handle);
            return key;
        }
        void Unregister(long key)
        {
            removed.Add(key);
            Assert.True(registry.Remove(key));
        }

        var stale = new Provider(ProviderHash ^ 1);
        Assert.Throws<InvalidOperationException>(() => second.CreateOwnedScreen(stale, Close));
        Assert.Equal(1, stale.HashReads);
        Assert.Equal(0, stale.Creations);
        Assert.Empty(closed);

        // The refused exporter is the caller's, and cannot be used for a screen again.
        second.Dispose();
        second = OahuExporter.Create<IItemViewModel>(model);
        var screen = second.CreateOwnedScreen(provider, Close);
        var mount = screen.RegisterMount(Register, Unregister);
        Assert.Equal(OahuMountState.Open, mount.State);
        var view = registry[mount.Id];
        Assert.Same(provider.Sink, view);
        Assert.NotSame(controller.Content, view);
        model.Source.Set(new Item("B"));
        loop.RunPosted();
        Assert.Equal(new byte[] { 1, (byte)'B' }, view.Messages[1].Bytes);

        // The mount closes the screen as its owner does, and either can be disposed again.
        mount.Dispose();
        Assert.Equal(OahuMountState.Closed, mount.State);
        mount.Dispose();
        screen.Dispose();
        second.Dispose();
        Assert.Equal(mount.Id, Assert.Single(removed));
        Assert.Same(view, Assert.Single(closed));
        model.Source.Set(new Item("C"));
        loop.RunPosted();
        Assert.Equal(2, view.Messages.Count);
        Assert.Equal(new byte[] { 1, (byte)'C' }, controller.Content.Messages.Last().Bytes);
        containerScreen.Dispose();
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
        // First eight SHA-256 bytes of the canonical signature "oahu 2 contract EmptyViewModel".
        Assert.Equal(0x670673afafb17ad3UL, empty.ContractHash);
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
    public void Lookup_without_a_loop_reports_missing_registration_before_requiring_a_loop_for_a_registered_contract()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        Exception? unregistered = null;
        Exception? registered = null;
        var worker = new Thread(() =>
        {
            unregistered = Record.Exception(() => OahuExporter.Create<ViewModel>(model));
            registered = Record.Exception(() => OahuExporter.Create<IItemViewModel>(model));
        });
        worker.Start();
        worker.Join();

        Assert.Contains(typeof(ViewModel).FullName!, Assert.IsType<InvalidOperationException>(unregistered).Message,
            StringComparison.Ordinal);
        Assert.Equal("An exporter must be created on a thread that has an Oahu loop, and this thread has none.",
            Assert.IsType<InvalidOperationException>(registered).Message);
        loop.Finish();
    }

    [Fact]
    public void Lookup_names_an_unregistered_type_even_when_the_model_implements_a_registered_contract()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        var error = Assert.Throws<InvalidOperationException>(() => OahuExporter.Create<ViewModel>(model));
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

        // Each call reads the registrations again, so the failure was not kept as the type's initialization. The count
        // is taken from where it stood, so a construction elsewhere, earlier, does not decide the test.
        var before = Volatile.Read(ref App.Broken.ThrowingRegistrationAttribute.Constructed);
        for (var call = 1; call <= 2; call++)
        {
            var error = Assert.Throws<InvalidOperationException>(() => OahuExporter.Create<App.Broken.IThrowingRegistrationViewModel>(model));
            Assert.Equal("The exporter registrations for contract 'App.Broken.IThrowingRegistrationViewModel' could not be read.", error.Message);
            Assert.IsType<NotSupportedException>(Innermost(error));
            Assert.Equal(before + call, Volatile.Read(ref App.Broken.ThrowingRegistrationAttribute.Constructed));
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

    private sealed class Cleanup(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private sealed class LoggedViewModel(Action stopped) : IItemViewModel
    {
        public IOahuState<Item> Item { get; } = new LoggedState(new StateSource<Item>(new Item("A")), stopped);
        public IOahuState<ItemRow> Row { get; } = new StateSource<ItemRow>(new ItemRow("B"));
    }

    // A state whose subscription says when it ends, which is when the exporter is disposed.
    private sealed class LoggedState(IOahuState<Item> source, Action stopped) : IOahuState<Item>
    {
        public Item Current => source.Current;

        public IDisposable Subscribe(IObserver<Item> observer)
        {
            var subscription = source.Subscribe(observer);
            return new Cleanup(() =>
            {
                stopped();
                subscription.Dispose();
            });
        }
    }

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
