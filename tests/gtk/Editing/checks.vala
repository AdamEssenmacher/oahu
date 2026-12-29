namespace OahuEditing {
    private void capture (WorkspaceWindow window, string path) {
        var picture = new Gtk.WidgetPaintable (window);
        var snapshot = new Gtk.Snapshot ();
        picture.snapshot (snapshot, window.get_width (), window.get_height ());
        var node = snapshot.to_node ();
        if (node == null || !window.get_renderer ().render_texture (node, null).save_to_png (path))
            error ("Could not save %s", path);
    }

    [CCode (cname = "editing_resolves")]
    public bool resolves (int64 id) {
        return OahuGtk.Mount.resolve (id) != null;
    }

    private async void next_pass (uint milliseconds = 0) {
        if (milliseconds == 0) Idle.add (next_pass.callback);
        else Timeout.add (milliseconds, next_pass.callback);
        yield;
    }

    // Drive the input method already attached to GtkText. GTK's simple
    // context has a deterministic Ctrl+Shift+U hex input sequence on Wayland.
    private Gtk.IMContext input (Gtk.Entry entry) {
        assert (entry.grab_focus_without_selecting ());
        var controllers = ((Gtk.Text) entry.get_delegate ()).observe_controllers ();
        for (uint i = 0; i < controllers.get_n_items (); ++i) {
            var keys = controllers.get_item (i) as Gtk.EventControllerKey;
            if (keys == null) continue;
            var im = keys.get_im_context () as Gtk.IMMulticontext;
            if (im == null) continue;
            im.set_context_id ("gtk-im-context-simple");
            return im;
        }
        error ("Missing entry input method");
    }

    private void hex_key (Gtk.IMContext im, Gtk.Window window, uint key) {
        var display = window.get_display ();
        Gdk.KeymapKey[] keys;
        assert (display.map_keyval (key, out keys));
        assert (im.filter_key (true, window.get_surface (), display.get_default_seat ().get_keyboard (),
            Gdk.CURRENT_TIME, keys[0].keycode, Gdk.ModifierType.CONTROL_MASK | Gdk.ModifierType.SHIFT_MASK, 0));
    }

    private async void check_title (WorkspaceWindow window, EditorPage page) {
        int proposals = 0;
        page.title_binding.proposed.connect (() => ++proposals);
        var editor = page.model;
        // The entry reports the high endpoint for a backwards selection.
        // Its delegate tracks the actual caret.
        var field = (Gtk.Text) page.title_entry.get_delegate ();
        var im = input (page.title_entry);
        assert (field.text == "PLAN");
        field.set_position (2);
        im.commit ("x");
        yield next_pass ();
        assert (field.text == "PLXAN" && editor.title == field.text && field.get_position () == 3);
        im.commit ("!");
        yield next_pass ();
        assert (field.text == "PLXAN" && field.get_position () == 3 && proposals == 2);

        field.select_region (5, 3);
        editor.replace_title ("🧑‍💻PLXAN");
        int start, end;
        assert (field.get_selection_bounds (out start, out end));
        assert (start == 6 && end == 8 && field.get_position () == start && proposals == 2);
        im.commit ("!");
        yield next_pass ();
        assert (field.text == "🧑‍💻PLXAN" && field.get_position () == 8 && proposals == 3);
        editor.replace_title ("eB");
        field.set_position (1);
        editor.replace_title ("e\u0301B");
        assert (field.get_position () == 2);
        editor.replace_title ("AB");
        field.set_position (1);
        hex_key (im, window, Gdk.Key.U);
        hex_key (im, window, Gdk.Key.E);
        hex_key (im, window, '9');
        yield next_pass ();
        assert (page.title_binding.composing && editor.title == "AB" && proposals == 3);
        hex_key (im, window, Gdk.Key.Return);
        yield next_pass ();
        assert (!page.title_binding.composing && field.text == "AÉB" && editor.title == field.text);
        assert (field.get_position () == 2 && proposals == 4);

        hex_key (im, window, Gdk.Key.U);
        editor.replace_title ("REMOTE");
        yield next_pass ();
        assert (page.title_binding.composing && field.text == "AÉB");
        im.reset ();
        yield next_pass ();
        assert (field.text == "REMOTE" && proposals == 4);
        hex_key (im, window, Gdk.Key.U);
        hex_key (im, window, '6');
        hex_key (im, window, '2');
        editor.replace_title ("NEW");
        hex_key (im, window, Gdk.Key.Return);
        yield next_pass ();
        assert (field.text == "NEW" && editor.title == "NEW" && proposals == 4);
        // No GLib turn between the end of composition and the next key.
        field.set_position (3);
        hex_key (im, window, Gdk.Key.U);
        editor.replace_title ("RENEW");
        im.reset ();
        var controllers = page.title_entry.observe_controllers ();
        for (uint i = 0; i < controllers.get_n_items (); ++i) {
            var keys = controllers.get_item (i) as Gtk.EventControllerKey;
            if (keys != null && keys.propagation_phase == Gtk.PropagationPhase.CAPTURE)
                keys.key_pressed (Gdk.Key.s, 0, 0);
        }
        im.commit ("s");
        yield next_pass ();
        assert (field.text == "RENEWS" && editor.title == field.text && proposals == 5);
        stdout.printf ("PASS transformed and refused edits, reversed selection, IME commit, cancel and superseded commit\n");
    }

    private LineEntry? find (Gtk.Widget parent, string key) {
        var row = parent as LineEntry;
        if (row != null && row.binding.key == key && row.get_mapped ()) return row;
        for (var child = parent.get_first_child (); child != null; child = child.get_next_sibling ()) {
            var result = find (child, key);
            if (result != null) return result;
        }
        return null;
    }

    private string line (EditorPage page, uint position) {
        return ((Line) page.model.lines.get_item (position)).text;
    }

    private async void check_rows (WorkspaceWindow window, EditorPage page) {
        var row = find (page.rows, "line-0");
        assert (row != null);
        var im = input (row.entry);
        row.entry.set_position (3);
        im.commit ("a");
        yield next_pass ();
        assert (window.get_focus () == row.entry.get_delegate ());
        assert (row.entry.text == "ROWA 0" && line (page, 0) == "ROWA 0");
        im.commit ("!");
        yield next_pass ();
        assert (row.entry.text == "ROWA 0" && row.entry.get_position () == 4);
        hex_key (im, window, Gdk.Key.U);
        hex_key (im, window, '6');
        hex_key (im, window, '2');
        page.move.clicked ();
        yield next_pass (60);
        assert (find (page.rows, "line-0") == row);
        assert (window.get_focus () == row.entry.get_delegate () && row.binding.composing);
        hex_key (im, window, Gdk.Key.Return);
        yield next_pass ();
        assert (line (page, 1) == "ROWAB 0" && row.entry.text == "ROWAB 0" && line (page, 0) == "ROW 1");
        stdout.printf ("PASS focused row and composition followed the key across a move\n");

        page.title_entry.grab_focus ();
        page.rows.scroll_to (250, Gtk.ListScrollFlags.NONE, null);
        while (find (page.rows, "line-250") == null) yield next_pass (30);
        page.rows.scroll_to (520, Gtk.ListScrollFlags.NONE, null);
        while (find (page.rows, "line-520") == null) yield next_pass (30);
        var reused = find (page.rows, "line-520");
        assert (reused != null && reused.reuses > 0 && reused.entry.text == "ROW 520");
        assert (!reused.binding.composing);
        im = input (reused.entry);
        reused.entry.set_position (0);
        im.commit ("z");
        yield next_pass ();
        im.commit ("!");
        yield next_pass ();
        assert (line (page, 520) == "ZROW 520" && reused.entry.text == "ZROW 520");
        assert (reused.entry.get_position () == 1 && line (page, 1) == "ROWAB 0");
        // Force an equal-text rebind before an idle proposal can run. Then
        // change key again with an active preedit. Neither can cross keys.
        im.commit ("q");
        reused.binding.update ("ZROW 520", "other");
        yield next_pass ();
        assert (reused.entry.text == "ZROW 520" && line (page, 520) == "ZROW 520");
        hex_key (im, window, Gdk.Key.U);
        assert (reused.binding.composing);
        reused.binding.update ("ZROW 520", "line-520");
        string preedit;
        Pango.AttrList attrs;
        int caret;
        im.get_preedit_string (out preedit, out attrs, out caret);
        assert (preedit == "" && !reused.binding.composing && reused.entry.get_position () == 8);
        stdout.printf ("PASS edits to a recycled list item reached its new key only\n");
    }

    private async void exercise (WorkspaceWindow window) {
        assert (!resolves (0) && !resolves (-1));
        window.open_editor.clicked ();
        while (window.page == null || !window.page.get_mapped ()) yield next_pass (30);
        var page = window.page;
        int64 id = window.model.editor_id;
        var retained = new OahuGtk.Mount (id);
        assert (id > (1LL << 53) && retained.model == page.model);
        yield next_pass (200);
        string? path = Environment.get_variable ("OAHU_GTK_CAPTURE");
        if (path != null) capture (window, path);
        yield check_title (window, page);
        yield check_rows (window, page);
        page.back.clicked ();
        assert (!resolves (id) && retained.model == page.model);
        while (retained.model != null || window.page != null) yield next_pass (30);
        page.model.replace_title ("Detached");
        assert (page.model.title == "RENEWS");
        window.open_editor.clicked ();
        while (window.page == null) yield next_pass (30);
        assert (window.model.editor_id != id && !resolves (id) && window.page.model.title == "PLAN");
        stdout.printf ("PASS immediate unregistration, deferred detach and reopen with a fresh ID\n");
        window.close ();
    }

    [CCode (cname = "editing_check")]
    public void check () {
        exercise.begin ((WorkspaceWindow) app.active_window);
    }
}
