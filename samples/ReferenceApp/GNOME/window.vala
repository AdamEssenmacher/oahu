namespace OahuPlanner {
    private Gtk.DropDown choices (string[] labels) {
        var items = new Gtk.StringList (null);
        foreach (var label in labels) items.append (label);
        return new Gtk.DropDown (items, null);
    }

    public enum Section { AGENDA, TASKS, FAVORITES, INBOX }

    public class PlannerWindow : Adw.ApplicationWindow {
        public GalleryViewModel gallery;
        public Board board;
        public InboxPage inbox;
        public Gtk.DropDown workspace = choices ({ "Studio", "Home" });
        public Gtk.ListBox navigation = new Gtk.ListBox ();
        public Gtk.Button add_task = new Gtk.Button.with_label ("New Task");
        public Gtk.Button undo = new Gtk.Button.with_label ("Undo Deletion");
        public Gtk.Label storage = new Gtk.Label (null);
        public Gtk.Button recover = new Gtk.Button.with_label ("Restore Example Tasks…");
        public TaskDialog? detail;

        private const string[] TITLES = { "Agenda", "All Tasks", "Favorites", "Inbox" };
        private const string[] ICONS = { "x-office-calendar-symbolic", "view-list-symbolic",
                                         "starred-symbolic", "mail-unread-symbolic" };
        private Adw.OverlaySplitView split = new Adw.OverlaySplitView ();
        private Adw.ToolbarView main_view = new Adw.ToolbarView ();
        private Adw.WindowTitle heading = new Adw.WindowTitle ("Agenda", "");
        private Adw.StatusPage problem = new Adw.StatusPage ();
        private Gtk.Button retry = new Gtk.Button.with_label ("Retry Save");
        private Gtk.Image status_icon = new Gtk.Image ();
        private Section section;
        private bool quitting;
        private bool discard_on_exit;

        public PlannerWindow (Adw.Application app, GalleryViewModel gallery) {
            Object (application: app, title: "Oahu Planner", default_width: 920, default_height: 620,
                    width_request: 360, height_request: 420);
            this.gallery = gallery;
            board = new Board (gallery);
            board.visit.connect (open_task);
            inbox = new InboxPage (gallery);

            split.sidebar = sidebar ();
            split.min_sidebar_width = 210;
            split.max_sidebar_width = 248;
            split.content = main_view;
            var header = new Adw.HeaderBar ();
            header.title_widget = heading;
            var menu = new Gtk.Button.from_icon_name ("sidebar-show-symbolic");
            menu.tooltip_text = "Show projects";
            menu.clicked.connect (() => split.show_sidebar = true);
            split.bind_property ("collapsed", menu, "visible", BindingFlags.SYNC_CREATE);
            header.pack_start (menu);
            add_task.add_css_class ("suggested-action");
            add_task.clicked.connect (create_task);
            header.pack_end (add_task);
            main_view.add_top_bar (header);
            var narrow = new Adw.Breakpoint (Adw.BreakpointCondition.parse ("max-width: 700sp"));
            narrow.add_setter (split, "collapsed", true);
            add_breakpoint (narrow);
            content = split;

            recover.halign = Gtk.Align.CENTER;
            recover.add_css_class ("pill");
            recover.clicked.connect (retry_open);
            problem.child = recover;
            gallery.notify["selection"].connect (select_workspace);
            gallery.notify["project"].connect (refresh_heading);
            gallery.notify["storage"].connect (refresh);
            this.gallery.bind_property ("can-undo-delete", undo, "visible", BindingFlags.SYNC_CREATE);
            close_request.connect (try_close);
            navigation.select_row (navigation.get_row_at_index (0));
            select_workspace ();
        }

        private Gtk.Widget sidebar () {
            var toolbar = new Adw.ToolbarView ();
            var header = new Adw.HeaderBar ();
            header.title_widget = new Adw.WindowTitle ("Oahu Planner", "");
            toolbar.add_top_bar (header);
            var box = new Gtk.Box (Gtk.Orientation.VERTICAL, 10);
            box.margin_top = 16;
            box.margin_bottom = 18;
            var label = new Gtk.Label ("Workspace");
            label.add_css_class ("heading");
            label.xalign = 0;
            label.margin_start = 18;
            box.append (label);
            workspace.margin_start = workspace.margin_end = 14;
            workspace.margin_bottom = 10;
            workspace.tooltip_text = "Choose workspace";
            workspace.notify["selected"].connect (() => {
                if (workspace.selected != (uint) gallery.selection)
                    gallery.edit_selection ((Workspace) workspace.selected);
            });
            box.append (workspace);
            navigation.add_css_class ("navigation-sidebar");
            for (int i = 0; i < TITLES.length; ++i) {
                var item = new Gtk.Box (Gtk.Orientation.HORIZONTAL, 12);
                item.append (new Gtk.Image.from_icon_name (ICONS[i]));
                item.append (new Gtk.Label (TITLES[i]));
                navigation.append (item);
            }
            navigation.row_selected.connect (row => {
                if (row == null) return;
                section = (Section) row.get_index ();
                board.show_section (section);
                refresh ();
            });
            navigation.row_activated.connect (() => {
                if (split.collapsed) split.show_sidebar = false;
            });
            box.append (navigation);
            var footer = new Gtk.Box (Gtk.Orientation.VERTICAL, 10);
            footer.margin_start = footer.margin_end = 14;
            footer.vexpand = true;
            footer.valign = Gtk.Align.END;
            undo.clicked.connect (gallery.undo_delete);
            footer.append (undo);
            retry.clicked.connect (gallery.retry_write);
            footer.append (retry);
            var status = new Gtk.Box (Gtk.Orientation.HORIZONTAL, 8);
            storage.wrap = true;
            storage.xalign = 0;
            status.add_css_class ("caption");
            status.append (status_icon);
            status.append (storage);
            footer.append (status);
            box.append (footer);
            toolbar.content = box;
            return toolbar;
        }

        private void select_workspace () {
            workspace.selected = (uint) gallery.selection;
            board.show_section (section);
            refresh ();
        }

        private void refresh_heading () {
            heading.title = TITLES[section];
            heading.subtitle = gallery.project;
        }

        private bool failed () {
            return gallery.storage == StoragePhase.CONFLICT || gallery.storage == StoragePhase.WRITE_FAILED;
        }

        private void refresh () {
            refresh_heading ();
            var state = gallery.storage;
            bool invalid = state == StoragePhase.INVALID_PLANNER;
            bool loading = state == StoragePhase.LOADING;
            bool ready = !loading && !invalid && state != StoragePhase.READ_FAILED;
            workspace.sensitive = navigation.sensitive = ready;
            add_task.visible = ready && (section == Section.AGENDA || section == Section.TASKS);
            retry.visible = state == StoragePhase.WRITE_FAILED;
            if (!ready) {
                problem.icon_name = loading ? "document-open-symbolic" : "dialog-warning-symbolic";
                problem.title = loading ? "Opening Planner" : "Couldn’t Open Planner";
                problem.description = loading ? "" : invalid
                    ? "The saved file is unreadable. You can restore the example tasks and keep a backup."
                    : "Check access to the planner file and try again.";
                recover.visible = !loading;
                recover.label = invalid ? "Restore Example Tasks…" : "Try Again";
            }
            // libadwaita 1.5 checks for an unparented widget even on a no-op assignment.
            Gtk.Widget page = !ready ? (Gtk.Widget) problem : section == Section.INBOX ? (Gtk.Widget) inbox : board;
            if (main_view.content != page) main_view.content = page;

            switch (state) {
            case StoragePhase.LOADING: storage.label = "Opening planner…"; break;
            case StoragePhase.READY: storage.label = "Saved on this device"; break;
            case StoragePhase.SAVING: storage.label = "Saving changes…"; break;
            case StoragePhase.SAVED: storage.label = "Changes saved"; break;
            case StoragePhase.WRITE_FAILED: storage.label = "Couldn’t save changes"; break;
            case StoragePhase.CONFLICT: storage.label = "The file changed elsewhere. Reopen the app to reload it."; break;
            default: storage.label = "File unavailable"; break;
            }
            status_icon.icon_name = failed () || invalid || state == StoragePhase.READ_FAILED
                ? "dialog-warning-symbolic" : loading || state == StoragePhase.SAVING
                ? "alarm-symbolic" : "document-save-symbolic";
            if (quitting && state != StoragePhase.SAVING && (detail == null || !detail.busy)) {
                quitting = false;
                Idle.add (() => { close (); return Source.REMOVE; });
            }
        }

        private void retry_open () {
            if (gallery.storage != StoragePhase.INVALID_PLANNER) {
                gallery.load_planner ();
                return;
            }
            confirm (this, "Restore Example Tasks?",
                "The original file will be backed up beside the planner before it is replaced.",
                "_Restore", gallery.recover_planner);
        }

        private void create_task () {
            var dialog = new Adw.AlertDialog ("New Task", gallery.project);
            var entry = new Gtk.Entry ();
            entry.placeholder_text = "Task title";
            entry.activates_default = true;
            dialog.extra_child = entry;
            dialog.add_response ("cancel", "_Cancel");
            dialog.add_response ("add", "_Add");
            dialog.set_response_appearance ("add", Adw.ResponseAppearance.SUGGESTED);
            dialog.set_response_enabled ("add", false);
            dialog.default_response = "add";
            dialog.close_response = "cancel";
            entry.changed.connect (enable_add);
            dialog.response.connect (add_response);
            dialog.present (this);
            entry.grab_focus ();
        }

        private void enable_add (Gtk.Editable entry) {
            var dialog = (Adw.AlertDialog) visible_dialog;
            dialog.set_response_enabled ("add", entry.text.strip () != "");
        }

        private void add_response (Adw.AlertDialog dialog, string id) {
            if (id == "add") gallery.add_task (((Gtk.Entry) dialog.extra_child).text);
        }

        private void open_task (TaskRow row) {
            if (detail != null) return;
            var model = OahuGtk.Mount.resolve (row.mount_id) as TaskDetailViewModel;
            if (model == null) return;
            detail = new TaskDialog (gallery, row.key, model);
            detail.closed.connect (detail_closed);
            detail.present (this);
        }

        private void detail_closed () {
            detail = null;
            refresh ();
        }

        private bool try_close () {
            if (discard_on_exit) return false;
            if (gallery.storage == StoragePhase.SAVING || (detail != null && detail.busy)) {
                quitting = true;
                return true;
            }
            if (failed () || (detail != null && detail.model.has_changes)) {
                confirm (this, "Close Without Saving?", "Unsaved changes will be lost.", "_Close", () => {
                    discard_on_exit = true;
                    close ();
                });
                return true;
            }
            return false;
        }
    }

    public delegate void Accepted ();

    public void confirm (Gtk.Widget parent, string heading, string body, string action, owned Accepted accept) {
        var dialog = new Adw.AlertDialog (heading, body);
        dialog.add_response ("cancel", "_Cancel");
        dialog.add_response ("accept", action);
        dialog.set_response_appearance ("accept", Adw.ResponseAppearance.DESTRUCTIVE);
        dialog.default_response = dialog.close_response = "cancel";
        dialog.response.connect (id => {
            if (id == "accept") accept ();
        });
        dialog.present (parent);
    }
}
