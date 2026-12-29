using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal static partial class PreviewRun
{
    static partial void RegisterAndroid(Dictionary<string, Renderer> renderers) =>
        renderers.Add("android", new("_OahuGradleLocalProperties", RenderAndroid));

    private static object RenderAndroid(PreviewRequest request)
    {
        var module = request.Module;
        if (!Regex.IsMatch(module.Name, @"\A[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*\z"))
            throw new InvalidOperationException("Expected a Kotlin package identifier.");
        var root = new DirectoryInfo(module.Path);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "settings.gradle.kts")) &&
               !File.Exists(Path.Combine(root.FullName, "settings.gradle")))
            root = root.Parent;
        if (root is null)
            throw new InvalidOperationException("Cannot find the Gradle settings file.");
        var relative = Path.GetRelativePath(root.FullName, module.Path);
        string task = relative == "." ? ":testDebugUnitTest" :
            ":" + relative.Replace(Path.DirectorySeparatorChar, ':') + ":testDebugUnitTest";
        if (!Regex.IsMatch(task, @"\A(:[A-Za-z0-9_.-]+)+\z"))
            throw new InvalidOperationException($"Unsupported Gradle module path: {relative}.");
        var work = request.Work;
        request.Write("src/PreviewTest.kt", KotlinTest(module.Name, request.Fixture.Model));
        request.Write("render.gradle", InitScript(request));
        // Pass fixture values in the script so Gradle never interprets them as switches.
        string[] args = [task, "--tests", "oahu.preview.PreviewTest", "--no-build-cache", "--no-configuration-cache",
            "--no-daemon", "--console=plain", "--init-script", Path.Combine(work, "render.gradle"),
            "--project-cache-dir", Path.Combine(work, "project-cache")];
        if (OperatingSystem.IsWindows())
        {
            ToolsForWindows(request, root.FullName, args);
        }
        else
            request.Execute(root.FullName, Path.Combine(root.FullName, "gradlew"), args);
        return new { kind = "Robolectric", api = 35, qualifiers = "w411dp-h914dp-xxhdpi" };
    }

    private static void ToolsForWindows(PreviewRequest request, string root, string[] args)
    {
        if (args.Any(arg => arg.IndexOfAny(['%', '!', '&', '|', '<', '>', '^', '"', '\n', '\r']) >= 0))
            throw new InvalidOperationException("Choose a Gradle work directory without cmd.exe metacharacters.");
        request.Execute(root, "cmd.exe", ["/d", "/v:off", "/c", "gradlew.bat", .. args]);
    }

    private static string Groovy(string value) =>
        "'" + value.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "\\r").Replace("\n", "\\n") + "'";

    private static string InitScript(PreviewRequest request) => $$"""
        allprojects { p ->
            if (p.projectDir.canonicalFile != new File({{Groovy(request.Module.Path)}}).canonicalFile) return
            p.pluginManager.withPlugin('com.android.library') {
                def sources = p.android.sourceSets.testDebug
                def path = {{Groovy(Path.Combine(request.Work, "src"))}}
                sources.java.srcDir(path)
                if (sources.hasProperty('kotlin')) sources.kotlin.srcDir(path)
                p.android.testOptions.unitTests.includeAndroidResources = true
                p.dependencies.add('testDebugImplementation', 'org.robolectric:robolectric:4.17')
                p.dependencies.add('testDebugImplementation', 'androidx.compose.ui:ui-test-junit4:1.11.3')
                p.dependencies.add('testDebugImplementation', 'androidx.compose.ui:ui-test-manifest:1.11.3')
                p.dependencies.add('testDebugImplementation', 'androidx.compose.material3:material3:1.4.0')
                p.dependencies.add('testDebugImplementation', 'junit:junit:4.13.2')
                p.tasks.withType(Test).configureEach { t ->
                    t.testLogging { exceptionFormat = 'full' }
                    t.systemProperty 'oahu.id', {{Groovy(request.Fixture.Id)}}
                    t.systemProperty 'oahu.file', {{Groovy(request.Image)}}
                    t.systemProperty 'oahu.appearance', {{Groovy(request.Options.Appearance)}}
                    t.outputs.upToDateWhen { false }
                }
            }
        }
        """;

    private static string KotlinTest(string package, string model) => $$"""
        @file:Suppress("DEPRECATION")
        package oahu.preview

        import android.graphics.Bitmap
        import android.graphics.Canvas
        import android.view.View
        import androidx.compose.foundation.layout.Arrangement
        import androidx.compose.foundation.layout.Column
        import androidx.compose.foundation.layout.fillMaxSize
        import androidx.compose.material3.Surface
        import androidx.compose.ui.Modifier
        import androidx.compose.ui.unit.dp
        import androidx.compose.material3.MaterialTheme
        import androidx.compose.material3.darkColorScheme
        import androidx.compose.material3.lightColorScheme
        import androidx.compose.ui.platform.LocalView
        import androidx.compose.ui.test.junit4.createComposeRule
        import java.io.File
        import org.junit.Rule
        import org.junit.Test
        import org.junit.runner.RunWith
        import org.robolectric.RobolectricTestRunner
        import org.robolectric.RuntimeEnvironment
        import org.robolectric.annotation.Config
        import org.robolectric.annotation.GraphicsMode
        import {{package}}.{{model}}Previews
        import {{package}}.{{model}}Screen

        @RunWith(RobolectricTestRunner::class)
        // Pin the test runtime independently of compileSdk. Espresso uses InputManager APIs removed in API 37.
        @Config(sdk = [35], qualifiers = "w411dp-h914dp-xxhdpi")
        @GraphicsMode(GraphicsMode.Mode.NATIVE)
        class PreviewTest {
            @get:Rule val rule = createComposeRule()

            @Test fun render() {
                val file = File(requireNotNull(System.getProperty("oahu.file")))
                val id = requireNotNull(System.getProperty("oahu.id"))
                val dark = System.getProperty("oahu.appearance") == "dark"
                RuntimeEnvironment.setQualifiers(if (dark) "+night" else "+notnight")
                val fixture = {{model}}Previews.entries.single { it.id == id }
                val model = rule.runOnUiThread { fixture.model() }
                try {
                    lateinit var root: View
                    rule.setContent {
                        root = LocalView.current.rootView
                        MaterialTheme(colorScheme = if (dark) darkColorScheme() else lightColorScheme()) {
                            Surface(Modifier.fillMaxSize()) {
                                // Some screens supply a sequence of controls for an enclosing form.
                                Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                                    {{model}}Screen(model)
                                }
                            }
                        }
                    }
                    rule.waitForIdle()
                    val image = rule.runOnUiThread {
                        Bitmap.createBitmap(root.width, root.height, Bitmap.Config.ARGB_8888).also { root.draw(Canvas(it)) }
                    }
                    file.outputStream().use { check(image.compress(Bitmap.CompressFormat.PNG, 100, it)) }
                    val colour = image.getPixel(0, 0)
                    val blank = (0 until image.height step 4).all { y ->
                        (0 until image.width step 4).all { x -> image.getPixel(x, y) == colour }
                    }
                    val scale = root.resources.displayMetrics.density
                    File(file.path + ".json").writeText("{\"scale\":$scale,\"blank\":$blank}")
                } finally {
                    rule.runOnUiThread { model._close() }
                }
            }
        }
        """;
}
