namespace FirstScreen {
    private static Gtk.Application app;

    public class CounterWindow : Gtk.ApplicationWindow {
        public CounterViewModel model;
        private Gtk.Label count = new Gtk.Label (null);
        private Gtk.Button increment = new Gtk.Button.with_mnemonic ("_Increment");
        private Gtk.Button reset = new Gtk.Button.with_mnemonic ("_Reset");

        public CounterWindow (Gtk.Application app, CounterViewModel model) {
            Object (application: app, title: "Oahu Counter", default_width: 360, default_height: 240);
            this.model = model;
            var box = new Gtk.Box (Gtk.Orientation.VERTICAL, 24);
            box.halign = box.valign = Gtk.Align.CENTER;
            var attributes = new Pango.AttrList ();
            attributes.insert (Pango.attr_scale_new (3));
            count.attributes = attributes;
            model.bind_property ("count", count, "label", BindingFlags.SYNC_CREATE);
            box.append (count);

            var actions = new Gtk.Box (Gtk.Orientation.HORIZONTAL, 12);
            increment.add_css_class ("suggested-action");
            reset.clicked.connect (model.reset);
            increment.clicked.connect (model.increment);
            actions.append (reset);
            actions.append (increment);
            box.append (actions);
            child = box;
            model.detached.connect (destroy);
        }

        // Only the automated smoke test sets this up. Button activation is asynchronous.
        public void check () {
            int step = 0;
            Timeout.add (50, () => {
                if (!get_mapped ()) return Source.CONTINUE;
                if (step == 0) {
                    assert (count.label == "41" && ((Gtk.Widget) increment).activate ());
                    step++;
                } else if (step == 1 && count.label == "42") {
                    assert (((Gtk.Widget) reset).activate ());
                    step++;
                } else if (step == 2 && count.label == "41") {
                    stdout.printf ("PASS GTK counter 41 -> 42 -> 41\n");
                    close ();
                    return Source.REMOVE;
                }
                return Source.CONTINUE;
            });
        }
    }

    private bool show (OahuGtk.Model model) {
        if (app == null) {
            app = new Gtk.Application ("org.oahu.Counter", ApplicationFlags.NON_UNIQUE);
            try {
                if (!app.register ()) return false;
            } catch (Error error) {
                stderr.printf ("Cannot start GTK: %s\n", error.message);
                return false;
            }
            app.window_removed.connect (window => ((CounterWindow) window).model.request_close ());
        }
        var window = new CounterWindow (app, (CounterViewModel) model);
        window.present ();
        if (Environment.get_variable ("OAHU_GTK_CHECK") == "1") window.check ();
        return true;
    }

    [CCode (cname = "oahu_gtk_lookup")]
    public bool lookup (string name, out OahuGtk.Provider provider) {
        provider = OahuGtk.Provider ();
        if (name != CounterViewModel.CONTRACT_NAME) return false;
        provider.version = 2;
        provider.hash = CounterViewModel.CONTRACT_HASH;
        provider.create = () => new CounterViewModel ();
        provider.show = show;
        return true;
    }
}
