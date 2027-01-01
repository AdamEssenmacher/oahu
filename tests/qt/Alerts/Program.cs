using AdamE.Oahu;
using ReferenceApp;

return OahuScreens.Run(() =>
{
    var alerts = new Controls();
    var screen = OahuScreens.Open<IControlsViewModel>(alerts);
    if (args is ["--check"])
    {
        alerts.Grant();
        alerts.Enabled.Edit(true);
        if (!alerts.Enabled.Current)
            throw new InvalidOperationException("The live alerts screen did not accept the edit.");
        screen.Dispose();
        OahuScreens.Exit();
        Console.WriteLine("PASS live Qt alerts screen");
    }
});
