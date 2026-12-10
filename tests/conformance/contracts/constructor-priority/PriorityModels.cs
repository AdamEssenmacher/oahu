// Regenerate from the repository root after building the analyzer tests in Release:
// dotnet run --file tests/conformance/contracts/no-setters/legacy/Generate.cs -p:RoslynVersion=4.8.0 -p:ManagePackageVersionsCentrally=false -- tests/conformance/contracts/constructor-priority/PriorityModels.cs tests/analyzers/AdamE.Oahu.Analyzers.Tests/bin/Release/net11.0/refs/System.Runtime.dll
using System.Runtime.CompilerServices;

namespace System.Runtime.CompilerServices
{
    public sealed class OverloadResolutionPriorityAttribute : System.Attribute
    {
        public OverloadResolutionPriorityAttribute(params int[] priorities) { }
        public OverloadResolutionPriorityAttribute(object value) { }
        public OverloadResolutionPriorityAttribute(int first, int second) { }
    }
}

namespace Lib
{
    public sealed record Shape(int Count)
    {
        [OverloadResolutionPriority(priorities: 1)]
        public Shape(string text) : this(0) { }

        [OverloadResolutionPriority((object)1)]
        public Shape(long value) : this(0) { }

        [OverloadResolutionPriority(1, 2)]
        public Shape(double value) : this(0) { }
    }
}
