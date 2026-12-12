using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The source file of one contract's screen provider: <c>public class NScreenProvider : OahuScreenProvider</c> in the
/// fixed package <see cref="Package"/>, which the Android host finds by the exporter's contract name alone and creates
/// with its no-argument constructor. It builds the model <c>N</c> over the host's port and shows the app's own screen,
/// <c>@Composable fun NScreen(model: N)</c>, which the app writes in the run's package.
/// </summary>
/// <remarks>
/// The provider calls the app's screen by name, so an app without it fails to compile the generated provider, at build
/// time, rather than failing when the screen is first shown. The provider is a final class with a public no-argument
/// constructor and no state; the runtime's consumer rule keeps every class that implements the interface, with that
/// constructor. Its contract hash is the contract's unsigned 64-bit hash, written as the signed <c>Long</c> of the
/// same 64 bits, with the hexadecimal form in a comment; the one hash with no <c>Long</c> literal is
/// <c>Long.MIN_VALUE</c>. Its <c>createScreen</c> checks that it runs on the Android UI thread, constructs the model,
/// whose construction closes the connection if a stream fails to open, and closes the model if the screen's handle
/// fails to build, with a failure to close added to that failure as suppressed.
/// </remarks>
internal static class KotlinScreenProvider
{
    /// <summary>The package of every screen provider, which the Android host looks a provider up in.</summary>
    internal const string Package = "com.adamessenmacher.oahu.screens";

    private const string Indent = "    ";

    private static readonly KotlinSymbol Context = new("android.content", "Context");
    private static readonly KotlinSymbol Looper = new("android.os", "Looper");
    private static readonly KotlinSymbol Throwable = new("kotlin", "Throwable");
    private static readonly KotlinSymbol Check = new("kotlin", "check");
    private static readonly KotlinSymbol OahuComposeScreen = new("com.adamessenmacher.oahu.compose", "OahuComposeScreen");
    private static readonly KotlinSymbol OahuScreenHandle = new("com.adamessenmacher.oahu.compose.abi", "OahuScreenHandle");
    private static readonly KotlinSymbol OahuScreenProvider = new("com.adamessenmacher.oahu.compose.abi", "OahuScreenProvider");

    /// <summary>The name of the app's screen for a model: the model's name and <c>Screen</c>.</summary>
    internal static string ScreenName(string nativeName) => nativeName + "Screen";

    /// <summary>The name of a model's provider class: the model's name and <c>ScreenProvider</c>.</summary>
    internal static string ClassName(string nativeName) => nativeName + "ScreenProvider";

    /// <summary>The file's text.</summary>
    /// <param name="package">The package the run generates the model into, where the app writes its screen.</param>
    /// <param name="providers">Every provider class the run generates, the declarations of the file's own package.</param>
    /// <param name="model">The contract.</param>
    internal static string Source(string package, IReadOnlySet<string> providers, ContractModel model)
    {
        // The file's package holds the run's providers, so an import of the same spelling takes an alias. The model and
        // the screen are in the run's package and imported, which a provider of their spelling cannot hide.
        var imports = new KotlinImports(Package, providers, new HashSet<string>(StringComparer.Ordinal));
        var self = ClassName(model.NativeName);
        var modelName = imports.External(new KotlinSymbol(package, model.NativeName));
        var screen = imports.External(new KotlinSymbol(package, ScreenName(model.NativeName)));
        var context = imports.External(Context);
        var port = imports.External(KotlinSymbol.OahuPort);
        var handle = imports.External(OahuScreenHandle);
        var throwable = imports.External(Throwable);
        var hash = model.Hash;

        var body = new StringBuilder()
            .Append("/**\n")
            .Append(" * The screen provider of the contract ").Append(model.NativeName)
            .Append(", which the Android host finds by its name. It shows the app's\n")
            .Append(" * screen, which the app writes in the model's package:\n")
            .Append(" *\n")
            .Append(" * ```\n")
            .Append(" * @Composable\n")
            .Append(" * fun ").Append(ScreenName(model.NativeName)).Append("(model: ").Append(model.NativeName).Append(")\n")
            .Append(" * ```\n")
            .Append(" */\n")
            .Append("public class ").Append(self).Append(" : ").Append(imports.External(OahuScreenProvider)).Append(" {\n")
            .Append(Indent).Append("// 0x").Append(ContractSignatureText(hash)).Append(", the contract's hash.\n")
            .Append(Indent).Append("override val contractHash: ").Append(imports.External(KotlinSymbol.Long)).Append(" get() = ")
            .Append(HashLiteral(hash, imports.External(KotlinSymbol.Long)))
            .Append("\n\n")
            .Append(Indent).Append("override fun createScreen(context: ").Append(context).Append(", port: ").Append(port).Append("): ").Append(handle).Append(" {\n")
            .Append(Indent + Indent).Append(imports.External(Check)).Append('(').Append(imports.External(Looper)).Append(".myLooper() === ").Append(imports.External(Looper))
            .Append(".getMainLooper()) { \"Create a screen on the Android UI thread.\" }\n")
            .Append(Indent + Indent).Append("val model = ").Append(modelName).Append("(port)\n")
            .Append(Indent + Indent).Append("try {\n")
            .Append(Indent + Indent + Indent).Append("return ").Append(imports.External(OahuComposeScreen)).Append("(context, model::_close) { ")
            .Append(screen).Append("(model) }\n")
            .Append(Indent + Indent).Append("} catch (failure: ").Append(throwable).Append(") {\n")
            .Append(Indent + Indent + Indent).Append("// The build failure is what the caller sees. A failure to close the model travels with it.\n")
            .Append(Indent + Indent + Indent).Append("try {\n")
            .Append(Indent + Indent + Indent + Indent).Append("model._close()\n")
            .Append(Indent + Indent + Indent).Append("} catch (cleanup: ").Append(throwable).Append(") {\n")
            .Append(Indent + Indent + Indent + Indent).Append("if (cleanup !== failure) failure.addSuppressed(cleanup)\n")
            .Append(Indent + Indent + Indent).Append("}\n")
            .Append(Indent + Indent + Indent).Append("throw failure\n")
            .Append(Indent + Indent).Append("}\n")
            .Append(Indent).Append("}\n")
            .Append("}\n");

        var text = new StringBuilder()
            .Append("// Generated by Oahu from a contract's signature, whose hash it carries. Do not edit.\n");
        foreach (var line in model.Signature.Split('\n').Where(line => line.Length > 0))
            text.Append("// ").Append(line).Append('\n');
        text.Append('\n')
            .Append("package ").Append(Package).Append('\n')
            .Append('\n');
        foreach (var line in imports.Lines())
            text.Append(line).Append('\n');
        return text.Append('\n').Append(body).ToString();
    }

    /// <summary>
    /// A hash as a Kotlin <c>Long</c> of the same 64 bits: a decimal literal, negative from 2^63 up, and
    /// <c>Long.MIN_VALUE</c> for 2^63, whose negative has no literal.
    /// </summary>
    /// <param name="hash">The contract's hash.</param>
    /// <param name="longName">The file's spelling of <c>kotlin.Long</c>.</param>
    internal static string HashLiteral(ulong hash, string longName) => hash == 0x8000_0000_0000_0000UL
        ? longName + ".MIN_VALUE"
        : unchecked((long)hash).ToString(CultureInfo.InvariantCulture) + "L";

    private static string ContractSignatureText(ulong hash) => hash.ToString("x16", CultureInfo.InvariantCulture);
}
