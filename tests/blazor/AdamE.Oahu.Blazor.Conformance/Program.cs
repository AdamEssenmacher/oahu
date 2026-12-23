using System.Runtime.Versioning;
using AdamE.Oahu;
using AdamE.Oahu.Blazor.Conformance;
using AdamE.Oahu.Blazor.Conformance.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

[assembly: SupportedOSPlatform("browser")]

// "?fault" records the fault in the page and "?fault=defaults" leaves it to the host's defaults. "?components"
// shows the components the driver works with. Any other query runs the probes.
var query = Page.Query();
Startup.ContextBefore = SynchronizationContext.Current;
try
{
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
else if (query == "?components")
    builder.RootComponents.Add<ComponentsPage>("#app");
else
    builder.RootComponents.Add<ProbePage>("#app");
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
await builder.Build().RunAsync();
