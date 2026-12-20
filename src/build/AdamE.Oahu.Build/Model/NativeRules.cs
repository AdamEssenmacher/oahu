namespace AdamE.Oahu.Build;

/// <summary>
/// The IDs of the native code generator's own diagnostics. A contract rule keeps the analyzer's <c>OAHU0nn</c> wherever
/// it is found; these are from the ranges the generator has to itself: 200 to 229 for its core, and the build
/// targets' own errors among them, and from 260 for more of the build targets' own, as OAHU262.
/// </summary>
internal static class NativeRules
{
    /// <summary>
    /// An assembly registers no contract; or, when a run is given only references, none of them does. A warning.
    /// </summary>
    internal const string NoContracts = "OAHU200";

    /// <summary>A contract's registration has no signature, as one built with an older AdamE.Oahu has not.</summary>
    internal const string NoSignature = "OAHU201";

    /// <summary>A contract's signature is of another version than the one the build tool reads.</summary>
    internal const string OtherVersion = "OAHU202";

    /// <summary>An assembly, or the signature it records for a contract, cannot be read.</summary>
    internal const string UnreadableAssembly = "OAHU203";

    /// <summary>
    /// An output folder the generator will not own: one that holds files and no marker of its own, or another
    /// language's marker, or a marker of a format it does not read, or that a rail keeps it from, as the file system's
    /// root is, or a path through a link the tool cannot follow, to the folder or to an input assembly.
    /// </summary>
    internal const string FolderRefused = "OAHU204";

    /// <summary>
    /// The command line is not one the tool takes, as an unknown option, an option without its value or given twice, or
    /// a language's folder without its name; or a run gives an emitter an option it does not take, does not give one it
    /// requires, or gives one a value it does not take, when the emitter's own range has no ID for that.
    /// </summary>
    internal const string OptionInvalid = "OAHU205";

    /// <summary>The file system refuses to write, replace or delete a file or folder of an owned folder.</summary>
    internal const string FileSystemFailure = "OAHU206";

    /// <summary>One assembly registers a contract more than once.</summary>
    internal const string RegisteredTwice = "OAHU207";

    /// <summary>
    /// Two assemblies register one contract, by its full name and the assembly that defines it, with different
    /// signatures, as two builds against different builds of the contract's assembly do, or a copy of an assembly
    /// changed after its build.
    /// </summary>
    internal const string SignaturesDiffer = "OAHU208";

    /// <summary>
    /// A planned file's path in an owned folder, or a folder on it, holds something the generator did not write: a
    /// user's file or folder, or a link. An error, and nothing is written.
    /// </summary>
    internal const string PathTaken = "OAHU209";

    /// <summary>
    /// An emitter failed: it threw, or misused the seam, which is a bug of the emitter and not of a contract. Its files
    /// are dropped.
    /// </summary>
    internal const string EmitterFailed = "OAHU211";

    /// <summary>An owned folder holds files or links the generator did not write, which it leaves. A warning.</summary>
    internal const string UnexpectedEntries = "OAHU210";

    /// <summary>
    /// A run asks for a language this build of the tool has no emitter for. Each emitter is compiled into the tool; until
    /// it is, its options are read and its folder is not touched.
    /// </summary>
    internal const string NoEmitter = "OAHU212";

    /// <summary>The tool itself failed, with an exception it did not expect: its bug, and not a contract's or an emitter's.</summary>
    internal const string ToolFailed = "OAHU213";

    /// <summary>The run was cancelled, as by Ctrl+C. What it had begun to write, the next run repairs.</summary>
    internal const string Cancelled = "OAHU214";

    /// <summary>
    /// The build targets' own: the generator reported errors, which stops the build before the compiler; or it exited with
    /// none of its own, as when the host cannot run it; or it is not where the targets look for it.
    /// </summary>
    internal const string BuildStopped = "OAHU215";

    /// <summary>
    /// The build targets' own: an <c>OahuNativeLanguage</c> item without its <c>Folder</c> or its <c>Name</c>; an app
    /// that declares more than one <c>OahuSwiftPackage</c>, or one that is not a folder with a <c>Package.swift</c>; or
    /// an app that declares more than one <c>OahuGradleModule</c>, one without its <c>Package</c>, or one that is not a
    /// folder with a <c>build.gradle.kts</c> or a <c>build.gradle</c>.
    /// </summary>
    internal const string LanguageInvalid = "OAHU216";

    /// <summary>The build targets' own: <c>OahuCheckNative</c> found generated files that a build would change.</summary>
    internal const string NotCurrent = "OAHU217";

    /// <summary>
    /// The Swift build's own: the project declares a Swift package and is not built for one runtime identifier, nor
    /// is it an app's outer build that the SDK builds once for each of several: it has none, or is a library with
    /// several, which the SDK never builds one by one. So there is none to build the package for.
    /// </summary>
    internal const string NoRuntimeIdentifier = "OAHU218";

    /// <summary>The Swift build's own: the build is not on macOS, so it builds no Swift. A warning.</summary>
    internal const string NotOnMacOS = "OAHU219";

    /// <summary>
    /// The Swift build's own: <c>OahuSwiftRuntimeFolder</c> is not set, or does not hold both of the runtime's
    /// XCFrameworks.
    /// </summary>
    internal const string NoSwiftRuntime = "OAHU220";

    /// <summary>
    /// The Swift and Gradle builds' own: the app supports an iOS before 17, or an Android before API level 28, which
    /// the runtime does not.
    /// </summary>
    internal const string IosTooOld = "OAHU221";

    /// <summary>The Swift build's own: the build's runtime identifier is not one the Swift package is built for.</summary>
    internal const string NoSwiftDestination = "OAHU222";

    /// <summary>
    /// The Swift build's own: xcodebuild could not build the Swift package. Each Swift error is the build's error at its
    /// file and line, without an ID; this one names the log.
    /// </summary>
    internal const string SwiftBuildFailed = "OAHU223";

    /// <summary>
    /// The Swift build's own: <c>OahuBuildSwiftPackage</c> ran after the SDK read the app's native references, so the
    /// app would not embed its frameworks.
    /// </summary>
    internal const string NativeReferencesRead = "OAHU224";

    /// <summary>
    /// The build targets' own: two target frameworks' builds of one project generate into the same folder, and they can
    /// run at the same time.
    /// </summary>
    internal const string LanguageInEachFramework = "OAHU225";

    /// <summary>
    /// The Gradle build's own: the Gradle module is in no Gradle build, with no settings script in its folder or one
    /// above it, or that build has no Gradle wrapper.
    /// </summary>
    internal const string NoGradleBuild = "OAHU226";

    /// <summary>
    /// The Gradle build's own: <c>OahuAndroidMavenRepository</c> or <c>OahuAndroidVersion</c>, which AdamE.Oahu.Android
    /// sets, is not set, or the repository folder does not exist.
    /// </summary>
    internal const string NoAndroidRepository = "OAHU227";

    /// <summary>
    /// The Gradle build's own: Gradle could not build the module, or handed back no AAR and POM. Each Kotlin error is the
    /// build's error at its file, line and column, without an ID; this one names the log.
    /// </summary>
    internal const string GradleBuildFailed = "OAHU228";

    /// <summary>
    /// A preview capture that no catalog can be generated from: a file that cannot be read, is not the capture format, or
    /// is of another version; a value that is not base64; a preview of a contract the run does not have, or of another
    /// version of it, which says the capture is stale; or two previews of one ID.
    /// </summary>
    internal const string PreviewsInvalid = "OAHU229";

    /// <summary>
    /// The Gradle build's own: one of the .NET build's own folders, <c>BaseIntermediateOutputPath</c>,
    /// <c>BaseOutputPath</c>, <c>IntermediateOutputPath</c> or <c>OutputPath</c>, is or holds a folder that the Gradle
    /// run hashes whole, the module's or the root's <c>gradle</c> or <c>buildSrc</c>, or is, holds or is in the module's
    /// <c>src</c> or <c>libs</c>. Those folders are no inputs of the run, so a change to the module there would not
    /// rebuild its AAR.
    /// </summary>
    internal const string DotnetFolderHoldsGradleInputs = "OAHU262";
}
