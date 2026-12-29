using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AdamE.Oahu.Cli;

internal sealed partial class Initialization
{
    private static readonly HashSet<string> Reserved =
        ("abstract actual as assert boolean break byte case catch char class const continue default do double else enum " +
         "extends false final finally float for fun goto if implements import in instanceof int interface is long native " +
         "new null object package private protected public return short static strictfp super switch synchronized this " +
         "throw throws transient true try typealias typeof val var void volatile when while _").Split(' ').ToHashSet();

    partial void ConfigureAndroid(ref SetupState state, XElement items, Dictionary<string, string> packages)
    {
        var existing = host.Modules.SingleOrDefault();
        string segment = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]", "");
        if (segment.Length == 0 || char.IsDigit(segment[0]) || Reserved.Contains(segment))
            segment = "app" + segment;
        string package = state.KotlinPackage ?? existing?.Name ?? "com.oahu." + segment;
        if (!Regex.IsMatch(package, @"\A[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)+\z") ||
            package.Split('.').Any(Reserved.Contains))
            throw new Usage("Choose a dotted --kotlin-package without Kotlin or Java keywords.");
        if (existing is not null)
        {
            if (existing.Name != package || NativeEvidence.GradleRoot(existing.Path) is null ||
                !new[] { "build.gradle.kts", "build.gradle" }.Any(file => File.Exists(Path.Combine(existing.Path, file))))
                throw new InvalidDataException("Check the existing OahuGradleModule, Kotlin package and Gradle settings.");
            nextSteps.Add($"Add composables to the existing module {existing.Path} in package {package}.");
        }
        else
        {
            const string folder = "OahuAndroid";
            const string module = folder + "/Screens";
            bool rerun = state.Scaffold == module;
            var assembly = typeof(Initialization).Assembly;
            const string prefix = "InitAndroid/";
            foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal))
            {
                string file = resource[prefix.Length..];
                using var source = assembly.GetManifestResourceStream(resource)!;
                using var output = new MemoryStream();
                source.CopyTo(output);
                Seed($"{folder}/{file}", output.ToArray(), rerun, file == "gradlew");
            }
            Seed($"{module}/build.gradle.kts", Utf8.GetBytes(ModuleScript(package) + "\n"), rerun);
            Seed($"{module}/src/main/kotlin/Screens.kt", Utf8.GetBytes($"package {package}\n\n// Implement <Model>Screen(model: <Model>) composables in this package.\n"), rerun);
            Seed($"{folder}/.gitignore", Utf8.GetBytes(".gradle/\n.kotlin/\nbuild/\nlocal.properties\noahu.local.properties\nScreens/src/main/kotlin/generated/\nScreens/src/debug/kotlin/generated/\n"), rerun);
            items.Add(new XElement("OahuGradleModule", new XAttribute("Include", module), new XAttribute("Package", package)));
            state = state with { Scaffold = module };
            packages.Add("Xamarin.AndroidX.Activity.Compose", "1.13.0.1");
            packages.Add("Xamarin.AndroidX.Compose.Material3", "1.4.0.3");
            nextSteps.Add($"Add composables under {module}/src/main/kotlin in package {package}.");
        }
        state = state with { KotlinPackage = package };
        nextSteps.Add($"dotnet tool run oahu versions --project {Inspection.Quote(host.Project)} --align-android --dry-run");
        nextSteps.Add("Pass a ComponentActivity and model to OahuScreens.CreateContainer<IYourContract>(activity, model). Mount its View and dispose the container on teardown.");
    }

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
