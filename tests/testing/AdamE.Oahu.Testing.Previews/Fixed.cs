namespace AdamE.Oahu.Testing.Previews;

/// <summary>
/// A screen whose streams are each kind a fixed model treats apart: values that must be given, and a nullable value,
/// a list, a nullable list and a keyed list, which have a value without one; with events and methods.
/// </summary>
[OahuContract]
public interface IDefaultsViewModel
{
    IOahuState<int> Count { get; }
    IOahuState<int?> Maybe { get; }
    IOahuState<OahuList<string>> Names { get; }
    IOahuState<OahuList<string>?> MaybeNames { get; }
    IOahuEditable<string> Title { get; }
    IOahuEditable<string?> Note { get; }
    IOahuEditable<Level> Size { get; }
    IOahuState<Shape> Outline { get; }
    IOahuEvents<OahuUnit> Sent { get; }
    IOahuKeyedList<CardRow> Cards { get; }

    void Reset();
    void Rename(string title);
    Task Save();
    Task Load(CancellationToken cancellation);
}

/// <summary>A screen whose every stream has a value without being given one.</summary>
[OahuContract]
public interface IOptionalViewModel
{
    IOahuState<string?> Note { get; }
    IOahuKeyedList<CardRow> Cards { get; }
}

/// <summary>A screen of a state and an editable of a double, whose zero has a sign.</summary>
[OahuContract]
public interface ISignedViewModel
{
    IOahuState<double> Shown { get; }
    IOahuEditable<double> Amount { get; }
}
