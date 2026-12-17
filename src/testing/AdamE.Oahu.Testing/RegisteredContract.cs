using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// A contract interface with the one exporter registration its assembly has for it, and the model read from the
/// signature that registration records, with the contract model's own reader: the streams and members by number and
/// kind, as the native side sees them.
/// </summary>
internal sealed record RegisteredContract(Type Contract, string Signature, ContractModel Model)
{
    /// <summary>
    /// Reads the registration of <paramref name="contract"/>, as <see cref="OahuExporter.Create{TContract}"/> finds
    /// it, and its signature.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The contract has no registration or several, they cannot be read, or the signature is not one this package
    /// reads. The message names the contract and says why.
    /// </exception>
    [RequiresDynamicCode("Reads a contract's registration by a generic type made at run time.")]
    [RequiresUnreferencedCode("Reads a contract's registration and its signature by reflection.")]
    internal static RegisteredContract Read(Type contract)
    {
        var attribute = typeof(OahuExporterRegistrationAttribute<>).MakeGenericType(contract);
        Attribute[] registrations;
        try
        {
            // In the order of their type's full name, as the core reads them.
            registrations =
            [
                .. contract.Assembly.GetCustomAttributes(attribute)
                    .OrderBy(registration => registration.GetType().FullName, StringComparer.Ordinal),
            ];
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"The exporter registrations for contract '{contract}' could not be read.", exception);
        }

        var registration = registrations switch
        {
            [var only] => only,
            [] => throw new InvalidOperationException($"No exporter is registered for contract '{contract}'."),
            var several => throw new InvalidOperationException(
                $"{several.Length} exporters are registered for contract '{contract}': " +
                string.Join(", ", several.Select(each => $"'{each.GetType()}'")) + "."),
        };

        var signature = (string?)attribute.GetProperty(nameof(OahuExporterRegistrationAttribute<>.Signature))!
            .GetValue(registration) ?? "";
        var (model, problem) = ContractSignature.Parse(signature);
        if (model is null)
        {
            throw new InvalidOperationException(
                $"Exporter registration '{registration.GetType()}' for contract '{contract}' records a signature this " +
                $"testing package cannot read, at line {problem!.Line}: {problem.Message} Build the contract's " +
                "assembly with the same version of Oahu as the testing package.");
        }

        return new RegisteredContract(contract, signature, model);
    }
}
