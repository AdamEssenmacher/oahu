using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>The contract of a child screen that a parent view model composes.</summary>
[OahuContract]
internal interface IComposedChildViewModel
{
    IOahuState<string> Title { get; }
}

/// <summary>The contract of a parent screen that holds its child's mount in its scope.</summary>
[OahuContract]
internal interface IComposedParentViewModel
{
    IOahuState<long> ChildId { get; }
}

/// <summary>
/// A parent view model composing a child screen through the test loop's stand-in mount, which takes the exporter the
/// generator registered for the child's contract.
/// </summary>
public sealed class ComposedScreenTests
{
    [Fact]
    public void A_parent_view_model_composes_a_child_through_a_stand_in_mount_of_the_generated_registration()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        var parent = new ParentViewModel(child => test.Mount<IComposedChildViewModel>(child, owned));
        var ids = new List<long>();
        using var watching = parent.ChildId.Subscribe(new Recorder(ids));

        test.RunAsNativeCall(parent.OpenChild);

        var mount = parent.Child!;
        Assert.Equal(OahuMountState.Open, mount.State);
        Assert.True(mount.Id > 0);
        Assert.Equal([0, mount.Id], ids);

        test.RunAsNativeCall(parent.CloseChild);

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(1, owned.Disposals);
        Assert.Equal([0, mount.Id, 0], ids);
        test.Finish();
    }

    [Fact]
    public void A_parent_mounted_with_a_scope_of_the_generated_registration_closes_its_child_when_its_mount_closes()
    {
        using var test = new OahuTestLoop();
        ScopedParentViewModel? parent = null;
        var parentMount = test.Mount<IComposedParentViewModel>(scope =>
            parent = new ScopedParentViewModel(scope, child => test.Mount<IComposedChildViewModel>(child)));

        test.RunAsNativeCall(parent!.OpenChild);

        var child = parent.Child!;
        Assert.Equal(OahuMountState.Open, child.State);
        Assert.Equal(child.Id, parent.ChildId.Current);
        parentMount.Dispose();
        Assert.Equal(OahuMountState.Closed, parentMount.State);
        Assert.Equal(OahuMountState.Closed, child.State);
        test.Finish();
    }

    /// <summary>A parent that opens one child screen, publishes its mount ID, and closes the mount it holds.</summary>
    private sealed class ParentViewModel(Func<IComposedChildViewModel, OahuMount> mountChild)
    {
        public StateSource<long> ChildId { get; } = new(0);

        public OahuMount? Child { get; private set; }

        public void OpenChild()
        {
            Child = mountChild(new ChildViewModel());
            ChildId.Set(Child.Id);
        }

        public void CloseChild()
        {
            Child!.Dispose();
            ChildId.Set(0);
        }
    }

    /// <summary>A parent that opens one child screen and leaves its mount to the scope.</summary>
    private sealed class ScopedParentViewModel(OahuScope scope, Func<IComposedChildViewModel, OahuMount> mountChild)
        : IComposedParentViewModel
    {
        private readonly StateSource<long> _childId = new(0);

        public IOahuState<long> ChildId => _childId;

        public OahuMount? Child { get; private set; }

        public void OpenChild()
        {
            Child = scope.Add(mountChild(new ChildViewModel()));
            _childId.Set(Child.Id);
        }
    }

    private sealed class ChildViewModel : IComposedChildViewModel
    {
        public IOahuState<string> Title { get; } = new StateSource<string>("Child");
    }

    private sealed class Owned : IDisposable
    {
        public int Disposals { get; private set; }

        public void Dispose() => Disposals++;
    }

    private sealed class Recorder(List<long> values) : IObserver<long>
    {
        public void OnNext(long value) => values.Add(value);

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}
