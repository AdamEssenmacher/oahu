using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AdamE.Oahu.Cli;

/// <content>The Gradle module of an Android app's screens.</content>
internal sealed partial class Initialization
{
    private const string GradleDeclaration = "<OahuGradleModule Include=\"<folder>\" Package=\"<kotlin.package>\" />";

    // The folder of the starter Gradle build, in the project's folder, and its one module.
    private const string GradleRoot = "OahuAndroid";
    private const string GradleModuleFolder = GradleRoot + "/Screens";

    // The binding packages the starter module's Compose libraries need in the .NET app.
    private static readonly string[] Bindings = ["Xamarin.AndroidX.Activity.Compose", "Xamarin.AndroidX.Compose.Material3"];

    private const string OahuPackage = "com.adamessenmacher.oahu";

    // The names Windows reserves for devices, in any letter case, as the build lists them.
    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "AUX", "CON", "NUL", "PRN",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    // Words a segment of a Kotlin package cannot be: Kotlin's hard keywords and Java's, since the module's R class and
    // its namespace are Java names too.
    private static readonly HashSet<string> Reserved =
    [
        .. ("abstract as assert boolean break byte case catch char class const continue default do double else enum extends " +
            "false final finally float for fun goto if implements import in instanceof int interface is long native new null " +
            "object package private protected public return short static strictfp super switch synchronized this throw throws " +
            "transient true try typealias typeof val var void volatile when while _").Split(' '),
    ];

    // An app that declares a Gradle module keeps it. One that declares none gets a Gradle build of its own in
    // OahuAndroid, apart from any files the app has: the reference app's wrapper, settings and version catalog, and a
    // module named Screens with one source file. The .NET app then needs the bindings of two Compose libraries.
    private void GradleModule()
    {
        var given = _arguments["--kotlin-package"];
        if (given is not null && PackageProblem(given) is { } problem)
            throw new UsageException($"--kotlin-package takes a Kotlin package of the app's own, such as com.example.shop, and '{given}' cannot be one: {problem}.");

        // A module the app declares is the app's own, and init checks nothing about it: the build does, and reports
        // what is wrong with it under its own IDs. All that is refused is an option that would then do nothing.
        if (_host.Modules.Length > 0)
        {
            if (given is not null && _host.Modules.All(module => module.Package != given))
                throw Conflict($"The app declares its Gradle module with the Kotlin package {_host.Modules[0].Package}, and init does not change a module the app declares. Leave --kotlin-package out, or move the module's Kotlin to {given} and change the declaration first.");
            return;
        }

        var package = given ?? _host.ApplicationId;
        if (package is null || PackageProblem(package) is not null)
        {
            throw new UsageException("Name the Kotlin package of the screens with --kotlin-package: " +
                (package is null ? "the app states no application ID to take it from." : $"the app's application ID, {package}, cannot be one: {PackageProblem(package)}."));
        }

        NoModuleSettings(GradleDeclaration);
        var assembly = typeof(Initialization).Assembly;
        const string prefix = "Android/";
        foreach (var resource in assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var content = new MemoryStream();
            stream.CopyTo(content);
            var file = resource[prefix.Length..];
            Seed($"{GradleRoot}/{file}", content.ToArray(), GradleDeclaration, executable: file == "gradlew");
        }

        Seed($"{GradleModuleFolder}/build.gradle.kts", ModuleScript(package), GradleDeclaration);
        Seed($"{GradleModuleFolder}/src/main/kotlin/Screens.kt", $"package {package}\n\n// For each contract, add a composable named after its model, such as CounterViewModelScreen.", GradleDeclaration);
        Seed($"{GradleRoot}/.gitignore", ".gradle/\n.kotlin/\nbuild/\nlocal.properties\noahu.local.properties\nScreens/src/main/kotlin/generated/\nScreens/src/debug/kotlin/generated/", GradleDeclaration);

        // Gradle reads its whole folder: a settings script or a build script of the app's own in it changes what the
        // starter builds. So the folder holds the starter's files and nothing else, as after a run that stopped, which can
        // also leave a temporary file of init's own.
        var root = Path.GetFullPath(GradleRoot, _host.Folder);
        if (Directory.Exists(root) && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).FirstOrDefault(file => !_starter.Contains(file) && !IsTemporary(file)) is { } own)
            throw Conflict($"{own} is already there, and init writes its Gradle starter into a folder with nothing else in it. To use a native module of your own, declare it in the project with {GradleDeclaration}, then run init again.");
        foreach (var binding in Bindings)
            Package(binding, BindingVersion(binding), oahu: false);
        _module = new XElement("OahuGradleModule", new XAttribute("Include", GradleModuleFolder), new XAttribute("Package", package));
    }

    // Why a name cannot be the screens' Kotlin package, or null when it can. The build refuses a package too, in
    // KotlinNames.PackageProblem of AdamE.Oahu.Build, and everything that refuses is refused here, before a file is
    // written with the name in it. This rule asks for more in two ways: two names at least, as an Android namespace
    // has, and no Java keyword, as the namespace is a Java package too.
    internal static string? PackageProblem(string name)
    {
        var names = name.Split('.');
        if (!Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)+\z", RegexOptions.CultureInvariant))
            return "a package is two names or more set apart by dots, each an ASCII letter or an underscore and then ASCII letters, digits and underscores";
        if (names.FirstOrDefault(Reserved.Contains) is { } keyword)
            return $"{keyword} is a Kotlin or Java keyword";
        if (names.Any(part => part.All(c => c == '_')))
            return "a name made only of underscores is not one in Kotlin";
        if (names[0] is "kotlin" or "kotlinx" or "java" or "android" or "androidx")
            return $"the package {names[0]} and the packages inside it are not an app's";
        if (name.Equals(OahuPackage, StringComparison.OrdinalIgnoreCase) || name.StartsWith(OahuPackage + ".", StringComparison.OrdinalIgnoreCase))
            return $"the package {OahuPackage} and the packages inside it are Oahu's own";
        if (names.FirstOrDefault(part => Devices.Contains(part)) is { } device)
            return $"{device} is a folder of the generated files, and Windows reserves that name for a device";
        return null;
    }

    // The version of a binding package that the reference app builds with, whose version catalog the starter shares.
    private static string BindingVersion(string id)
    {
        using var stream = typeof(Initialization).Assembly.GetManifestResourceStream("ReferenceApp.Android.csproj")!;
        return XDocument.Load(stream).Descendants("PackageReference").Single(reference => (string?)reference.Attribute("Include") == id).Attribute("Version")!.Value;
    }

    // The module's build script. It is the tool's own, modelled on the reference app's module, and names entries of
    // the reference app's version catalog, which is written beside it: a test checks that each one is there.
    private static string ModuleScript(string package) => $$"""
        plugins {
            alias(libs.plugins.android.library)
            alias(libs.plugins.kotlin.compose)
        }

        android {
            namespace = "{{package}}"
            compileSdk = 37

            defaultConfig {
                minSdk = 28
            }
            buildFeatures { compose = true }
            // The C# fixture is optional and its generated catalog is removed when previews are disabled.
            if (!fileTree("src/debug/kotlin/generated").matching { include("**/*Previews.kt") }.isEmpty) {
                sourceSets.named("debug") { kotlin.directories.add("src/preview/kotlin") }
            }
            compileOptions {
                sourceCompatibility = JavaVersion.VERSION_17
                targetCompatibility = JavaVersion.VERSION_17
            }
        }

        kotlin {
            compilerOptions {
                jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
                allWarningsAsErrors.set(true)
            }
        }

        dependencies {
            implementation(oahu.compose)
            implementation(libs.compose.ui)
            implementation(libs.compose.foundation)
            implementation(libs.material3)
            implementation(libs.activity.compose)
            implementation(libs.lifecycle.runtime)
            implementation(libs.savedstate.compose)

            // Only Android Studio needs the preview renderer. Keep it out of the .NET app's AAR dependencies.
            debugCompileOnly(libs.compose.tooling.preview)
            if (!providers.environmentVariable("OAHU_GRADLE_ROOT").isPresent) {
                debugRuntimeOnly(libs.compose.tooling)
            }
        }
        """;
}
