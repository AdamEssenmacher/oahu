namespace OahuPlanner {
    public class TaskDialog : Adw.Dialog {
        public TaskDetailViewModel model;
        public Gtk.Entry draft = new Gtk.Entry ();
        public Adw.SpinRow minutes = new Adw.SpinRow.with_range (15, 480, 15);
        public Gtk.Button complete = new Gtk.Button ();
        public Gtk.Button save = new Gtk.Button.with_label ("Save");
        public Gtk.Button remove_task = new Gtk.Button.with_label ("Delete Task…");
        public Gtk.Button later = new Gtk.Button.with_label ("+15 min");
        public bool busy { get { return model.phase == EditPhase.SAVING; } }

        private GalleryViewModel gallery;
        private string key;
        private Adw.WindowTitle heading = new Adw.WindowTitle ("Task", "");
        private Gtk.Button star = new Gtk.Button ();
        private Adw.ActionRow start = new Adw.ActionRow ();
        private Gtk.Label hint = new Gtk.Label (null);
        private OahuGtk.TextBinding binding;
        private Gtk.Box form = new Gtk.Box (Gtk.Orientation.VERTICAL, 18);
        private bool syncing;

        public TaskDialog (GalleryViewModel owner, string task_key, TaskDetailViewModel task) {
            Object (title: "Task Details", content_width: 480, content_height: 540, can_close: false);
            gallery = owner;
            key = task_key;
            model = task;
            model.begin_edit ();
            var toolbar = new Adw.ToolbarView ();
            var header = new Adw.HeaderBar ();
            header.title_widget = heading;
            star.clicked.connect (model.toggle_favorite);
            header.pack_start (star);
            toolbar.add_top_bar (header);
            form.margin_start = form.margin_end = form.margin_bottom = 24;
            form.margin_top = 12;

            var fields = new Adw.PreferencesGroup ();
            fields.title = "Task title";
            draft.placeholder_text = "Enter a task title";
            binding = new OahuGtk.TextBinding (draft);
            binding.proposed.connect ((key, text) => model.edit_draft_title (text));
            draft.activate.connect (save_draft);
            fields.add (draft);
            form.append (fields);
            var schedule = new Adw.PreferencesGroup ();
            schedule.title = "Schedule";
            minutes.title = "Minutes";
            minutes.notify["value"].connect (() => {
                if (!syncing) model.edit_draft_minutes ((int) minutes.value);
            });
            schedule.add (minutes);
            start.title = "Start";
            var earlier = new Gtk.Button.with_label ("−15 min");
            earlier.valign = later.valign = Gtk.Align.CENTER;
            earlier.clicked.connect (() => model.edit_start (model.start - 900000));
            later.clicked.connect (() => model.edit_start (model.start + 900000));
            start.add_suffix (earlier);
            start.add_suffix (later);
            schedule.add (start);
            form.append (schedule);

            var actions = new Gtk.Box (Gtk.Orientation.HORIZONTAL, 16);
            hint.xalign = 0;
            hint.hexpand = true;
            hint.wrap = true;
            hint.add_css_class ("dim-label");
            actions.append (hint);
            save.valign = Gtk.Align.CENTER;
            save.add_css_class ("suggested-action");
            save.clicked.connect (save_draft);
            actions.append (save);
            form.append (actions);
            form.append (new Gtk.Separator (Gtk.Orientation.HORIZONTAL));
            complete.clicked.connect (model.toggle_completed);
            form.append (complete);
            remove_task.add_css_class ("destructive-action");
            remove_task.add_css_class ("flat");
            remove_task.clicked.connect (() => confirm (this, "Delete Task?",
                "You can undo the deletion in this workspace.", "_Delete", delete_task));
            form.append (remove_task);
            var scroll = new Gtk.ScrolledWindow ();
            scroll.hscrollbar_policy = Gtk.PolicyType.NEVER;
            scroll.child = form;
            toolbar.content = scroll;
            child = toolbar;
            close_attempt.connect (leave);
            model.notify.connect (refresh);
            refresh ();
        }

        private void refresh () {
            syncing = true;
            heading.title = model.title;
            star.icon_name = model.is_favorite ? "starred-symbolic" : "non-starred-symbolic";
            star.tooltip_text = model.is_favorite ? "Remove from favorites" : "Add to favorites";
            complete.label = model.completed ? "Reopen Task" : "Complete Task";
            start.subtitle = new DateTime.from_unix_local (model.start / 1000).format ("%b %e, %Y · %H:%M");
            binding.update (model.draft_title);
            minutes.value = model.draft_minutes;
            save.sensitive = model.can_save;
            save.label = model.phase == EditPhase.FAILED ? "Retry" : "Save";
            form.sensitive = star.sensitive = !busy;
            hint.label = busy ? "Saving task…" : model.phase == EditPhase.FAILED
                ? "Save failed. Your draft is still here." : model.has_changes
                ? "Unsaved draft" : "Start time, completion and favorites save immediately.";
            syncing = false;
            if (model.phase == EditPhase.SAVED) force_close ();
        }

        private void save_draft () {
            binding.flush ();
            if (model.can_save) model.save (false);
        }

        private void leave () {
            if (busy) return;
            binding.flush ();
            if (model.has_changes)
                confirm (this, "Discard Draft?", "The title and minutes will revert to their saved values.",
                    "_Discard", discard);
            else discard ();
        }

        private void discard () {
            model.discard ();
            force_close ();
        }

        private void delete_task () {
            model.discard ();
            var keys = new GenericArray<string> ();
            keys.add (key);
            gallery.delete_tasks (keys);
            force_close ();
        }
    }
}
