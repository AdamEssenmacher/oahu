namespace OahuAlerts {
    private void capture (AlertsWindow window, string path) {
        var picture = new Gtk.WidgetPaintable (window);
        var snapshot = new Gtk.Snapshot ();
        picture.snapshot (snapshot, window.get_width (), window.get_height ());
        var node = snapshot.to_node ();
        if (node == null || !window.get_renderer ().render_texture (node, null).save_to_png (path))
            error ("Could not save %s", path);
    }

    private void check (AlertsWindow window, ControlsViewModelPreviews entry) throws OahuGtk.WireError {
        assert (window.summary.label == "Weekly · 75% · 3x");
        assert (window.enabled.active && window.frequency.selected == 1);
        assert (window.volume.get_value () == 75 && window.repeats.value == 3);
        string? path = Environment.get_variable ("OAHU_GTK_CAPTURE");
        if (path != null) capture (window, path);

        window.model.reset ();
        assert (window.model.enabled && window.model.volume == 75);
        window.volume.set_value (55);
        assert (window.model.volume == 55 && entry.model ().volume == 75);
        stdout.printf ("PASS native GTK preview of WeeklyAlerts and isolated edits\n");
    }

    public int main (string[] args) {
        if ("--list" in args) {
            foreach (var fixture in ControlsViewModelPreviews.entries ())
                stdout.printf ("%s\t%s\n", fixture.id, fixture.title);
            return 0;
        }
        var entry = ControlsViewModelPreviews.weekly_alerts ();
        var app = new Adw.Application ("org.oahu.Alerts.Preview", ApplicationFlags.NON_UNIQUE);
        bool passed = false;
        bool test = "--check" in args;
        app.activate.connect (() => {
            try {
                var window = new AlertsWindow (app, entry.model ());
                window.present ();
                if (test) {
                    Timeout.add (150, () => {
                        if (!window.get_mapped ()) return Source.CONTINUE;
                        try {
                            check (window, entry);
                        } catch (OahuGtk.WireError e) { error ("%s", e.message); }
                        passed = true;
                        window.close ();
                        return Source.REMOVE;
                    });
                }
            } catch (OahuGtk.WireError e) { error ("%s", e.message); }
        });
        int result = app.run ({args[0]});
        return test && !passed ? 1 : result;
    }
}
