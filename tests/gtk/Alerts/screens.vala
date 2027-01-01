namespace OahuAlerts {
    private static Adw.Application app;

    private bool show (OahuGtk.Model model) {
        if (app == null) {
            app = new Adw.Application ("org.oahu.Alerts", ApplicationFlags.NON_UNIQUE);
            try {
                if (!app.register ()) return false;
            } catch (Error error) {
                stderr.printf ("Cannot start GTK: %s\n", error.message);
                return false;
            }
            app.window_removed.connect (window => ((AlertsWindow) window).model.request_close ());
        }
        var window = new AlertsWindow (app, (ControlsViewModel) model);
        model.detached.connect (window.destroy);
        window.present ();
        return true;
    }

    [CCode (cname = "oahu_gtk_lookup")]
    public bool lookup (string name, out OahuGtk.Provider provider) {
        provider = OahuGtk.Provider ();
        if (name != ControlsViewModel.CONTRACT_NAME)
            return false;
        provider.version = 2;
        provider.hash = ControlsViewModel.CONTRACT_HASH;
        provider.create = () => new ControlsViewModel ();
        provider.show = show;
        return true;
    }
}
