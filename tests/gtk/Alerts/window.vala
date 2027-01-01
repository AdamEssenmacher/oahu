namespace OahuAlerts {
    // This window is shared by the live app and the standalone preview.
    public class AlertsWindow : Adw.ApplicationWindow {
        public ControlsViewModel model;
        public Gtk.Label summary = new Gtk.Label (null);
        public Adw.SwitchRow enabled = new Adw.SwitchRow ();
        public Adw.ComboRow frequency = new Adw.ComboRow ();
        public Adw.SpinRow repeats = new Adw.SpinRow.with_range (1, 5, 1);
        public Gtk.Scale volume = new Gtk.Scale.with_range (Gtk.Orientation.HORIZONTAL, 0, 100, 5);
        private Gtk.Label percent = new Gtk.Label (null);
        private bool updating;

        public AlertsWindow (Adw.Application app, ControlsViewModel model) {
            Object (application: app, title: "Alerts", default_width: 424);
            this.model = model;
            var toolbar = new Adw.ToolbarView ();
            toolbar.add_top_bar (new Adw.HeaderBar ());
            var box = new Gtk.Box (Gtk.Orientation.VERTICAL, 20);
            box.margin_start = box.margin_end = 24;
            box.margin_top = 12;
            box.margin_bottom = 24;
            var icon = new Gtk.Image.from_icon_name ("preferences-system-notifications-symbolic");
            icon.pixel_size = 48;
            icon.add_css_class ("accent");
            box.append (icon);
            summary.add_css_class ("title-1");
            box.append (summary);

            var options = new Adw.PreferencesGroup ();
            enabled.title = "Enable alerts";
            options.add (enabled);
            frequency.title = "Frequency";
            var choices = new Gtk.StringList (null);
            choices.append ("Daily");
            choices.append ("Weekly");
            frequency.model = choices;
            options.add (frequency);
            repeats.title = "Repeats";
            options.add (repeats);
            var sound = new Adw.ActionRow ();
            sound.title = "Volume";
            volume.set_size_request (160, -1);
            volume.valign = Gtk.Align.CENTER;
            volume.set_round_digits (0);
            percent.add_css_class ("numeric");
            percent.width_chars = 4;
            percent.xalign = 1;
            sound.add_suffix (volume);
            sound.add_suffix (percent);
            options.add (sound);
            box.append (options);

            var reset = new Gtk.Button.with_mnemonic ("_Reset");
            reset.halign = Gtk.Align.CENTER;
            reset.add_css_class ("pill");
            reset.clicked.connect (model.reset);
            box.append (reset);
            toolbar.content = box;
            content = toolbar;

            enabled.notify["active"].connect (() => {
                if (updating || enabled.active == model.enabled) return;
                bool requested = enabled.active;
                if (requested && !model.allowed) model.grant ();
                model.edit_enabled (requested);
            });
            frequency.notify["selected"].connect (() => {
                if (!updating && frequency.selected != model.frequency)
                    model.edit_frequency ((Delivery) frequency.selected);
            });
            repeats.notify["value"].connect (() => {
                if (!updating && repeats.value != model.repeats)
                    model.edit_repeats ((int) repeats.value);
            });
            volume.value_changed.connect (() => {
                if (!updating && volume.get_value () != model.volume)
                    model.edit_volume (volume.get_value ());
            });
            model.notify.connect (refresh);
            refresh ();
        }

        private void refresh () {
            updating = true;
            summary.label = model.summary;
            enabled.active = model.enabled;
            frequency.selected = model.frequency;
            repeats.value = model.repeats;
            volume.set_range (0, model.limit);
            volume.set_value (model.volume);
            percent.label = "%.0f%%".printf (model.volume);
            frequency.sensitive = repeats.sensitive = volume.sensitive = model.enabled;
            updating = false;
        }
    }
}
