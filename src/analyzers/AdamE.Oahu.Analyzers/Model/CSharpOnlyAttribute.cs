using System;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// Marks a fact of the model that only the C# generator reads. Native code is not generated from it, so it is not in
/// the canonical signature, and changing it changes neither the signature nor the contract hash.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class CSharpOnlyAttribute : Attribute;
