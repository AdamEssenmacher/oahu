using System.Reflection;
using System.Reflection.Emit;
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

        var screen = exporter.CreateOwnedScreen(current, closed.Add);
        var controller = screen.CreateContainer(CreateController, _ => { });
        Assert.Equal(1, presentations);
        Assert.Same(current.Sink, controller.Content);
        Assert.Equal(new byte[] { 1, (byte)'B' }, controller.Content.Messages[1].Bytes);
        model.Source.Set(new Item("C"));
        loop.RunPosted();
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

        // The caller's own disposal ends the exporter at once, and closes and disposes nothing else.
        exporter.Dispose();
        Assert.Empty(log);
        Assert.Throws<ObjectDisposedException>(() => exporter.CreateOwnedScreen(new Provider(ProviderHash), _ => log.Add("close"), owned));
        Assert.Empty(log);
        loop.Finish();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_matching_retry_passes_a_registered_exporter_and_its_resource_to_the_owner_for_one_ordered_close(bool throughOwner)
    {
        using var loop = new OahuTestLoop();
        var log = new List<string>();
        var exporter = OahuExporter.Create<IItemViewModel>(new LoggedViewModel(() => log.Add("exporter")));
        var owned = new Cleanup(() => log.Add("owned"));
        Assert.Throws<InvalidOperationException>(() =>
            exporter.CreateOwnedScreen(new Provider(ProviderHash ^ (1UL << 63)), _ => log.Add("stale"), owned));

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
    public void Unmounting_a_second_registered_screen_removes_its_ID_before_close_and_keeps_the_container_live()
    {
        using var loop = new OahuTestLoop();
        var model = new ViewModel();
        var first = OahuExporter.Create<IItemViewModel>(model);
        var containerScreen = first.CreateOwnedScreen(new Provider(ProviderHash), _ => { });
        var controller = containerScreen.CreateContainer(handle => new Controller(handle), _ => { });

        var second = OahuExporter.Create<IItemViewModel>(model);
        var registry = new Dictionary<Guid, RecordingSink>();
        var provider = new Provider(ProviderHash);
        var closed = new List<RecordingSink>();
        var removed = new List<Guid>();
        void Close(RecordingSink handle)
        {
            Assert.Empty(registry);
            closed.Add(handle);
        }
        Guid Register(RecordingSink handle)
        {
            var key = Guid.NewGuid();
            registry.Add(key, handle);
            return key;
        }
        void Unregister(Guid key)
        {
            removed.Add(key);
            Assert.True(registry.Remove(key));
        }

        var stale = new Provider(ProviderHash ^ 1);
        Assert.Throws<InvalidOperationException>(() => second.CreateOwnedScreen(stale, Close));
        Assert.Equal(1, stale.HashReads);
        Assert.Equal(0, stale.Creations);
        Assert.Empty(closed);

        var screen = second.CreateOwnedScreen(provider, Close);
        var id = screen.RegisterMount(Register, Unregister);
        var view = registry[id];
        Assert.Same(provider.Sink, view);
        Assert.NotSame(controller.Content, view);
        model.Source.Set(new Item("B"));
        loop.RunPosted();
        Assert.Equal(new byte[] { 1, (byte)'B' }, view.Messages[1].Bytes);

        screen.Dispose();
        screen.Dispose();
        Assert.Equal(id, Assert.Single(removed));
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
        // First eight SHA-256 bytes of the canonical signature "oahu 1 contract EmptyViewModel".
        Assert.Equal(0x66b3d72cc37dbb0aUL, empty.ContractHash);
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
    public void Lookup_names_an_unregistered_contract_interface_on_a_loop_thread_and_on_a_thread_with_no_loop()
    {
        using var loop = new OahuTestLoop();
        var (contract, model) = s_unregistered.Value;
        Assert.True(contract.IsDefined(typeof(OahuContractAttribute), inherit: false));
        const string expected = "No exporter is registered for contract 'App.Unregistered.IUnregisteredViewModel'.";

        Assert.Equal(expected, Assert.IsType<InvalidOperationException>(Record.Exception(() => Lookup(contract, model))).Message);
        Exception? withoutLoop = null;
        var worker = new Thread(() => withoutLoop = Record.Exception(() => Lookup(contract, model)));
        worker.Start();
        worker.Join();

        Assert.Equal(expected, Assert.IsType<InvalidOperationException>(withoutLoop).Message);
        loop.Finish();
    }

    // OahuExporter.Create for a contract known only at run time.
    private static OahuExporter Lookup(Type contract, object model) =>
        (OahuExporter)typeof(OahuExporter).GetMethod(nameof(OahuExporter.Create))!.MakeGenericMethod(contract)
            .Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, [model], culture: null)!;

    // A contract the generator never saw, and a view model that implements it. Every contract in this project's source
    // has an exporter or fails the build, so this one is declared as the program runs, in an assembly with no
    // registration.
    private static readonly Lazy<(Type Contract, object Model)> s_unregistered = new(() =>
    {
        var module = AssemblyBuilder
            .DefineDynamicAssembly(new AssemblyName("AdamE.Oahu.Generated.Tests.Unregistered"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("Unregistered");
        var declared = module.DefineType("App.Unregistered.IUnregisteredViewModel",
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        declared.SetCustomAttribute(new CustomAttributeBuilder(typeof(OahuContractAttribute).GetConstructor(Type.EmptyTypes)!, []));
        var contract = declared.CreateType();
        var model = module.DefineType("App.Unregistered.UnregisteredViewModel", TypeAttributes.Public | TypeAttributes.Sealed,
            typeof(object), [contract]);
        model.DefineDefaultConstructor(MethodAttributes.Public);
        return (contract, Activator.CreateInstance(model.CreateType())!);
    });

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
