namespace OahuPlanner {
    private async void pause (uint milliseconds = 30) {
        Timeout.add (milliseconds, pause.callback);
        yield;
    }

    private delegate bool Ready ();

    private async void wait_for (string step, owned Ready ready) {
        int64 deadline = get_monotonic_time () + 12 * TimeSpan.SECOND;
        while (!ready ()) {
            if (get_monotonic_time () > deadline) error ("Timed out waiting for %s", step);
            yield pause ();
        }
    }

    private async void capture (PlannerWindow window, string name) {
        var folder = Environment.get_variable ("OAHU_GTK_CAPTURE");
        if (folder == null) return;
        yield pause (500);
        var picture = new Gtk.WidgetPaintable (window);
        var snapshot = new Gtk.Snapshot ();
        picture.snapshot (snapshot, window.get_width (), window.get_height ());
        var node = snapshot.to_node ();
        string path = Path.build_filename (folder, name + ".png");
        if (node == null || !window.get_renderer ().render_texture (node, null).save_to_png (path))
            error ("Could not capture %s", path);
    }

    private TaskItem? item (PlannerWindow window, string key) {
        for (int i = 0; ; ++i) {
            var row = (TaskItem?) window.board.rows.get_row_at_index (i);
            if (row == null || row.task.key == key) return row;
        }
    }

    private Gtk.Button? find_button (Gtk.Widget parent, string label) {
        var button = parent as Gtk.Button;
        if (button != null && button.label != null && button.label.replace ("_", "") == label)
            return button;
        for (var child = parent.get_first_child (); child != null; child = child.get_next_sibling ()) {
            var result = find_button (child, label);
            if (result != null) return result;
        }
        return null;
    }

    private async void respond (PlannerWindow window, string label) {
        yield wait_for (label + " confirmation", () => window.visible_dialog is Adw.AlertDialog);
        var alert = (Adw.AlertDialog) window.visible_dialog;
        var button = find_button (alert, label);
        if (button == null) error ("Missing action %s", label);
        // libadwaita 1.5 maps the dialog before it opens the sheet containing the buttons.
        yield wait_for (label + " button", () => button.get_mapped () && button.is_sensitive ());
        button.clicked ();
        yield wait_for ("closing " + label, () => window.visible_dialog != alert);
    }

    private bool saved (PlannerWindow window) {
        return window.gallery.storage == StoragePhase.SAVED && window.storage.label == "Changes saved";
    }

    private void agenda (PlannerWindow window, bool done) {
        var proof = item (window, "studio-proof");
        var first = item (window, "studio-illustrations");
        var other = item (window, "studio-references");
        assert (window.gallery.selection == Workspace.STUDIO && window.workspace.selected == 0);
        assert (window.board.rows.get_row_at_index (3) == null && first.get_index () == 0);
        assert (proof.get_index () == (done ? 2 : 1) && other.get_index () == (done ? 1 : 2));
        assert (proof.title == "Check the proof" && proof.check.active == done);
        assert (first.warning.visible && other.warning.visible && proof.warning.visible == !done);
        assert (window.gallery.open_minutes == (done ? 120 : 180));
        assert (window.board.remaining.label == (done ? "120 min remaining" : "180 min remaining"));
    }

    private async TaskDialog open_proof (PlannerWindow window) {
        var row = item (window, "studio-proof");
        assert (row != null && row.get_mapped ());
        assert (((Gtk.Widget) row).activate ());
        yield wait_for ("task details", () => window.detail != null && window.detail.draft.get_mapped ());
        assert (window.detail.model == OahuGtk.Mount.resolve (row.task.mount_id));
        assert (window.detail.draft.text == row.title);
        return window.detail;
    }

    private async void journey (PlannerWindow window, string stage) {
        yield wait_for ("planner load", () => window.get_mapped () && window.gallery.storage != StoragePhase.LOADING);
        if (stage == "recover") {
            assert (window.gallery.storage == StoragePhase.INVALID_PLANNER);
            assert (!window.navigation.sensitive && window.recover.get_mapped ());
            window.recover.clicked ();
            yield respond (window, "Cancel");
            assert (window.gallery.storage == StoragePhase.INVALID_PLANNER);
            window.recover.clicked ();
            yield capture (window, "Recovery");
            yield respond (window, "Restore");
            yield wait_for ("recovery", () => window.gallery.storage == StoragePhase.READY);
        }
        assert (window.gallery.storage == StoragePhase.READY);
        yield wait_for ("agenda", () => window.board.rows.get_mapped ());
        var proof = item (window, "studio-proof");
        switch (stage) {
        case "complete":
            agenda (window, false);
            yield capture (window, "Agenda");
            proof.check.active = true;
            yield wait_for ("saving completion", () => saved (window));
            agenda (window, true);
            assert (proof == item (window, "studio-proof"));
            yield capture (window, "Completed");
            stdout.printf ("PASS Check the proof moved from second to last, 180 to 120 min, two conflicts, Changes saved\n");
            break;
        case "reopen":
            agenda (window, true);
            var dialog = yield open_proof (window);
            assert (dialog.complete.label == "Reopen Task");
            yield capture (window, "Editor");
            dialog.complete.clicked ();
            yield wait_for ("reopening", () => saved (window) && dialog.complete.label == "Complete Task");
            dialog.close ();
            yield wait_for ("return to agenda", () => window.detail == null);
            agenda (window, false);
            stdout.printf ("PASS restart at 120 min, reopened through mounted editor, 180 min remaining\n");
            break;
        case "verify":
            agenda (window, false);
            stdout.printf ("PASS second restart kept the reopened task and 180 min\n");
            break;
        case "edit":
            yield edit (window);
            break;
        case "edited":
            assert (proof.title == "Check the proofs" && !proof.task.is_favorite);
            assert (window.gallery.open_minutes == 300 && window.gallery.studio_tasks.get_n_items () == 5);
            stdout.printf ("PASS restart retained the edits, restored task and both additions\n");
            break;
        case "recover":
        case "recovered":
            agenda (window, false);
            stdout.printf ("PASS example agenda after %s\n", stage);
            break;
        default: error ("Unknown planner check %s", stage);
        }
        window.close ();
    }

    [CCode (cname = "planner_check")]
    public void check (string stage) {
        journey.begin ((PlannerWindow) app.active_window, stage);
    }

    private void navigate (PlannerWindow window, Section section) {
        var row = window.navigation.get_row_at_index (section);
        window.navigation.select_row (row);
        window.navigation.row_activated (row);
    }

    private async void edit (PlannerWindow window) {
        navigate (window, Section.TASKS);
        var proof = item (window, "studio-proof");
        assert (proof.get_index () == 0 && proof.down.sensitive);
        yield capture (window, "Tasks");
        proof.down.clicked ();
        assert (proof.get_index () == 1);
        window.board.search.text = "PrOoF";
        assert (item (window, "studio-references") == null && !proof.up.visible);
        window.board.search.text = "";
        proof = item (window, "studio-proof");
        proof.star.clicked ();
        navigate (window, Section.FAVORITES);
        assert (item (window, "studio-references") == null && proof.task.is_favorite);
        var dialog = yield open_proof (window);
        dialog.minutes.value = 75;
        assert (dialog.model.draft_minutes == 75 && dialog.model.has_changes);
        dialog.close ();
        yield respond (window, "Discard");
        yield wait_for ("discard", () => window.detail == null);
        dialog = yield open_proof (window);
        assert (dialog.minutes.value == 60);
        dialog.draft.set_position (-1);
        ((Gtk.Text) dialog.draft.get_delegate ()).insert_at_cursor ("s");
        yield wait_for ("draft edit", () => dialog.save.sensitive);
        dialog.save.clicked ();
        yield wait_for ("edited title", () => window.detail == null && saved (window));
        assert (proof.title == "Check the proofs");

        var old_id = proof.task.mount_id;
        dialog = yield open_proof (window);
        dialog.remove_task.clicked ();
        yield respond (window, "Delete");
        yield wait_for ("delete", () => window.detail == null && saved (window));
        assert (window.undo.visible && item (window, "studio-proof") == null);
        assert (OahuGtk.Mount.resolve (old_id) == null);
        window.undo.clicked ();
        yield wait_for ("undo", () => saved (window));
        proof = item (window, "studio-proof");
        assert (proof.title == "Check the proofs" && proof.task.mount_id != old_id);
        dialog = yield open_proof (window);
        dialog.close ();
        yield wait_for ("close restored task", () => window.detail == null);
        proof.star.clicked ();
        assert (item (window, "studio-proof") == null);

        navigate (window, Section.INBOX);
        window.inbox.fetch.clicked ();
        yield wait_for ("inbox suggestion", () => window.inbox.accept.visible && window.inbox.accept.sensitive);
        yield capture (window, "Inbox");
        window.inbox.accept.clicked ();
        navigate (window, Section.AGENDA);
        yield wait_for ("inbox addition", () => saved (window) && window.gallery.open_minutes == 240);
        window.add_task.clicked ();
        var entry = (Gtk.Entry) ((Adw.AlertDialog) window.visible_dialog).extra_child;
        entry.text = "Print the cover";
        yield respond (window, "Add");
        yield wait_for ("new task", () => saved (window) && window.gallery.open_minutes == 300);
        window.workspace.selected = 1;
        assert (item (window, "home-seedlings") != null && window.board.remaining.label == "120 min remaining");
        assert (window.gallery.project == "Garden");
        stdout.printf ("PASS reorder, search, favorites, discard, edit, delete, undo, inbox, new task and workspace switch\n");
    }
}
