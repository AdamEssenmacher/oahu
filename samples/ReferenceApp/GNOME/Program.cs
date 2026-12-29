using System.Runtime.InteropServices;
using AdamE.Oahu;
using ReferenceApp;

string? fixture = null;
string? check = null;
if (args is ["--check", var stage, var id] && Guid.TryParseExact(id, "N", out _))
{
    check = stage;
    fixture = stage is "recover" or "recovered" ? "invalid-" + id : id;
}
else if (args.Length != 0)
{
    Console.Error.WriteLine("Run OahuPlanner without arguments or use tests/gtk/planner.sh for checks.");
    return 2;
}

var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
if (string.IsNullOrEmpty(data))
    throw new IOException("No local application data directory is available.");
var directory = Path.Combine(data, "oahu", "planner");
Directory.CreateDirectory(directory);
var path = PlannerStore.PathForLaunch(directory, fixture);

bool failed = false;
var result = OahuScreens.Run(() =>
{
    OahuScreens.Open<IGalleryViewModel>(scope => new Gallery(new Children(scope), path));
    if (check != null)
        Native.Check(check);
}, check == null ? null : new OahuHostOptions
{
    OnFailure = failure =>
    {
        Console.Error.WriteLine(failure.Exception);
        failed = true;
    }
});
return failed ? 1 : result;

internal sealed class Children(OahuScope scope) : IChildScreens
{
    public OahuMount Mount<T>(T model) where T : class => scope.Add(OahuScreens.Mount<T>(model));
}

internal static partial class Native
{
    [LibraryImport("oahu-gtk", EntryPoint = "planner_check", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void Check(string stage);
}
