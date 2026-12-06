using AdamE.Oahu;

namespace NoSetterCases;

[OahuContract]
public interface IValid
{
    IOahuState<Snapshot> Current { get; }
    void Adjust(Reading reading);
    IOahuState<KeyedRow> Row { get; }
    IOahuState<ObsoletePropertyLabel> Label { get; }
    IOahuEvents<Stroke> Strokes { get; }
}

[OahuContract]
public interface IPositionalSetter
{
    IOahuState<OahuList<Envelope>> History { get; }
}

[OahuContract]
public interface IBaseSetter
{
    IOahuEvents<Signal> Signals { get; }
}

[OahuContract]
public interface ICaseIndexer
{
    void Apply(Command command);
}

[OahuContract]
public interface IComputedInit
{
    IOahuState<Caption> Current { get; }
}

[OahuContract]
public interface IExplicitPositionalInit
{
    IOahuState<Label> Current { get; }
}

[OahuContract]
public interface IVirtualPositionalInit
{
    IOahuState<Section> Current { get; }
}

[OahuContract]
public interface IRequiredPositionalInit
{
    IOahuState<RequiredLabel> Current { get; }
}

[OahuContract]
public interface IObsoletePositionalInit
{
    IOahuState<ObsoleteInitLabel> Current { get; }
}

[OahuContract]
public interface IHiddenPositionalInit
{
    IOahuState<Row> Current { get; }
}

[OahuContract]
public interface IReferencedInternalSetter
{
    IOahuState<InternalSetter> Current { get; }
}

[OahuContract]
public interface IMutableStruct
{
    void Adjust(MutableReading reading);
}

[OahuContract]
public interface IPrivateSetterInSource
{
    IOahuState<PrivateSetter> Current { get; }
}

[OahuContract]
public interface IPrivateSetterInValues
{
    IOahuState<ReferencedPrivateSetter> Current { get; }
}

// This declaration stays in the contract's compilation in both builds, so its private setter is always visible.
public sealed record PrivateSetter(int Value)
{
    public int Computed { get => Value; private set { } }
}
