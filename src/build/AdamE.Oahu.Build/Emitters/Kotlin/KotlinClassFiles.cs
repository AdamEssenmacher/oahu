using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The class files the Kotlin compiler writes for each file the emitter generates, by name, as a build writes them to a
/// folder before it packages them: each top-level class, and each nested class as the outer class's name, <c>$</c> and
/// its own. A lambda is compiled to a method, not a class; a <c>Task</c> method's suspend form makes one suspend call,
/// its last, which the compiler calls in its place with the form's own continuation, so it has no continuation class;
/// and no generated <c>when</c> is over an enum of another class. So the compiler adds no class of its own. The JVM
/// conformance module lists the class files its build wrote and compares them with these, so the prediction cannot
/// drift from the compiler.
/// </summary>
internal static class KotlinClassFiles
{
    /// <summary>
    /// The longest name a class file may have: the 255 bytes of a file name on the usual file systems, APFS, ext4 and
    /// NTFS, whose 255 UTF-16 units are 255 bytes of the ASCII a contract's names are.
    /// </summary>
    internal const int MaxNameLength = 255;

    private const string Extension = ".class";

    /// <summary>
    /// The name Windows reserves for a device that a file's name is before its first dot, in the letter case of
    /// <see cref="NativeSourceWriter.ReservedFileStems"/>, the one list of them; or null. Letter case is ignored, with the
    /// ASCII mapping, as Windows ignores it: <c>Aux.class</c>, <c>aux.class</c> and <c>AUX.class</c> are each the device
    /// AUX, and <c>Auxiliary.class</c>, <c>Com10.class</c> and <c>Aux$Case.class</c> are files.
    /// </summary>
    internal static string? DeviceName(string fileName)
    {
        var dot = fileName.IndexOf('.', StringComparison.Ordinal);
        var stem = dot < 0 ? fileName : fileName[..dot];
        return NativeSourceWriter.ReservedFileStems.FirstOrDefault(device => AsciiEquals(device, stem));
    }

    private static bool AsciiEquals(string left, string right) =>
        left.Length == right.Length && left.Zip(right).All(pair => AsciiUpper(pair.First) == AsciiUpper(pair.Second));

    private static char AsciiUpper(char c) => c is >= 'a' and <= 'z' ? (char)(c - ('a' - 'A')) : c;

    /// <summary>A record's, a union's or an enum's class files, with its codec's, each with what it is for.</summary>
    internal static IEnumerable<(string Name, string? Case)> Of(NamedTypeModel type)
    {
        yield return (type.Name + Extension, null);
        if (type.Kind == NamedKind.Union)
        {
            foreach (var @case in type.Cases)
                yield return ($"{type.Name}${@case.Name}{Extension}", @case.Name);
        }

        yield return (type.Name + "Codec" + Extension, null);
    }

    /// <summary>A preview catalog's class files: its enum alone, as no entry has a body.</summary>
    internal static IEnumerable<string> OfCatalog(ContractModel model) => [KotlinCatalog.Name(model.NativeName) + Extension];

    /// <summary>A model's class files: the model, its companion object, its preview and the holders its streams use.</summary>
    internal static IEnumerable<string> Of(ContractModel model)
    {
        var kinds = model.Streams.Select(stream => stream.Kind).ToHashSet();
        var name = model.NativeName;
        yield return name + Extension;
        yield return $"{name}$Companion{Extension}";
        yield return $"{name}$Preview{Extension}";
        if (kinds.Contains(StreamKind.State) || kinds.Contains(StreamKind.Editable))
            yield return $"{name}$_Value{Extension}";
        if (kinds.Contains(StreamKind.Editable))
            yield return $"{name}$_Editable{Extension}";
        if (kinds.Contains(StreamKind.KeyedList))
            yield return $"{name}$_Rows{Extension}";
    }

    /// <summary>
    /// A model's screen provider's class files, as an Android build with the Compose compiler writes them: the provider,
    /// and the composable lambda it hands the screen, which the Compose compiler makes a class of its own.
    /// </summary>
    internal static IEnumerable<string> OfProvider(ContractModel model)
    {
        var name = KotlinScreenProvider.ClassName(model.NativeName);
        yield return name + Extension;
        yield return $"{name}$createScreen$2{Extension}";
    }
}
