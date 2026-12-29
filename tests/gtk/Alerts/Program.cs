using AdamE.Oahu;
using ReferenceApp;

var check = args is ["--check"];
var alerts = new Controls();
var result = OahuScreens.Run(() =>
{
    var screen = OahuScreens.Open<IControlsViewModel>(alerts);
    if (check)
    {
        alerts.Grant();
        alerts.Enabled.Edit(true);
        alerts.Volume.Edit(73);
        if (alerts.Summary.Current != "Daily · 75% · 1x")
            throw new InvalidOperationException("Expected the live C# model to settle the edit.");
        screen.Dispose();
        OahuScreens.Exit();
    }
});
if (check && result == 0)
    Console.WriteLine("PASS live GTK alerts screen");
return result;
