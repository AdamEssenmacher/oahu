namespace OahuGtk {
    // GtkEditable offsets count Unicode characters. Only map the common
    // prefix and suffix where Pango allows a caret in both strings.
    private struct Characters {
        public unichar[] chars;
        public Pango.LogAttr[] attrs;

        public Characters (string text) {
            int count = text.char_count ();
            chars = new unichar[count];
            int offset = 0;
            for (int i = 0; i < count; ++i)
                text.get_next_char (ref offset, out chars[i]);
            attrs = new Pango.LogAttr[count + 1];
            Pango.get_log_attrs (text, -1, -1, Pango.Language.get_default (), attrs);
        }

        public int boundary (int at) {
            at = at.clamp (0, chars.length);
            while (at > 0 && attrs[at].is_cursor_position == 0) --at;
            return at;
        }
    }

    private int translate (int at, bool follow, int prefix, int old_end, int new_end) {
        if (at >= old_end && (follow || at > prefix)) return at + new_end - old_end;
        return at <= prefix ? at : new_end;
    }

    private void replace_text (Gtk.Text field, string value, int refused) {
        var next = Characters (value);
        if (refused >= 0) {
            field.text = value;
            field.set_position (next.boundary (refused));
            return;
        }

        var old = Characters (field.text);
        int n = old.chars.length;
        int m = next.chars.length;
        int prefix = 0;
        while (prefix < int.min (n, m) && old.chars[prefix] == next.chars[prefix]) ++prefix;
        while (prefix > 0 && (old.attrs[prefix].is_cursor_position == 0 || next.attrs[prefix].is_cursor_position == 0))
            --prefix;
        int suffix = 0;
        while (suffix < int.min (n, m) - prefix && old.chars[n - suffix - 1] == next.chars[m - suffix - 1])
            ++suffix;
        while (suffix > 0 && (old.attrs[n - suffix].is_cursor_position == 0 || next.attrs[m - suffix].is_cursor_position == 0))
            --suffix;

        int start, end;
        if (!field.get_selection_bounds (out start, out end)) start = end = field.get_position ();
        bool backwards = field.get_position () == start;
        start = old.boundary (start);
        end = old.boundary (end);
        end = translate (end, start == end, prefix, n - suffix, m - suffix);
        start = translate (start, true, prefix, n - suffix, m - suffix);
        field.text = value;
        field.select_region (backwards ? end : start, backwards ? start : end);
    }

    // Bind the committed buffer of one GtkEntry. The proposed handler sends
    // the edit synchronously. The model's notify (or a row rebind) calls
    // update. No update means refusal, even if no notification was emitted.
    public class TextBinding : Object {
        public signal void proposed (string key, string text);
        public string? key { get; private set; }
        public bool composing { get; private set; }

        private Gtk.Entry entry;
        private Gtk.Text field;
        private string value = "";
        private bool writing;
        private bool proposing;
        private bool superseded;
        private int before = -1;
        private uint pending;

        public TextBinding (Gtk.Entry entry) {
            this.entry = entry;
            field = (Gtk.Text) entry.get_delegate ();
            field.insert_text.connect (remember);
            field.delete_text.connect (remember);
            field.changed.connect (schedule);
            field.preedit_changed.connect (preedit);
            entry.activate.connect (flush);

            // A second key may already be queued when the first preedit ends.
            var keys = new Gtk.EventControllerKey ();
            keys.propagation_phase = Gtk.PropagationPhase.CAPTURE;
            keys.key_pressed.connect (before_key);
            entry.add_controller (keys);
        }

        public void update (string text, string identity = "") {
            if (key != identity) {
                cancel ();
                key = identity;
                value = text;
                writing = true;
                reset_input ();
                composing = superseded = false;
                bool undo = field.get_enable_undo ();
                field.set_enable_undo (false);
                field.text = text;
                field.set_position (-1);
                field.set_enable_undo (undo);
                writing = false;
            } else if (value != text) {
                value = text;
                if (proposing) return;
                if (composing || superseded) {
                    superseded = true;
                    return;
                }
                cancel ();
                display ();
            }
        }

        private void reset_input () {
            // GtkEntry may skip resetting if the composition started outside
            // its key handler. Clear the actual preedit even for equal text.
            entry.reset_im_context ();
            if (!composing) return;
            var controllers = field.observe_controllers ();
            for (uint i = 0; i < controllers.get_n_items (); ++i) {
                var keys = controllers.get_item (i) as Gtk.EventControllerKey;
                if (keys != null) keys.get_im_context ()?.reset ();
            }
        }

        private void remember () {
            if (writing || before >= 0) return;
            int start, end;
            before = field.get_selection_bounds (out start, out end) ? end : field.get_position ();
        }

        private void preedit (string text) {
            composing = text != "";
            if (!composing) schedule ();
        }

        private void schedule () {
            // GTK can delete a selection, end preedit, insert and move the
            // cursor in a single event. Read the result when it finishes.
            if (writing || composing || pending != 0) return;
            pending = Idle.add (() => {
                pending = 0;
                flush ();
                return Source.REMOVE;
            }, Priority.HIGH_IDLE);
        }

        private bool before_key () {
            flush ();
            return false;
        }

        private void cancel () {
            if (pending != 0) Source.remove (pending);
            pending = 0;
            before = -1;
        }

        public void flush () {
            if (writing || proposing || composing) return;
            int caret = before;
            cancel ();
            if (superseded) {
                superseded = false;
                display ();
            } else if (key != null && field.text != value) {
                string prior = value;
                string identity = key;
                proposing = true;
                proposed (identity, field.text);
                proposing = false;
                if (key == identity) display (value == prior ? caret : -1);
            }
        }

        private void display (int refused = -1) {
            if (field.text == value) return;
            writing = true;
            replace_text (field, value, refused);
            writing = false;
        }
    }
}
