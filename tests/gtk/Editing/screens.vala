namespace OahuEditing {
    private static Adw.Application app;

    private bool show (OahuGtk.Model model) {
        if (app == null) {
            app = new Adw.Application ("org.oahu.Editing", ApplicationFlags.NON_UNIQUE);
            try {
                if (!app.register ()) return false;
            } catch (Error error) {
                stderr.printf ("Cannot start GTK: %s\n", error.message);
                return false;
            }
            app.window_removed.connect (window => ((WorkspaceWindow) window).model.request_close ());
        }
        var window = new WorkspaceWindow (app, (WorkspaceViewModel) model);
        model.detached.connect (window.destroy);
        window.present ();
        return true;
    }

    [CCode (cname = "oahu_gtk_lookup")]
    public bool lookup (string name, out OahuGtk.Provider provider) {
        provider = OahuGtk.Provider ();
        provider.version = 2;
        if (name == WorkspaceViewModel.CONTRACT_NAME) {
            provider.hash = WorkspaceViewModel.CONTRACT_HASH;
            provider.create = () => new WorkspaceViewModel ();
            provider.show = show;
        } else if (name == EditorViewModel.CONTRACT_NAME) {
            provider.hash = EditorViewModel.CONTRACT_HASH;
            provider.create = () => new EditorViewModel ();
        } else {
            return false;
        }
        return true;
    }
}
