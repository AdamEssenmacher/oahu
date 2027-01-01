namespace OahuCounter {
    public static bool passed;

    private void capture (CounterWindow window, string name) {
        var folder = Environment.get_variable ("OAHU_GTK_CAPTURE");
        if (folder == null)
            return;
        var paintable = new Gtk.WidgetPaintable (window);
        var snapshot = new Gtk.Snapshot ();
        paintable.snapshot (snapshot, window.get_width (), window.get_height ());
        var node = snapshot.to_node ();
        if (node == null || !window.get_renderer ().render_texture (node, null)
                .save_to_png (Path.build_filename (folder, name + ".png")))
            error ("Could not capture %s", name);
    }

    // Activate the real buttons. GTK animates activation before emitting clicked.
    public void exercise (Adw.Application app, bool pair) {
        unowned var windows = app.get_windows ();
        assert (windows.length () == (pair ? 2 : 1));
        var first = (CounterWindow) windows.data;
        var last = (CounterWindow) windows.last ().data;
        int step = 0;
        int ticks = 0;
        Timeout.add (50, () => {
            if (++ticks == 200)
                error ("Timed out at step %d, labels %s and %s", step, first.count.label, last.count.label);
            switch (step) {
            case 0:
                if (!first.get_mapped () || !last.get_mapped ())
                    break;
                assert (first.count.label == "41" && last.count.label == "41");
                capture (first, "Initial");
                assert (((Gtk.Widget) first.increment).activate ());
                step++;
                break;
            case 1:
                if (first.count.label != "42" || last.count.label != "42")
                    break;
                capture (last, "Incremented");
                assert (((Gtk.Widget) last.reset).activate ());
                step++;
                break;
            case 2:
                if (first.count.label != "41" || last.count.label != "41")
                    break;
                if (!pair) {
                    passed = true;
                    stdout.printf ("PASS native GTK counter 41 -> 42 -> 41\n");
                    first.close ();
                    return Source.REMOVE;
                }
                first.close ();
                step++;
                break;
            case 3:
                if (!first.disconnected)
                    break;
                assert (app.get_windows ().length () == 1 && last.get_mapped ());
                assert (((Gtk.Widget) last.increment).activate ());
                step++;
                break;
            case 4:
                if (last.count.label != "42")
                    break;
                assert (first.count.label == "41" && first.model.count == 41);
                assert (last.model.count == 42);
                passed = true;
                stdout.printf ("PASS two GTK windows 41 -> 42 -> 41, then only the survivor reached 42\n");
                last.close ();
                return Source.REMOVE;
            }
            return Source.CONTINUE;
        });
    }
}
