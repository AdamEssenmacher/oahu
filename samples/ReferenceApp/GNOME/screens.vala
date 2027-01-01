namespace OahuPlanner {
    private static Adw.Application app;

    private bool show (OahuGtk.Model model) {
        app = new Adw.Application ("org.oahu.Planner", ApplicationFlags.NON_UNIQUE);
        try {
            if (!app.register ()) return false;
        } catch (Error error) {
            stderr.printf ("Cannot start GTK: %s\n", error.message);
            return false;
        }
        app.window_removed.connect (window => ((PlannerWindow) window).gallery.request_close ());
        var planner = new PlannerWindow (app, (GalleryViewModel) model);
        model.detached.connect (planner.destroy);
        planner.present ();
        // The exporter must finish opening the root before load can mount tasks.
        Idle.add (() => {
            planner.gallery.load_planner ();
            return Source.REMOVE;
        });
        return true;
    }

    // Gallery mounts both inboxes and the Explore models during construction.
    // Only the gallery itself needs a window.
    [CCode (cname = "oahu_gtk_lookup")]
    public bool lookup (string name, out OahuGtk.Provider provider) {
        provider = OahuGtk.Provider ();
        provider.version = 2;
        switch (name) {
        case GalleryViewModel.CONTRACT_NAME:
            provider.hash = GalleryViewModel.CONTRACT_HASH;
            provider.create = () => new GalleryViewModel ();
            provider.show = show;
            break;
        case TaskDetailViewModel.CONTRACT_NAME:
            provider.hash = TaskDetailViewModel.CONTRACT_HASH;
            provider.create = () => new TaskDetailViewModel ();
            break;
        case InboxViewModel.CONTRACT_NAME:
            provider.hash = InboxViewModel.CONTRACT_HASH;
            provider.create = () => new InboxViewModel ();
            break;
        case DigestViewModel.CONTRACT_NAME:
            provider.hash = DigestViewModel.CONTRACT_HASH;
            provider.create = () => new DigestViewModel ();
            break;
        case CounterViewModel.CONTRACT_NAME:
            provider.hash = CounterViewModel.CONTRACT_HASH;
            provider.create = () => new CounterViewModel ();
            break;
        case EditingViewModel.CONTRACT_NAME:
            provider.hash = EditingViewModel.CONTRACT_HASH;
            provider.create = () => new EditingViewModel ();
            break;
        case ControlsViewModel.CONTRACT_NAME:
            provider.hash = ControlsViewModel.CONTRACT_HASH;
            provider.create = () => new ControlsViewModel ();
            break;
        case LoadsViewModel.CONTRACT_NAME:
            provider.hash = LoadsViewModel.CONTRACT_HASH;
            provider.create = () => new LoadsViewModel ();
            break;
        case PasswordFormViewModel.CONTRACT_NAME:
            provider.hash = PasswordFormViewModel.CONTRACT_HASH;
            provider.create = () => new PasswordFormViewModel ();
            break;
        default:
            return false;
        }
        return true;
    }
}
