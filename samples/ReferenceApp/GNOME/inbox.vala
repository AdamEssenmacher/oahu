namespace OahuPlanner {
    public class InboxPage : Gtk.Box {
        public Gtk.Button fetch = new Gtk.Button.with_label ("Refresh");
        public Gtk.Button accept = new Gtk.Button.with_label ("Add to Tasks");
        public Gtk.DropDown mode = choices ({ "Normal", "Offline", "Held" });
        public Gtk.Button release = new Gtk.Button.with_label ("Release Reply");
        public Gtk.Button cancel = new Gtk.Button.with_label ("Cancel");
        public InboxViewModel model;
        private Adw.StatusPage status = new Adw.StatusPage ();
        private GalleryViewModel gallery;

        public InboxPage (GalleryViewModel gallery) {
            Object (orientation: Gtk.Orientation.VERTICAL);
            this.gallery = gallery;
            status.icon_name = "mail-unread-symbolic";
            status.vexpand = true;
            var controls = new Gtk.Box (Gtk.Orientation.VERTICAL, 12);
            controls.halign = Gtk.Align.CENTER;
            var line = new Gtk.Box (Gtk.Orientation.HORIZONTAL, 8);
            mode.tooltip_text = "Simulated network response";
            line.append (mode);
            line.append (fetch);
            controls.append (line);
            controls.append (cancel);
            controls.append (release);
            accept.add_css_class ("suggested-action");
            controls.append (accept);
            status.child = controls;
            append (status);
            fetch.clicked.connect (() => model.refresh ((ReplyMode) mode.selected));
            cancel.clicked.connect (() => model.cancel ());
            release.clicked.connect (() => model.release_reply ());
            accept.clicked.connect (() => model.accept ());
            gallery.notify["inbox-id"].connect (select_inbox);
            select_inbox ();
        }

        private void select_inbox () {
            if (model != null) model.notify.disconnect (refresh);
            model = (InboxViewModel) OahuGtk.Mount.resolve (gallery.inbox_id);
            model.notify.connect (refresh);
            refresh ();
        }

        private void refresh () {
            status.title = model.suggestion ?? "Task Suggestions";
            status.description = model.problem ?? (model.busy ? "Refreshing…" :
                model.suggestion == null ? "Refresh to get a suggestion for this workspace." : gallery.project);
            cancel.visible = model.busy;
            release.visible = model.holding;
            accept.visible = model.suggestion != null;
            accept.sensitive = !model.busy;
        }
    }
}
