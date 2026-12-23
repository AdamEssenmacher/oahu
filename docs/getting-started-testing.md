# Exercise the counter without a phone

The tests for the [reference app](../samples/ReferenceApp) exercise scheduling and persistence on the desktop. Start here with a single counter to see how a C# test observes the values a native screen receives.

Create a .NET 11 console project in an empty directory. Copy [the contract](../samples/ReferenceApp/Contracts/Counter.cs) and [its implementation](../samples/ReferenceApp/Shared/Examples/Counter.cs) into the project under their respective folders and use the commands below. Use .NET SDK 11.0.101 or later. In Visual Studio, use version 18.11 or later, the oldest that the 11.0.101 SDK accepts. Its editor runs Oahu's analyzer and generator, as inferred from .NET SDK bands, which pair MSBuild 18.N with Roslyn 5.N. Until the packages are on NuGet.org, [restore them from a local folder](release.md#follow-a-setup-guide-before-publication).

```sh
dotnet new console -f net11.0
dotnet add package AdamE.Oahu.Testing --version 0.1.0-preview.1
```

Replace `Program.cs` with this executable check. The testing package brings the core, its analyzer and the generated exporter. Opening the contract lets the test observe the same values a screen receives.

```csharp
using AdamE.Oahu;
using AdamE.Oahu.Testing;
using ReferenceApp;

using var test = new OahuTestLoop();
using var screen = test.Open<ICounterViewModel>(new Counter());
void Expect(int count)
{
    if (screen.Model.Count.Current != count)
        throw new InvalidOperationException($"Expected {count}");
}
Expect(41);
test.Run(() => screen.Model.Increment());
Expect(42);
test.Run(() => screen.Model.Reset());
Expect(41);
screen.Close();

var rows = new KeyedListSource<Row>();
using var check = OahuKeyedListCheck<Row>.Attach(rows);
test.Run(() => rows.Apply([new ListOp<Row>.Insert(0, new Row("first"))]));
check.VerifyMatchesItems();
test.Finish();
Console.WriteLine("PASS counter and keyed list");

public sealed record Row(string Key) : IOahuKeyed;
```

Run the console check.

```sh
dotnet run -c Release
```

The process must print `PASS counter and keyed list`. If registration fails, check that the analyzer is available to the project declaring the contract. Use the [adapter guide](adapters.md) to apply the same list check to another collection. For the model behind the test loop, read [How Oahu fits together](concepts.md).
