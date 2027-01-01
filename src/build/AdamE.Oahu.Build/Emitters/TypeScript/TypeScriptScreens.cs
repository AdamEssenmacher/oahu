using System.Text;

namespace AdamE.Oahu.Build.Emitters.TypeScript;

/// <summary>
/// The source file of a run's screens: <c>oahu/screens.ts</c>, whose constant <c>screens</c> holds every model's class
/// of the run by its contract's native name, each as the <c>OahuScreenProvider</c> of its model. A host finds a
/// contract's provider in it, and an app that gives it a screen for each of its keys has one for every contract.
/// </summary>
/// <remarks>
/// The file is in a folder of its own, whose name starts with a lower-case letter, so its path is no type's or model's
/// on any file system: those files are in the output folder itself, and each stem starts with an upper-case letter. It
/// is the one file of a run that is about no single contract.
/// </remarks>
internal static class TypeScriptScreens
{
    /// <summary>The folder of the file, in the output folder.</summary>
    internal const string Folder = "oahu";

    /// <summary>The file's stem, and the name of its constant.</summary>
    internal const string Name = "screens";

    /// <summary>The file's text.</summary>
    /// <param name="runtime">The runtime's module.</param>
    /// <param name="models">The native names of the models the run generates, in ordinal order.</param>
    internal static string Source(string runtime, IReadOnlyList<string> models)
    {
        var imports = new TypeScriptImports(runtime, "", models.ToHashSet(StringComparer.Ordinal));
        var provider = imports.Type("OahuScreenProvider");
        var body = new StringBuilder();
        TypeScriptText.Doc(body, "",
            "Every model of the run, by its contract's native name, each as the provider of its screen: what a host finds a contract's " +
            "model in, and the contracts an app writes a screen for.");
        body.Append("export const ").Append(Name).Append(": {\n");
        foreach (var model in models)
            body.Append("  readonly ").Append(model).Append(": ").Append(provider).Append('<').Append(imports.Generated(model)).Append(">;\n");
        body.Append("} = {\n");
        foreach (var model in models)
            body.Append("  ").Append(model).Append(": ").Append(model).Append(",\n");
        body.Append("};\n");
        return TypeScriptText.Header(null).Append(imports.Lines("../")).Append('\n').Append(body).ToString();
    }
}
