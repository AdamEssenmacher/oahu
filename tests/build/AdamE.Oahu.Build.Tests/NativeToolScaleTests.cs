using System.Globalization;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The tool over an app's worth of contracts, 75, each with a value type of its own, for Swift and Kotlin in one run, as
/// the shipped emitters write them: a cold run writes every file, a run of the same contracts writes none, and a run
/// after one value type changed writes only the files that depend on it. It counts files, and never
/// times the run.
/// </summary>
public sealed class NativeToolScaleTests : IDisposable
{
    private const int Count = 75;

    // The contract whose value type changes.
    private const int Changed = 7;

    private readonly StampReaderTests _stamps = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-scale-");

    public void Dispose()
    {
        try
        {
            _stamps.Dispose();
        }
        finally
        {
            _directory.Delete(recursive: true);
        }
    }

    private string Swift => Path.Combine(_directory.FullName, "Swift");

    private string Kotlin => Path.Combine(_directory.FullName, "Kotlin");

    // Contract i: a state of its own value type, a string state and a method that takes the value type. The changed
    // contract's value type has a third field when changed is true.
    private static string Contract(int i, bool changed) => string.Create(CultureInfo.InvariantCulture, $$"""
        using AdamE.Oahu;

        namespace App;

        [OahuContract]
        public interface IScreen{{i:00}}ViewModel
        {
            IOahuState<string> Title { get; }
            IOahuState<Item{{i:00}}> Item { get; }
            void Save(Item{{i:00}} item);
        }

        public sealed record Item{{i:00}}(string Text, int Count{{(changed ? ", bool Done" : "")}});
        """);

    private string Assembly(bool changed) =>
        _stamps.Build("App.Contracts", Enumerable.Range(0, Count).Select(i => Contract(i, changed && i == Changed))).ImplementationPath;

    private string[] Run(string assembly)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = NativeTool.Run(
            ["--assembly", assembly, "--swift-out", "Swift", "--swift-module", "AppScreens", "--kotlin-out", "Kotlin", "--kotlin-package", "com.example.app"],
            _directory.FullName, output, error, NativeEmitters.All, TestContext.Current.CancellationToken);
        Assert.Equal((0, ""), (exit, error.ToString()));
        return output.ToString().TrimEnd('\n').Split('\n');
    }

    // The generated files of both folders, without the owned folders' marker and line-ending file.
    private SortedDictionary<string, (string Bytes, DateTime Written)> Generated() =>
        new(
            NativePipelineTests.Snapshot(Swift, Kotlin)
                .Where(entry => entry.Value.Bytes != "folder" && Path.GetFileName(entry.Key) is not (".oahu-generated" or ".gitattributes"))
                .ToDictionary(),
            StringComparer.Ordinal);

    [Fact]
    public void A_cold_run_writes_every_file_an_unchanged_one_none_and_one_type_s_change_only_the_files_of_its_contract()
    {
        var cold = Run(Assembly(changed: false));
        var written = Generated();

        // Each contract is its value type, its model and its screen provider, in each language.
        Assert.Equal(Count * 3 * 2, written.Count);
        Assert.Equal(
            [$"kotlin: {Count * 3} written, 0 deleted, 0 unchanged in {Kotlin}", $"swift: {Count * 3} written, 0 deleted, 0 unchanged in {Swift}"],
            cold);

        var unchanged = Run(Assembly(changed: false));

        Assert.Equal(
            [$"kotlin: 0 written, 0 deleted, {Count * 3} unchanged in {Kotlin}", $"swift: 0 written, 0 deleted, {Count * 3} unchanged in {Swift}"],
            unchanged);
        Assert.Equal(written, Generated());

        var after = Run(Assembly(changed: true));
        var now = Generated();

        // The changed type's files, and those of its contract that depend on it: both providers, which carry the
        // contract's hash, and Swift's model; nothing else.
        var rewritten = now.Where(entry => written[entry.Key] != entry.Value).Select(entry => Path.GetFileName(entry.Key)).Order(StringComparer.Ordinal);
        Assert.Equal(written.Keys, now.Keys);
        Assert.Equal(
            ["Item07.kt", "Item07.swift", "Screen07ViewModel.swift", "Screen07ViewModelScreenProvider.kt", "Screen07ViewModelScreenProvider.swift"],
            rewritten);
        Assert.Equal(
            [$"kotlin: 2 written, 0 deleted, {(Count * 3) - 2} unchanged in {Kotlin}", $"swift: 3 written, 0 deleted, {(Count * 3) - 3} unchanged in {Swift}"],
            after);
    }
}
