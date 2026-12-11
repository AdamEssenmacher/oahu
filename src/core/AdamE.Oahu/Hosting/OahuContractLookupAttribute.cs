namespace AdamE.Oahu.Hosting;

/// <summary>
/// Marks a method's type parameter as the contract whose registered exporter the method looks up, as
/// <see cref="OahuExporter.Create{TContract}"/> does, so that OAHU100 warns where a caller lets C# infer a class that
/// has no exporter registration.
/// </summary>
/// <remarks>
/// For hosts and others that wrap the lookup, such as a method that takes a view model, infers the contract from it,
/// and passes it to <see cref="OahuExporter.Create{TContract}"/>. A method that overrides or implements a method with a
/// marked type parameter is a lookup too. Oahu's analyzer reads it only on a method's type parameter; on a type's or an
/// extension block's type parameter it is ignored. It changes nothing at run time.
/// </remarks>
[AttributeUsage(AttributeTargets.GenericParameter, AllowMultiple = false, Inherited = false)]
public sealed class OahuContractLookupAttribute : Attribute;
