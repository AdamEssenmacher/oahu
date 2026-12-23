using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Playwright;
using Xunit;

namespace AdamE.Oahu.Blazor.Conformance.Tests;

/// <summary>Serves the published app on a loopback port and loads it in headless Chrome.</summary>
public sealed class ConformanceBrowser : IAsyncLifetime
{
    private WebApplication? _server;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private string? _address;

    public async ValueTask InitializeAsync()
    {
        var root = Environment.GetEnvironmentVariable("OAHU_CONFORMANCE_WWWROOT");
        if (string.IsNullOrEmpty(root) || !File.Exists(Path.Combine(root, "index.html")))
        {
            throw new InvalidOperationException(
                "OAHU_CONFORMANCE_WWWROOT must name the wwwroot folder of the published conformance app. " +
                "Run tests/blazor/run-conformance.sh, which publishes the app and sets it.");
        }

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings[".dat"] = "application/octet-stream";
        contentTypes.Mappings[".blat"] = "application/octet-stream";
        var files = new PhysicalFileProvider(Path.GetFullPath(root));
        // Chrome asks for it where the page names no icon, and a missing one is an error in its console.
        _server.Use((context, next) =>
        {
            if (context.Request.Path != "/favicon.ico")
                return next(context);

            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
        _server.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        _server.UseStaticFiles(new StaticFileOptions { FileProvider = files, ContentTypeProvider = contentTypes });
        await _server.StartAsync();
        _address = _server.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single();

        _playwright = await Playwright.CreateAsync();
        var executable = Environment.GetEnvironmentVariable("OAHU_CHROME");
        _browser = await _playwright.Chromium.LaunchAsync(
            string.IsNullOrEmpty(executable)
                ? new BrowserTypeLaunchOptions { Channel = "chrome" }
                : new BrowserTypeLaunchOptions { ExecutablePath = executable });
        TestContext.Current.SendDiagnosticMessage("Browser version {0}", _browser.Version);
    }

    /// <summary>
    /// Loads the app with the query given, in a context of its own. The limit bounds everything the test asks of the
    /// page, from the load on.
    /// </summary>
    internal async Task<LoadedPage> LoadAsync(string query, TimeSpan limit)
    {
        var loaded = new LoadedPage(await _browser!.NewPageAsync().WaitAsync(limit), limit);
        try
        {
            await loaded.GoToAsync(_address + "/" + query);
            return loaded;
        }
        catch
        {
            await loaded.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_browser is not null)
                await _browser.CloseAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception exception) when (exception is TimeoutException or PlaywrightException)
        {
            // Playwright's own process, which goes next, takes the browser with it.
        }

        _playwright?.Dispose();
        if (_server is not null)
            await _server.DisposeAsync();
    }
}
