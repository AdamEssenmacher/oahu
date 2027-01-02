using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The folder that <c>OahuSwiftPackage</c> names, kept out of the app's own files: the items the project has once it is
/// read, and the errors for a declaration that is wrong, <c>OAHU216</c>, or an exclusion that was undone, <c>OAHU269</c>.
/// The Apple SDKs' default items need their workload, so the app has two globs of its own in their place, for asset
/// catalogs and storyboards, written as the SDKs write theirs. <c>tests/ios/SwiftPackageApp/check-build.sh</c> checks the
/// real ones.
/// </summary>
public sealed class SwiftPackageItemsTests
{
    private const string Globs = """
        <ImageAsset Include="**/*.xcassets/**/*.*" Exclude="$(DefaultItemExcludes);$(DefaultExcludesInProjectFolder)" IsDefaultItem="true" />
        <InterfaceDefinition Include="**/*.storyboard;**/*.xib" Exclude="$(DefaultItemExcludes);$(DefaultExcludesInProjectFolder)" IsDefaultItem="true" />
        """;

    // A glob that takes the package's files as no default item of the SDKs does: it does not read DefaultItemExcludes.
    private const string Leak = """<ImageAsset Include="**/*.xcassets/**/*.*" IsDefaultItem="true" />""";

    private const string Check = "-t:_OahuCheckSwiftPackageDeclaration";

    private static readonly string[] _taken = ["ImageAsset", "InterfaceDefinition", "Compile", "EmbeddedResource"];

    // A package's files, in the folder that holds them: one for each of the globs, and two that are None items alone.
    private static readonly string[] _files =
    [
        "Package.swift", "Sources/Screens/Counter.cs", "Sources/Screens/Main.storyboard", "Sources/Screens/Media.xcassets/Contents.json",
        "Sources/Screens/Media.xcassets/Dot.imageset/dot.png", "Sources/Screens/Strings.resx", "Sources/Screens/View.swift",
    ];

    private static readonly string[] _listed =
        [.. _files.Where(file => !file.EndsWith(".cs", StringComparison.Ordinal) && !file.EndsWith(".resx", StringComparison.Ordinal))];

    // An app with a package in the folder given, which the property names unless the build sets Undeclared, and with a
    // catalog and a storyboard of its own, one of them in a folder whose name begins with the package's.
    private static AppBuild App(
        string folder = "Screens", string? value = null, string items = "", string properties = "", bool asNuGet = false, string? root = null)
    {
        var declaration = $"""<OahuSwiftPackage Condition="'$(Undeclared)' != 'true'">{value ?? AppBuild.Escaped(folder)}</OahuSwiftPackage>{properties}""";
        var app = root is null
            ? new AppBuild(appItems: Globs + items, appProperties: declaration, asNuGet: asNuGet)
            : new AppBuild(appItems: Globs + items, appProperties: declaration, asNuGet: asNuGet, folder: root);
        WritePackage(Path.Combine(app.Root, "App", folder));
        Write(app, "Assets.xcassets/AppMark.imageset/mark.png");
        Write(app, "ScreensExtra/Extra.storyboard");
        return app;
    }

    private static void WritePackage(string folder)
    {
        foreach (var file in _files)
            WriteFile(Path.Combine(folder, file), "");
    }

    private static void Write(AppBuild app, string file, string contents = "") => WriteFile(Path.Combine(app.Root, "App", file), contents);

    private static void WriteFile(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    // The project's items of each kind, by path, sorted, and its DefaultItemExcludes, as it is read and with nothing run.
    private static (Dictionary<string, string[]> Items, string Excludes, string Output) Read(AppBuild app, params string[] properties)
    {
        var run = app.MSBuild(
            ["-getItem:ImageAsset,InterfaceDefinition,Compile,EmbeddedResource,None", "-getProperty:DefaultItemExcludes", .. properties]).Succeeded();
        using var json = JsonDocument.Parse(run.Output);
        var items = json.RootElement.GetProperty("Items").EnumerateObject().ToDictionary(
            kind => kind.Name,
            kind => kind.Value.EnumerateArray().Select(item => item.GetProperty("Identity").GetString()!.Replace('\\', '/'))
                .Order(StringComparer.Ordinal).ToArray());
        return (items, json.RootElement.GetProperty("Properties").GetProperty("DefaultItemExcludes").GetString()!, run.Output);
    }

    private static string[] In(string folder, IEnumerable<string> items) =>
        [.. items.Where(item => item.StartsWith(folder + "/", StringComparison.Ordinal)).Select(item => item[(folder.Length + 1)..])];

    // None of the package's files is an item of a kind the build takes, and each but the C# and .resx ones is None once.
    private static void AssertKeptOut(string folder, Dictionary<string, string[]> items)
    {
        foreach (var kind in _taken)
            Assert.Empty(In(folder, items[kind]));
        Assert.Equal(_listed, In(folder, items["None"]));
    }

    // The text of the run's one error, which has the ID given: without the project it is in, which follows it, and with
    // forward slashes, as the folder's pattern and the items' paths have the system's own. The summary repeats the error.
    private static string Error(BuildRun run, string id)
    {
        Assert.NotEqual(0, run.ExitCode);
        var error = Assert.Single(Regex.Matches(run.Output, @"error (OAHU[0-9]+): (.*) \[").Select(match => (Id: match.Groups[1].Value, Text: match.Groups[2].Value)).Distinct());
        Assert.Equal(id, error.Id);
        return error.Text.Replace('\\', '/');
    }

    // In both places the package's files can be imported from: NuGet's, and the project's body.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_packages_files_are_None_items_and_no_other_of_the_projects(bool asNuGet)
    {
        using var app = App(asNuGet: asNuGet);

        var declared = Read(app).Items;
        var undeclared = Read(app, "-p:Undeclared=true").Items;

        Assert.All(_taken, kind => Assert.NotEmpty(In("Screens", undeclared[kind])));
        AssertKeptOut("Screens", declared);
        Assert.Equal(undeclared["None"], declared["None"]);
        Assert.Equal(["Program.cs"], declared["Compile"]);
        Assert.Equal(["Assets.xcassets/AppMark.imageset/mark.png"], declared["ImageAsset"]);
        Assert.Equal(["ScreensExtra/Extra.storyboard"], declared["InterfaceDefinition"]);
    }

    // An Exclude made from an item holds no wildcard once the item has very many values; this one is a property's.
    [Fact]
    public void A_catalog_of_150_images_is_kept_out()
    {
        using var app = App();
        for (var image = 0; image < 150; image++)
            Write(app, $"Screens/Sources/Screens/Media.xcassets/Dot{image}.imageset/dot.png");

        Assert.Equal(["Assets.xcassets/AppMark.imageset/mark.png"], Read(app).Items["ImageAsset"]);
    }

    [Theory]
    [InlineData("Screens", "Screens/")]
    [InlineData("Screens", "./Screens")]
    [InlineData("Screens", @"Screens\")]
    [InlineData("Screens", "ScreensExtra/../Screens")]
    [InlineData("Screens", "$(MSBuildProjectDirectory)/Screens")]
    [InlineData("Screens", "\n      Screens\n    ")]
    [InlineData("My Pkg", "My Pkg")]
    [InlineData("Apple/Swift/Screens", "Apple/Swift/Screens")]
    public void Each_way_to_write_the_folder_names_it(string folder, string value)
    {
        using var app = App(folder, value);

        AssertKeptOut(folder, Read(app).Items);
        app.MSBuild(Check).Succeeded();
    }

    // On several lines the value is trimmed for the Swift build too, which takes the module's name from it.
    [Fact]
    public void A_value_on_several_lines_is_the_Swift_builds_folder_and_module()
    {
        using var app = App(value: "\n      Screens\n    ");

        var run = app.MSBuild("-t:_OahuAddSwiftLanguage", "-p:TargetPlatformIdentifier=ios", "-getProperty:OahuSwiftModule").Succeeded();

        Assert.Equal("Screens", run.Output.Trim());
    }

    [Fact]
    public void Another_letter_case_of_the_folders_name_names_it_where_the_file_system_says_so()
    {
        using var app = App(value: "SCREENS");
        Assert.SkipUnless(Directory.Exists(Path.Combine(app.Root, "App", "SCREENS")), "The file system tells letter cases apart.");

        var items = Read(app).Items;

        foreach (var kind in _taken)
            Assert.DoesNotContain(items[kind], item => item.StartsWith("Screens/", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(_listed.Length, items["None"].Count(item => item.StartsWith("Screens/", StringComparison.OrdinalIgnoreCase)));
    }

    // An accented letter has two Unicode forms, here c for the composed and d for the decomposed one. A glob gives the
    // stored one, and APFS finds the folder by either.
    [Theory]
    [InlineData("d", "c")]
    [InlineData("c", "d")]
    [InlineData("cd", "cc")]
    [InlineData("dc", "cc")]
    [InlineData("cdc", "ccc")]
    public void A_folder_not_spelled_as_it_is_stored_is_an_error_with_the_stored_name(string stored, string written)
    {
        using var app = App(Accented(stored), Accented(written));

        Assert.EndsWith(": " + Accented(stored) + "/", Error(app.MSBuild(Check), "OAHU216"));
    }

    [Theory]
    [InlineData("c")]
    [InlineData("d")]
    [InlineData("cdc")]
    public void An_accented_folder_spelled_as_it_is_stored_is_kept_out(string stored)
    {
        using var app = App(Accented(stored));
        WritePackage(Path.Combine(app.Root, "App", "Scran"));

        AssertKeptOut(Accented(stored), Read(app).Items);
        app.MSBuild(Check).Succeeded();
    }

    // The glob that looks for the stored name also finds a folder that differs by an accented letter.
    [Fact]
    public void A_folder_that_differs_by_another_letter_is_not_taken_for_the_one_named()
    {
        using var app = App(Accented("c"), "\u00c8cran");

        app.MSBuild(Check).Succeeded();
    }

    // A path of one folder for each letter of the forms, each folder's name in the form its letter says.
    private static string Accented(string forms) => string.Join('/', forms.Select((form, index) =>
        new[] { "\u00c9cran", "Caf\u00e9", "\u304c (b) 50% x" }[index].Normalize(form == 'c' ? NormalizationForm.FormC : NormalizationForm.FormD)));

    [Fact]
    public void A_link_to_a_package_outside_the_project_is_kept_out()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A link needs a privilege on Windows.");
        using var app = App(value: "Linked");
        WritePackage(Path.Combine(app.Root, "Elsewhere"));
        Directory.CreateSymbolicLink(Path.Combine(app.Root, "App", "Linked"), Path.Combine(app.Root, "Elsewhere"));

        AssertKeptOut("Linked", Read(app).Items);
    }

    // In the project file: an Include makes a file of the package the app's own, an Update of a default item that is not
    // there does nothing, and an Update or Remove of a None item applies, as the list comes before the project's items.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_authors_own_items_for_the_packages_files_apply(bool asNuGet)
    {
        using var app = App(asNuGet: asNuGet, items: """
            <ImageAsset Include="Screens/Sources/Screens/Media.xcassets/Contents.json" />
            <ImageAsset Update="Screens/Sources/Screens/Media.xcassets/Dot.imageset/dot.png" Author="updated" />
            <None Update="Screens/Package.swift" Author="updated" />
            <None Remove="Screens/Sources/Screens/View.swift" />
            """);

        var (items, _, output) = Read(app);

        Assert.Equal(["Sources/Screens/Media.xcassets/Contents.json"], In("Screens", items["ImageAsset"]));
        Assert.Equal(_listed.Where(file => file != "Sources/Screens/View.swift"), In("Screens", items["None"]));
        using var json = JsonDocument.Parse(output);
        var updated = Assert.Single(
            json.RootElement.GetProperty("Items").GetProperty("None").EnumerateArray(), item => item.TryGetProperty("Author", out _));
        Assert.Equal("Package.swift", Path.GetFileName(updated.GetProperty("Identity").GetString()));
        app.MSBuild(Check).Succeeded();
    }

    // A package outside the project's folder has nothing to keep out, and one that holds it would take the app's files.
    [Theory]
    [InlineData("../Shared")]
    [InlineData("..")]
    public void A_package_outside_the_projects_folder_or_around_it_excludes_nothing(string value)
    {
        using var app = App(value: value);

        Assert.Equal(Read(app, "-p:Undeclared=true").Excludes, Read(app).Excludes);
        app.MSBuild(Check).Succeeded();
    }

    [Theory]
    [InlineData(".")]
    [InlineData("../App")]
    public void A_package_that_is_the_projects_folder_is_an_error_and_takes_no_item_of_the_apps(string value)
    {
        using var app = App(value: value);

        Assert.Equal(Read(app, "-p:Undeclared=true").Items, Read(app).Items);
        Assert.Equal(
            $"The OahuSwiftPackage {value} is the project's own folder, so its files cannot be told from the app's. Give the package a folder of its own, in the project's folder or outside it.",
            Error(app.Build(), "OAHU216"));
    }

    [Theory]
    [InlineData("-p:EnableDefaultItems=false")]
    [InlineData("-p:EnableDefaultNoneItems=false")]
    public void With_the_default_None_items_off_the_packages_files_are_not_listed(string setting)
    {
        using var app = App();

        var items = Read(app, setting).Items;

        Assert.Empty(items["None"]);
        Assert.All(_taken, kind => Assert.Empty(In("Screens", items[kind])));
    }

    [Theory]
    [InlineData("-p:OahuSwift=false")]
    [InlineData("-p:TargetPlatformIdentifier=android")]
    [InlineData("-p:TargetPlatformIdentifier=ios")]
    [InlineData("-p:DesignTimeBuild=true")]
    public void The_folder_is_kept_out_in_a_build_that_builds_no_Swift_too(string setting)
    {
        using var app = App();

        AssertKeptOut("Screens", Read(app, setting).Items);
    }

    // The None items have the SDK's excludes and the author's own, whether one names a part of the package's folder or,
    // as Oahu's does, all of it.
    [Theory]
    [InlineData(true, "Screens/**/*.bak")]
    [InlineData(false, "Screens/**/*.bak")]
    [InlineData(true, "**/*.bak;Screens/**")]
    [InlineData(false, "**/*.bak;Screens/**")]
    public void The_None_items_have_the_SDKs_excludes_and_the_authors(bool asNuGet, string excludes)
    {
        using var app = App(
            asNuGet: asNuGet, properties: $"<DefaultItemExcludes>$(DefaultItemExcludes);{excludes.Replace("Screens/**", $"Screens{Path.DirectorySeparatorChar}**", StringComparison.Ordinal)}</DefaultItemExcludes>");
        foreach (var file in new[] { ".DS_Store", "Package.user", ".build/debug.txt", "Sources/Screens/View.bak" })
            Write(app, $"Screens/{file}");

        AssertKeptOut("Screens", Read(app).Items);
        app.MSBuild(Check).Succeeded();
    }

    // An exclude that begins with **/ may name the package's folder itself, one above it, or a path that begins there: the
    // None items are then those the project has without the property, where the SDK's glob begins at the project's folder.
    [Theory]
    [InlineData(true, ".Hidden", "", 0)]
    [InlineData(false, ".Hidden", "", 0)]
    [InlineData(true, ".pkgs/Inner", "", 0)]
    [InlineData(true, "Apple/Screens", "**/Screens/**", 0)]
    [InlineData(false, "Apple/Screens", "**/Screens/**", 0)]
    [InlineData(true, "Apple/Screens", "**/Screens/Sources/**", 1)]
    public void The_None_items_have_an_exclude_that_reaches_above_the_packages_files(bool asNuGet, string folder, string excludes, int listed)
    {
        using var app = App(folder, asNuGet: asNuGet, properties: $"<DefaultItemExcludes>$(DefaultItemExcludes);{excludes}</DefaultItemExcludes>");

        var declared = Read(app).Items["None"];

        Assert.Equal(Read(app, "-p:Undeclared=true").Items["None"], declared);
        Assert.Equal(listed, In(folder, declared).Length);
    }

    // Each app that was built with the published form, an item, meets this error, so it also says how to get rid of the
    // catalog that build compiled.
    [Theory]
    [InlineData]
    [InlineData("-p:TargetPlatformIdentifier=android")]
    public void The_item_form_is_an_error_that_gives_the_property_and_says_to_clean_once(params string[] platform)
    {
        using var app = App(items: """<OahuSwiftPackage Include="Screens" />""");

        Assert.Equal(
            "App declares its Swift package as an item, Screens. It is a property: write <OahuSwiftPackage>Screens</OahuSwiftPackage> in a PropertyGroup and remove the item. " +
            "As a property, the folder is also kept out of the app's own files. Then run dotnet clean once, or delete the project's bin and obj folders: " +
            "an earlier build compiled the package's asset catalog into the app's own, and the SDK keeps that copy until its output folders are emptied.",
            Error(app.Build(["-p:Undeclared=true", .. platform]), "OAHU216"));
        app.MSBuild(Check, "-p:DesignTimeBuild=true").Succeeded();
    }

    [Fact]
    public void Several_items_are_an_error_that_asks_for_one_folder_and_says_to_clean_once()
    {
        using var app = App(items: """<OahuSwiftPackage Include="Screens;Other" />""");

        var error = Error(app.Build("-p:Undeclared=true"), "OAHU216");

        Assert.StartsWith(
            "App declares more than one Swift package, as the items Screens, Other. An app has one, and it is a property: write <OahuSwiftPackage>, with the folder of the one package, in a PropertyGroup and remove the items. ",
            error, StringComparison.Ordinal);
        Assert.Contains("Then run dotnet clean once, or delete the project's bin and obj folders", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Screens;Other")]
    [InlineData("Screens%3BOther")]
    [InlineData("Screens*")]
    [InlineData("Screen?")]
    public void A_value_that_names_no_one_folder_is_an_error(string value)
    {
        using var app = App(value: value);

        Assert.Equal(
            $"OahuSwiftPackage, {value.Replace("%3B", ";", StringComparison.Ordinal)}, does not name one folder: an app has one Swift package, and its folder's name has no semicolon and no wildcard.",
            Error(app.Build(), "OAHU216"));
    }

    // For an item, the condition of OahuBuildSwiftPackage is false: run alone, as to refresh an app's previews, it runs
    // none of its dependencies, so it reaches no PrepareForBuild and would build nothing. The item is the error there too.
    [Fact]
    public void The_item_form_is_an_error_where_the_Swift_target_is_run_alone()
    {
        using var app = App(items: """<OahuSwiftPackage Include="Screens" />""");

        var run = app.MSBuild("-t:OahuBuildSwiftPackage", "-p:TargetPlatformIdentifier=ios", "-p:Undeclared=true");

        Assert.StartsWith("App declares its Swift package as an item, Screens. ", Error(run, "OAHU216"), StringComparison.Ordinal);
    }

    // Directory.Build.targets is read after the package's targets, in both places they can be imported from.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_property_set_after_the_targets_is_an_error(bool asNuGet)
    {
        using var app = App(asNuGet: asNuGet);
        Write(app, "Directory.Build.targets", "<Project><PropertyGroup><OahuSwiftPackage>Screens</OahuSwiftPackage></PropertyGroup></Project>");

        Assert.Equal(
            "OahuSwiftPackage was '' when Oahu's build files were read and is 'Screens' now, so the package's folder was not kept out of the app's own files. " +
            "Set it in the project file, above any import of Oahu's targets, or in a Directory.Build.props, and not in a Directory.Build.targets or a target.",
            Error(app.Build("-p:Undeclared=true"), "OAHU269"));
    }

    [Fact]
    public void A_property_in_Directory_Build_props_keeps_the_folder_out()
    {
        using var app = App();
        Write(app, "Directory.Build.props", "<Project><PropertyGroup><OahuSwiftPackage>Screens</OahuSwiftPackage></PropertyGroup></Project>");

        AssertKeptOut("Screens", Read(app, "-p:Undeclared=true").Items);
        app.MSBuild(Check, "-p:Undeclared=true").Succeeded();
    }

    // The entry is looked for whole: NotScreens/** and Screens/**/*.bak are not Screens/**.
    [Theory]
    [InlineData("mine/**")]
    [InlineData("NotScreens/**")]
    [InlineData("mine/**;Screens/**/*.bak")]
    public void DefaultItemExcludes_replaced_after_the_targets_is_an_error(string excludes)
    {
        using var app = App();
        Write(app, "Directory.Build.targets", $"<Project><PropertyGroup><DefaultItemExcludes>{excludes}</DefaultItemExcludes></PropertyGroup></Project>");

        Assert.Equal(
            "DefaultItemExcludes no longer holds 'Screens/**', which keeps the Swift package's folder out of the app's own files: it was replaced after Oahu's build files were read. " +
            "Add to the property and do not replace it.",
            Error(app.Build(), "OAHU269"));
    }

    [Fact]
    public void DefaultItemExcludes_given_on_the_command_line_is_an_error()
    {
        using var app = App();

        Assert.StartsWith("DefaultItemExcludes no longer holds 'Screens/**'", Error(app.MSBuild(Check, "-p:DefaultItemExcludes=mine/**"), "OAHU269"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("$(DefaultItemExcludes);mine/**")]
    [InlineData("\n      mine/**;\n      $(DefaultItemExcludes)\n      ;other/**\n    ")]
    public void DefaultItemExcludes_added_to_after_the_targets_is_no_error(string excludes)
    {
        using var app = App();
        Write(app, "Directory.Build.targets", $"<Project><PropertyGroup><DefaultItemExcludes>{excludes}</DefaultItemExcludes></PropertyGroup></Project>");

        AssertKeptOut("Screens", Read(app).Items);
        app.MSBuild(Check).Succeeded();
    }

    // As a MAUI single project's globs for its Platforms folder. The message names the package's file and not the app's.
    [Theory]
    [InlineData("Screens")]
    [InlineData("My Pkg's #1")]
    public void A_default_item_still_in_the_folder_is_an_error_that_names_it(string folder)
    {
        using var app = App(folder, items: Leak);

        var error = Error(app.Build(), "OAHU269");

        Assert.Equal(
            $"These files of the Swift package's folder {folder} are still the app's own: {folder}/Sources/Screens/Media.xcassets/Contents.json, {folder}/Sources/Screens/Media.xcassets/Dot.imageset/dot.png. " +
            "The globs that took them do not read DefaultItemExcludes. Move the package out of the folder those globs cover: in a MAUI single project, out of its Platforms folder.",
            error);
    }

    [Theory]
    [InlineData("ImageAsset")]
    [InlineData("InterfaceDefinition")]
    [InlineData("SceneKitAsset")]
    [InlineData("AtlasTexture")]
    [InlineData("CoreMLModel")]
    [InlineData("Metal")]
    [InlineData("BundleResource")]
    public void Each_kind_of_the_Apple_SDKs_default_items_is_checked(string kind)
    {
        using var app = App(items: $"""<{kind} Include="Screens/Sources/Screens/View.swift" IsDefaultItem="true" />""");

        Assert.StartsWith(
            "These files of the Swift package's folder Screens are still the app's own: Screens/Sources/Screens/View.swift. ",
            Error(app.MSBuild(Check), "OAHU269"), StringComparison.Ordinal);
    }

    // The author's own glob, which has no IsDefaultItem, and default items of a folder whose name begins with the
    // package's.
    [Theory]
    [InlineData("""<ImageAsset Include="**/*.xcassets/**/*.*" />""")]
    [InlineData("""<InterfaceDefinition Include="ScreensExtra/**" IsDefaultItem="true" />""")]
    public void An_item_of_the_authors_or_of_another_folder_is_no_error(string item)
    {
        using var app = App(items: item);

        app.MSBuild(Check).Succeeded();
    }

    [Fact]
    public void A_project_in_a_folder_whose_name_is_shell_syntax_keeps_the_folder_out_and_runs_none_of_it()
    {
        using var app = App(root: ShellPathTests.Awkward);

        AssertKeptOut("Screens", Read(app).Items);
        app.Build().Succeeded();

        Assert.Empty(Directory.EnumerateFiles(app.Root, "marker*", SearchOption.AllDirectories));
    }
}
