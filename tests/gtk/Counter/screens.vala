namespace OahuCounter {
    private static Adw.Application app;
    private static bool stale;
    private static bool fail_next;
    private static int created;
    private static int detached;

    private OahuGtk.Model create () {
        created++;
        var model = new CounterViewModel ();
        model.detached.connect (() => detached++);
        return model;
    }

    private bool show (OahuGtk.Model model) {
        var counter = (CounterViewModel) model;
        if (fail_next) {
            fail_next = false;
            counter.increment ();
            return false;
        }
        if (app == null) {
            app = new Adw.Application ("org.oahu.Counter", ApplicationFlags.NON_UNIQUE);
            try {
                if (!app.register ())
                    return false;
            } catch (Error error) {
                stderr.printf ("Cannot start GTK: %s\n", error.message);
                return false;
            }
            app.window_removed.connect ((window) => {
                ((CounterWindow) window).model.request_close ();
            });
        }
        var window = new CounterWindow (app, counter);
        model.detached.connect (window.disconnect_model);
        window.present ();
        return true;
    }

    [CCode (cname = "oahu_gtk_lookup")]
    public bool lookup (string name, out OahuGtk.Provider provider) {
        provider = OahuGtk.Provider ();
        if (name != CounterViewModel.CONTRACT_NAME)
            return false;
        provider.version = 1;
        provider.hash = CounterViewModel.CONTRACT_HASH ^ (stale ? 1 : 0);
        provider.create = create;
        provider.show = show;
        return true;
    }

    public void check () { exercise (app, true); }
    public bool succeeded () { return passed; }
    public void use_stale () { stale = true; }
    public void fail_open () { fail_next = true; }
    public int creations () { return created; }
    public int detachments () { return detached; }
}
