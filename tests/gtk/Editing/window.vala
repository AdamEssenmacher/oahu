namespace OahuEditing {
    public class WorkspaceWindow : Adw.ApplicationWindow {
        public WorkspaceViewModel model;
        public Gtk.Button open_editor = new Gtk.Button.with_mnemonic ("_Open Editor");
        public EditorPage? page;
        private Adw.ToolbarView home = new Adw.ToolbarView ();

        public WorkspaceWindow (Adw.Application app, WorkspaceViewModel model) {
            Object (application: app, title: "Workspace", default_width: 440, default_height: 530);
            this.model = model;
            home.add_top_bar (new Adw.HeaderBar ());
            var status = new Adw.StatusPage ();
            status.icon_name = "document-edit-symbolic";
            status.title = "Plan editor";
            status.description = "Each editor starts with a fresh plan.";
            open_editor.add_css_class ("suggested-action");
            open_editor.add_css_class ("pill");
            open_editor.halign = Gtk.Align.CENTER;
            open_editor.clicked.connect (model.show_editor);
            status.child = open_editor;
            home.content = status;
            model.notify["editor-id"].connect (navigate);
            navigate ();
        }

        private void navigate () {
            var editor = OahuGtk.Mount.resolve (model.editor_id) as EditorViewModel;
            page = editor != null ? new EditorPage (editor) : null;
            content = page != null ? (Gtk.Widget) page : home;
        }
    }

    public class EditorPage : Gtk.Box {
        public EditorViewModel model;
        public Gtk.Entry title_entry = new Gtk.Entry ();
        public OahuGtk.TextBinding title_binding;
        public Gtk.Button back = new Gtk.Button.from_icon_name ("go-previous-symbolic");
        public Gtk.Button move = new Gtk.Button.with_mnemonic ("_Swap First Two");
        public Gtk.ListView rows;
        private OahuGtk.EditableRows editors;

        public EditorPage (EditorViewModel model) {
            Object (orientation: Gtk.Orientation.VERTICAL);
            this.model = model;
            var toolbar = new Adw.ToolbarView ();
            var header = new Adw.HeaderBar ();
            header.title_widget = new Adw.WindowTitle ("Edit Plan", "");
            back.tooltip_text = "Back to Workspace";
            back.clicked.connect (model.dismiss);
            header.pack_start (back);
            toolbar.add_top_bar (header);

            var box = new Gtk.Box (Gtk.Orientation.VERTICAL, 12);
            box.margin_start = box.margin_end = box.margin_bottom = 24;
            box.margin_top = 12;
            var title = new Adw.PreferencesGroup ();
            title.title = "Title";
            title.description = "Text becomes uppercase. Edits with ! are refused.";
            title_entry.placeholder_text = "Plan title";
            title.add (title_entry);
            box.append (title);
            title_binding = new OahuGtk.TextBinding (title_entry);
            title_binding.proposed.connect (edit);
            model.notify["title"].connect (refresh);
            refresh ();

            var lines = new Adw.PreferencesGroup ();
            lines.title = "Lines";
            move.clicked.connect (model.move_first);
            lines.header_suffix = move;
            var factory = new Gtk.SignalListItemFactory ();
            factory.setup.connect (setup_row);
            factory.bind.connect (bind_row);
            factory.unbind.connect (unbind_row);
            editors = new OahuGtk.EditableRows (model.lines);
            rows = new Gtk.ListView (new Gtk.NoSelection (editors.model), factory);
            rows.show_separators = true;
            rows.add_css_class ("boxed-list");
            var scroll = new Gtk.ScrolledWindow ();
            scroll.add_css_class ("card");
            scroll.hscrollbar_policy = Gtk.PolicyType.NEVER;
            scroll.vexpand = true;
            scroll.child = rows;
            lines.add (scroll);
            box.append (lines);
            toolbar.content = box;
            append (toolbar);
        }

        private void refresh () {
            title_binding.update (model.title);
        }

        private void edit (string key, string text) {
            model.edit_title (text);
        }

        private void setup_row (Object item) {
            ((Gtk.ListItem) item).child = new LineEntry (model);
        }

        private void bind_row (Object item) {
            var slot = (Gtk.ListItem) item;
            ((LineEntry) slot.child).bind_line ((OahuGtk.EditableRow) slot.item);
        }

        private void unbind_row (Object item) {
            ((LineEntry) ((Gtk.ListItem) item).child).unbind_line ();
        }
    }

    public class LineEntry : Gtk.Box {
        public Gtk.Entry entry = new Gtk.Entry ();
        public OahuGtk.TextBinding binding;
        public int reuses;
        private EditorViewModel model;
        private OahuGtk.EditableRow? item;

        public LineEntry (EditorViewModel model) {
            this.model = model;
            margin_start = margin_end = 8;
            margin_top = margin_bottom = 6;
            entry.has_frame = false;
            entry.hexpand = true;
            append (entry);
            binding = new OahuGtk.TextBinding (entry);
            binding.proposed.connect (revise);
        }

        public void bind_line (OahuGtk.EditableRow item) {
            this.item = item;
            item.notify["row"].connect (refresh);
            refresh ();
        }

        public void unbind_line () {
            item.notify["row"].disconnect (refresh);
            item = null;
        }

        private void refresh () {
            var line = (Line) item.row;
            if (binding.key != null && binding.key != line.key) ++reuses;
            binding.update (line.text, line.key);
        }

        private void revise (string key, string text) {
            if (item != null && item.row.key == key)
                model.revise (new Line (key, text));
        }
    }
}
