using System.Runtime.Versioning;
using AdamE.Oahu;
using AdamE.Oahu.Blazor.Conformance;
using AdamE.Oahu.Blazor.Conformance.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

[assembly: SupportedOSPlatform("browser")]

// "?fault" and "?fault=defaults" show the page that raises a fault, with an OnFault and without one. "?components=" and
// the name of a probe of the driver's show the components the driver works. Any other query runs the probes.
var query = Page.Query();
Startup.ContextBefore = SynchronizationContext.Current;
try
{
    Startup.OpenScreensBefore = OahuScreens.OpenScreens.Count;
    if (query == "?fault")
        OahuScreens.Initialize(new OahuHostOptions { OnFault = FaultPage.Record });
    else
        OahuScreens.Initialize();
}
catch (Exception exception)
{
    Startup.Failure = exception;
}

Startup.ContextAfter = SynchronizationContext.Current;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
if (query.StartsWith("?fault", StringComparison.Ordinal))
    builder.RootComponents.Add<FaultPage>("#app");
else if (query.StartsWith("?components=", StringComparison.Ordinal))
    builder.RootComponents.Add<ComponentsPage>("#app");
else
    builder.RootComponents.Add<ProbePage>("#app");
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
await builder.Build().RunAsync();
