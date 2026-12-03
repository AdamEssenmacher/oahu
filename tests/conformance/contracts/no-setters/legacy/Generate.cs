#:package Microsoft.CodeAnalysis.CSharp@$(RoslynVersion)
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

// Generate reference metadata with the requested compiler, independent of the SDK running the tests.
var source = args[0];
var name = Path.GetFileNameWithoutExtension(source);
var compilation = CSharpCompilation.Create(name,
    [CSharpSyntaxTree.ParseText(File.ReadAllText(source))],
    [MetadataReference.CreateFromFile(args[1])],
    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, deterministic: true));
using var output = File.Create(Path.ChangeExtension(source, ".dll"));
var result = compilation.Emit(output, options: new EmitOptions(metadataOnly: true, includePrivateMembers: false));
foreach (var diagnostic in result.Diagnostics)
    Console.Error.WriteLine(diagnostic);
return result.Success ? 0 : 1;
