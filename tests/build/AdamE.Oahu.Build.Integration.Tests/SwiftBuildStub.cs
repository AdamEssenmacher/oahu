namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>Stand-ins for xcodebuild and plutil that let MSBuild run the real Swift archive target.</summary>
internal static class SwiftBuildStub
{
    /// <summary>
    /// Returns the path of the log with one line per archive. A script named <c>during-archive</c> beside the log runs in
    /// each archive, before its products are written.
    /// </summary>
    internal static string Install(AppBuild app)
    {
        var tools = Directory.CreateDirectory(Path.Combine(app.Root, "stand-ins")).FullName;
        Tool(tools, "plutil", "exit 0");
        Tool(tools, "xcodebuild", """
            output= archive=
            while (( $# )); do
                case $1 in
                    -archivePath) archive=$2; shift ;;
                    -output) output=$2; shift ;;
                esac
                shift
            done
            if [[ -n $archive ]]; then
                echo archive >> "$(dirname "$0")/archives.log"
                during=$(dirname "$0")/during-archive
                if [[ -f $during ]]; then bash "$during" || exit 1; fi
                mkdir -p "$archive/Products/usr/local/lib/Screens.framework"
                touch "$archive/Products/usr/local/lib/Screens.framework/Info.plist"
            else
                mkdir -p "$output" && touch "$output/Info.plist"
            fi
            """);
        app.Variables["PATH"] = $"{tools}:{Environment.GetEnvironmentVariable("PATH")}";
        return Path.Combine(tools, "archives.log");
    }

    private static void Tool(string folder, string name, string body)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
