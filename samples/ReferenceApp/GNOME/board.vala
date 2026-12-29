namespace OahuPlanner {
    public class Board : Gtk.Box {
        public signal void visit (TaskRow row);
        public Gtk.Label remaining = new Gtk.Label (null);
        public Gtk.SearchEntry search = new Gtk.SearchEntry ();
        public Gtk.ListBox rows = new Gtk.ListBox ();

        private GalleryViewModel gallery;
        private Section section;
        private Gtk.Box summary = new Gtk.Box (Gtk.Orientation.HORIZONTAL, 12);
        private Gtk.Label count = new Gtk.Label (null);
        private Adw.StatusPage empty = new Adw.StatusPage ();
        private HashTable<string, TaskItem> entries = new HashTable<string, TaskItem> (str_hash, str_equal);

        public Board (GalleryViewModel gallery) {
            Object (orientation: Gtk.Orientation.VERTICAL);
            this.gallery = gallery;
            var clamp = new Adw.Clamp ();
            clamp.maximum_size = 760;
            clamp.tightening_threshold = 560;
            var box = new Gtk.Box (Gtk.Orientation.VERTICAL, 20);
            box.margin_start = box.margin_end = 28;
            box.margin_top = 20;
            box.margin_bottom = 28;
            search.placeholder_text = "Search tasks";
            search.changed.connect (refresh);
            box.append (search);

            var clock = new Gtk.Image.from_icon_name ("alarm-symbolic");
            clock.pixel_size = 26;
            clock.add_css_class ("accent");
            summary.append (clock);
            clock.margin_start = count.margin_end = 18;
            clock.margin_top = clock.margin_bottom = 16;
            remaining.hexpand = true;
            remaining.xalign = 0;
            remaining.wrap = true;
            count.xalign = 1;
            remaining.add_css_class ("title-2");
            summary.append (remaining);
            count.add_css_class ("dim-label");
            summary.append (count);
            summary.add_css_class ("card");
            box.append (summary);
            empty.icon_name = "view-list-symbolic";
            box.append (empty);
            rows.selection_mode = Gtk.SelectionMode.NONE;
            rows.add_css_class ("boxed-list");
            rows.row_activated.connect (row => visit (((TaskItem) row).task));
            box.append (rows);
            clamp.child = box;
            var scroll = new Gtk.ScrolledWindow ();
            scroll.hscrollbar_policy = Gtk.PolicyType.NEVER;
            scroll.vexpand = true;
            scroll.child = clamp;
            append (scroll);

            gallery.notify["open-minutes"].connect (refresh_total);
            gallery.studio_tasks.items_changed.connect (refresh);
            gallery.home_tasks.items_changed.connect (refresh);
            gallery.studio_agenda.items_changed.connect (refresh);
            gallery.home_agenda.items_changed.connect (refresh);
            refresh_total ();
        }

        public void show_section (Section section) {
            this.section = section;
            summary.visible = section == Section.AGENDA;
            search.visible = !summary.visible;
            search.text = "";
            refresh ();
        }

        private void refresh_total () {
            remaining.label = "%d min remaining".printf (gallery.open_minutes);
        }

        // The shared board publishes different orders for project and agenda.
        // Join by key to get the current mount, including after an undo.
        private void refresh () {
            if (section == Section.INBOX) return;
            bool studio = gallery.selection == Workspace.STUDIO;
            var tasks = studio ? gallery.studio_tasks : gallery.home_tasks;
            var agenda = studio ? gallery.studio_agenda : gallery.home_agenda;
            var by_key = new HashTable<string, TaskRow> (str_hash, str_equal);
            for (uint i = 0; i < tasks.get_n_items (); ++i) {
                var task = (TaskRow) tasks.get_item (i);
                by_key[task.key] = task;
            }
            string query = search.text.strip ().casefold ();
            bool reorder = section == Section.TASKS && query == "";
            var source = section == Section.AGENDA ? agenda : tasks;
            var next = new HashTable<string, TaskItem> (str_hash, str_equal);
            int index = 0;
            for (uint i = 0; i < source.get_n_items (); ++i) {
                var row = (OahuGtk.Row) source.get_item (i);
                var task = by_key[row.key];
                if (task == null || (section == Section.FAVORITES && !task.is_favorite)
                    || !task.title.casefold ().contains (query)) continue;

                var item = entries[row.key] ?? new TaskItem (gallery);
                item.update (task, row as AgendaRow, reorder, (int) tasks.get_n_items (), index);
                next[row.key] = item;
                if (item.get_parent () == null || item.get_index () != index) {
                    if (item.get_parent () != null) rows.remove (item);
                    rows.insert (item, index);
                }
                ++index;
            }
            foreach (var item in entries.get_values ())
                if (!next.contains (item.task.key)) rows.remove (item);
            entries = next;
            count.label = index == 1 ? "1 appointment" : "%d appointments".printf (index);
            rows.visible = index > 0;
            empty.visible = index == 0;
            empty.title = query != "" ? "No Matching Tasks" : section == Section.FAVORITES
                ? "No Favorites Yet" : "No Tasks Yet";
            empty.description = query != "" ? "Try a different title." : section == Section.FAVORITES
                ? "Star tasks to see them here." : "Choose New Task to get started.";
        }
    }

    public class TaskItem : Adw.ActionRow {
        public TaskRow task;
        public Gtk.CheckButton check = new Gtk.CheckButton ();
        public Gtk.Button star = new Gtk.Button ();
        public Gtk.Button up = new Gtk.Button.from_icon_name ("go-up-symbolic");
        public Gtk.Button down = new Gtk.Button.from_icon_name ("go-down-symbolic");
        public Gtk.Box warning = new Gtk.Box (Gtk.Orientation.HORIZONTAL, 5);
        private GalleryViewModel gallery;
        private bool updating;

        public TaskItem (GalleryViewModel owner) {
            Object (activatable: true, use_markup: false, title_lines: 2);
            gallery = owner;
            check.valign = Gtk.Align.CENTER;
            check.toggled.connect (() => {
                if (!updating) gallery.toggle_completed (task.key);
            });
            add_prefix (check);
            warning.append (new Gtk.Image.from_icon_name ("dialog-warning-symbolic"));
            warning.append (new Gtk.Label ("Conflict"));
            warning.add_css_class ("warning");
            warning.add_css_class ("caption-heading");
            add_suffix (warning);
            up.tooltip_text = "Move up";
            down.tooltip_text = "Move down";
            up.clicked.connect (() => gallery.move_task (new TaskMove (task.key, get_index () - 1)));
            down.clicked.connect (() => gallery.move_task (new TaskMove (task.key, get_index () + 1)));
            star.clicked.connect (() => gallery.toggle_task_favorite (task.key));
            foreach (var button in new Gtk.Button[] { up, down, star }) {
                button.valign = Gtk.Align.CENTER;
                button.add_css_class ("flat");
                add_suffix (button);
            }
            var arrow = new Gtk.Image.from_icon_name ("go-next-symbolic");
            arrow.add_css_class ("dim-label");
            add_suffix (arrow);
        }

        public void update (TaskRow row, AgendaRow? appointment, bool reorder, int total, int index) {
            updating = true;
            task = row;
            title = row.title;
            check.active = row.completed;
            check.tooltip_text = (row.completed ? "Reopen " : "Complete ") + row.title;
            if (row.completed) add_css_class ("dim-label");
            else remove_css_class ("dim-label");
            warning.visible = appointment != null && appointment.conflict;
            if (appointment != null) {
                var date = new DateTime.from_unix_local (appointment.start / 1000);
                subtitle = "%s  ·  %d min".printf (date.format ("%a, %b %e  ·  %H:%M"), appointment.minutes);
            } else {
                subtitle = "";
            }
            star.visible = appointment == null;
            star.icon_name = row.is_favorite ? "starred-symbolic" : "non-starred-symbolic";
            star.tooltip_text = row.is_favorite ? "Remove from favorites" : "Add to favorites";
            up.visible = down.visible = reorder;
            up.sensitive = index > 0;
            down.sensitive = index + 1 < total;
            updating = false;
        }
    }
}
