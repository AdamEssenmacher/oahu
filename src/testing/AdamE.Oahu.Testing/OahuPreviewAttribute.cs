namespace AdamE.Oahu.Testing;

/// <summary>
/// Marks a preview fixture: a public static method that returns a view model, typed as its contract interface, in the
/// state a preview shows. <see cref="OahuPreviews.Capture(System.Reflection.Assembly, Stream)"/> calls it and keeps
/// what its screen first receives.
/// </summary>
/// <remarks>
/// <para>
/// The method takes no parameter, one <see cref="OahuTestLoop"/>, one <see cref="OahuScope"/>, or one of each in
/// either order. Without the loop it is called inside a run of a new test loop, so code after an
/// <see langword="await"/> in the view model resumes on the loop. With the loop it is called as a test body is,
/// outside a run, and can call <see cref="OahuTestLoop.Run(Action)"/>,
/// <see cref="OahuTestLoop.RunAsNativeCall(Action)"/> and
/// <see cref="OahuTestLoop.Mount{TContract}(TContract, IDisposable)"/> itself. A fixture fixes its own clock, IDs and
/// random values, so that each capture of it is the same.
/// </para>
/// <para>
/// A fixture takes the scope to give it to a view model that takes one, such as one that composes child screens. The
/// capture then builds the view model as a host does, so the view model belongs to the scope, and the preview's
/// screen owns the scope and closes it. The fixture creates no <see cref="Hosting.OahuScopeOwner"/> and disposes
/// nothing.
/// </para>
/// </remarks>
/// <param name="id">
/// The preview's ID, unique in the assembly by ordinal comparison. Null gives the contract's native name, a dot and
/// the method's name, such as <c>TasksViewModel.Seeded</c>.
/// </param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class OahuPreviewAttribute(string? id = null) : Attribute
{
    /// <summary>The preview's ID as given, or null for the default.</summary>
    public string? Id { get; } = id;

    /// <summary>The preview's title. Null gives the method's name with each underscore as a space.</summary>
    public string? Title { get; init; }
}
