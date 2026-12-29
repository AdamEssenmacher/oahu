namespace OahuCounter {
    // This file is compiled unchanged for the native and the C#-backed counter.
    public class CounterWindow : Adw.ApplicationWindow {
        public Gtk.Label count = new Gtk.Label (null);
        public Gtk.Button increment = new Gtk.Button.with_mnemonic ("_Increment");
        public Gtk.Button reset = new Gtk.Button.with_mnemonic ("_Reset");
        public CounterViewModel model;
        public bool disconnected;
        private GLib.Binding binding;

        public CounterWindow (Adw.Application app, CounterViewModel model) {
            Object (application: app, title: "Oahu Counter", default_width: 380, default_height: 286);
            this.model = model;
            var toolbar = new Adw.ToolbarView ();
            toolbar.add_top_bar (new Adw.HeaderBar ());
            var content_box = new Gtk.Box (Gtk.Orientation.VERTICAL, 30);
            content_box.halign = Gtk.Align.CENTER;
            content_box.valign = Gtk.Align.CENTER;
            content_box.margin_bottom = 24;
            content_box.margin_start = content_box.margin_end = 24;

            count.add_css_class ("title-1");
            var attributes = new Pango.AttrList ();
            attributes.insert (Pango.attr_scale_new (3));
            count.attributes = attributes;
            content_box.append (count);
            binding = model.bind_property ("count", count, "label", BindingFlags.SYNC_CREATE);

            var actions = new Gtk.Box (Gtk.Orientation.HORIZONTAL, 12);
            reset.add_css_class ("pill");
            increment.add_css_class ("pill");
            increment.add_css_class ("suggested-action");
            reset.clicked.connect (model.reset);
            increment.clicked.connect (model.increment);
            actions.append (reset);
            actions.append (increment);
            content_box.append (actions);
            toolbar.content = content_box;
            content = toolbar;
        }

        public void disconnect_model () {
            disconnected = true;
            binding.unbind ();
            reset.clicked.disconnect (model.reset);
            increment.clicked.disconnect (model.increment);
            destroy ();
        }
    }
}
