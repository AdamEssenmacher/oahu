using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;

namespace AdamE.Oahu.Build.PreviewRunner;

/// <summary>
/// Captures the preview fixtures of one assembly: <c>dotnet exec --depsfile &lt;fixtures&gt;.deps.json --runtimeconfig
/// &lt;this&gt;.runtimeconfig.json [--additionalprobingpath &lt;folder&gt;...] AdamE.Oahu.Build.PreviewRunner.dll
/// &lt;fixtures.dll&gt; &lt;capture.json&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// It pins the invariant culture, and sets nothing else: the time zone is the caller's, as the build's TZ. It loads the
/// fixtures' assembly, and calls <c>OahuPreviews.Capture</c> of the AdamE.Oahu.Testing that the fixtures' dependencies
/// file resolves, by reflection, so the capture is the one of the version the fixtures were built with.
/// </para>
/// <para>
/// The capture is written beside its path under a staged name and moved into place once every fixture was captured,
/// so a run that fails, or is ended, leaves no capture, and a capture that was there before is deleted first.
/// </para>
/// <para>
/// <b>Exit codes.</b> 0 when every fixture was captured; 1 when one or more failed, each one an error line; 2 for any
/// other error: of the command line, an assembly that cannot be loaded, or an AdamE.Oahu.Testing without
/// <c>OahuPreviews.Capture</c>. Each error is a line on standard output as MSBuild reads one from a tool:
/// <c>/abs/App.Previews.dll : error OAHU260: …</c>. What a failed fixture threw follows, as plain lines.
/// </para>
/// </remarks>
internal static class PreviewRunner
{
    private const string Id = "OAHU260";

    private const string Testing = "AdamE.Oahu.Testing";

    // Ends the process with the exit code, so that a foreground thread a fixture left running cannot keep it alive.
    internal static void Main(string[] args) => Environment.Exit(Run(args));

    private static int Run(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
            NewLine = "\n",
        };

        if (args.Length != 2)
        {
            Error(output, "oahu-previews", "the preview runner takes the fixtures' assembly and the capture's path.");
            return 2;
        }

        var fixturesPath = Path.GetFullPath(args[0]);
        var capturePath = Path.GetFullPath(args[1]);
        var staged = capturePath + ".staged";
        File.Delete(capturePath);
        File.Delete(staged);

        MethodInfo capture;
        Assembly fixtures;
        try
        {
            fixtures = AssemblyLoadContext.Default.LoadFromAssemblyPath(fixturesPath);
            Assembly testing;
            try
            {
                testing = Assembly.Load(new AssemblyName(Testing));
            }
            catch (FileNotFoundException)
            {
                Error(output, fixturesPath, $"the preview project references no {Testing}, whose OahuPreviews captures its fixtures. Reference the {Testing} package.");
                return 2;
            }

            var found = testing.GetType($"{Testing}.OahuPreviews")?.GetMethod(
                "Capture", BindingFlags.Public | BindingFlags.Static, [typeof(Assembly), typeof(Stream)]);
            if (found is null)
            {
                Error(output, fixturesPath, $"the preview project's {Testing} {testing.GetName().Version} has no OahuPreviews.Capture. Reference a version of the {Testing} package that captures previews.");
                return 2;
            }

            capture = found;
        }
        catch (Exception notLoaded) when (notLoaded is IOException or BadImageFormatException)
        {
            Error(output, fixturesPath, $"the preview fixtures could not be loaded: {notLoaded.GetType()}: {FirstLine(notLoaded.Message)}");
            return 2;
        }

        try
        {
            using (var stream = File.Create(staged))
                capture.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [fixtures, stream], CultureInfo.InvariantCulture);
            File.Move(staged, capturePath, overwrite: true);
            return 0;
        }
        catch (InvalidOperationException failed)
        {
            File.Delete(staged);

            // The message's first line counts the fixtures that failed, and each line after it is one of them.
            // A message of one line is of the assembly, as one whose types cannot all be loaded.
            var lines = failed.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 1)
                Error(output, fixturesPath, lines[0]);
            foreach (var line in lines.Skip(1))
                Error(output, fixturesPath, $"the preview fixture {line}");
            if (failed.InnerException is { } thrown)
                output.WriteLine(thrown.ToString().ReplaceLineEndings("\n"));
            return 1;
        }
    }

    // One error, in the form MSBuild reads from a tool, on one line.
    private static void Error(StreamWriter output, string origin, string message) =>
        output.WriteLine($"{origin} : error {Id}: {message.ReplaceLineEndings(" ")}");

    private static string FirstLine(string text) => text.Split('\n', 2)[0].TrimEnd('\r');
}
