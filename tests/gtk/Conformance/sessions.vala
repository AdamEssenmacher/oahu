using Fixtures;
using OahuTest;

class Recording {
    SessionViewModel screen = new SessionViewModel ();
    Json.Array steps;
    int cursor;
    int inside = -1;
    int faults;
    int changes;
    Queue<string> events = new Queue<string> ();
    int pings;

    unowned Json.Object peek () {
        assert (cursor < steps.get_length ());
        return steps.get_object_element (cursor);
    }

    unowned Json.Object take (string action) {
        unowned var step = peek ();
        assert (step.get_int_member ("step") == cursor);
        assert (step.get_string_member ("action") == action);
        int parent = step.has_member ("inside") && !step.get_null_member ("inside")
            ? (int) step.get_int_member ("inside") : -1;
        assert (parent == inside);
        cursor++;
        return step;
    }

    // Calls and replays nest. Consume only the messages inside the current call.
    void children (Json.Object parent) {
        int outer = inside;
        inside = (int) parent.get_int_member ("step");
        while (cursor < steps.get_length () && peek ().has_member ("inside")
               && !peek ().get_null_member ("inside") && peek ().get_int_member ("inside") == inside)
            deliver ();
        inside = outer;
    }

    void call () {
        int start = cursor;
        unowned var step = peek ();
        switch (step.get_int_member ("member")) {
        case 0: screen.edit_title (step.get_string_member ("value")); break;
        case 1: screen.reset (); break;
        case 2:
            if (step.get_null_member ("value"))
                screen.choose (null);
            else {
                assert (step.get_string_member ("value") == "Dark");
                screen.choose (Shade.DARK);
            }
            break;
        case 3:
            var query = step.get_object_member ("value");
            screen.load (new Query (query.get_string_member ("Text"), (int) query.get_int_member ("Limit")));
            break;
        case 4: screen.fail (); break;
        default: assert_not_reached ();
        }
        assert (cursor > start);
    }

    void check_rows (Json.Array expected) {
        assert (screen.entries.get_n_items () == expected.get_length ());
        for (uint i = 0; i < expected.get_length (); i++) {
            var row = (Entry) screen.entries.get_item (i);
            var value = expected.get_object_element (i);
            assert (row.key == value.get_string_member ("Key") && row.text == value.get_string_member ("Text")
                    && row.rank == value.get_int_member ("Rank"));
        }
    }

    void deliver () {
        var step = take ("message");
        int stream = (int) step.get_int_member ("stream");
        string bytes = step.get_string_member ("hex");
        int before = changes;
        if (stream == 2) events.push_tail (bytes);
        if (stream == 3) pings++;
        screen.deliver (stream, hex (bytes));
        assert (faults == (step.has_member ("refused") ? 1 : 0));
        if (stream == 4) {
            check_rows (step.get_array_member ("rows"));
            assert (changes - before == (step.has_member ("refused") ? 0 : 1));
        } else if (stream == 0 || stream == 1) {
            var w = new OahuGtk.Writer ();
            try {
                if (stream == 0) Reading.write_value (w, screen.level);
                else w.text (screen.title);
            } catch (OahuGtk.WireError e) { error ("%s", e.message); }
            assert (show (w.data) == bytes);
        }
    }

    void collect () {
        var step = take ("collect");
        if (step.get_int_member ("stream") == 2) {
            screen.notices.collect (notice => {
                var w = new OahuGtk.Writer ();
                try { Notice.write_value (w, notice); }
                catch (OahuGtk.WireError e) { error ("%s", e.message); }
                assert (!events.is_empty () && events.pop_head () == show (w.data));
                if (cursor < steps.get_length () && peek ().get_string_member ("action") == "call"
                    && !peek ().get_null_member ("inside")) {
                    int outer = inside;
                    inside = cursor - 1;
                    call ();
                    inside = outer;
                }
            });
        } else {
            assert (step.get_int_member ("stream") == 3);
            screen.pings.collect (value => { assert (value && pings > 0); pings--; });
        }
    }

    public void play (Json.Object recording) {
        assert (recording.get_int_member ("format") == 1);
        assert (recording.get_string_member ("contract") == SessionViewModel.CONTRACT_NAME);
        assert (uint64.parse (recording.get_string_member ("hash"), 16) == SessionViewModel.CONTRACT_HASH);
        steps = recording.get_array_member ("steps");
        var port = OahuGtk.Port ();
        port.context = this;
        port.subscribe = (ctx, stream) => {
            var self = (Recording) ctx;
            var step = self.take ("subscribe");
            assert (step.get_int_member ("stream") == stream);
            self.children (step);
        };
        port.unsubscribe = (ctx, stream) => {
            assert (((Recording) ctx).take ("unsubscribe").get_int_member ("stream") == stream);
        };
        port.run = (ctx, member, bytes) => {
            var self = (Recording) ctx;
            var step = self.take ("call");
            assert (member == step.get_int_member ("member") && show (bytes) == step.get_string_member ("hex"));
            self.children (step);
        };
        port.fault = (ctx, reason) => {
            assert (reason == "duplicate-key");
            ((Recording) ctx).faults++;
        };
        ulong signal_id = screen.entries.items_changed.connect ((position, removed, added) => {
            assert (position + added <= screen.entries.get_n_items ());
            check_rows (steps.get_object_element (cursor - 1).get_array_member ("rows"));
            changes++;
        });
        assert (screen.attach (port));
        bool closed = false;
        while (cursor < steps.get_length ()) {
            switch (peek ().get_string_member ("action")) {
            case "change": take ("change"); break;
            case "message": deliver (); break;
            case "collect": collect (); break;
            case "call": call (); break;
            case "close":
                inside = (int) take ("close").get_int_member ("step");
                screen.detach ();
                assert (cursor == steps.get_length ());
                closed = true;
                break;
            default: assert_not_reached ();
            }
        }
        screen.entries.disconnect (signal_id);
        assert (events.is_empty () && pings == 0 && (closed ? faults == 0 : faults == 1));
        stdout.printf ("PASS GTK %s, %d steps, %d list updates, %d faults\n",
                       recording.get_string_member ("session"), cursor, changes, faults);
    }
}

void batches () throws Error {
    var rows = new GLib.ListStore (typeof (Entry));
    int changes = 0;
    rows.items_changed.connect (() => changes++);
    OahuGtk.apply_batch (rows, new OahuGtk.Reader (hex ("01000001610000")), r => Entry.read_value (r));
    var original = rows.get_item (0);
    // Insert b, then fail. Include trailing bytes after an otherwise valid batch.
    foreach (string suffix in new string[] {
        "000001610000", "0102", "020002", "020200", "030001630000", "0302", "05", "0400", "0080"
    }) {
        try {
            OahuGtk.apply_batch (rows, new OahuGtk.Reader (hex ("02000101620000" + suffix)), r => Entry.read_value (r));
            error ("Invalid batch accepted: %s", suffix);
        } catch (OahuGtk.WireError e) {
            assert (rows.get_n_items () == 1 && rows.get_item (0) == original && changes == 1);
        }
    }
    OahuGtk.apply_batch (rows, new OahuGtk.Reader (hex ("02000101620000020100")), r => Entry.read_value (r));
    assert (changes == 2 && rows.get_n_items () == 2 && rows.get_item (1) == original);
    stdout.printf ("PASS GTK atomic batches and unchanged row identity on rejection\n");
}

void values () throws Error {
    var numbers = new GenericArray<int?> ();
    numbers.add (int.MIN);
    numbers.add (0);
    var texts = new GenericArray<string?> ();
    texts.add (null);
    texts.add ("nested");
    var grid = new GenericArray<GenericArray<int64?>> ();
    var line = new GenericArray<int64?> ();
    line.add (int64.MAX);
    grid.add (line);
    var source = new Everything (true, 7, int64.MIN, -0.0, "é", 1, -1, -719162,
        863999999999LL, 0xff00ffffU, new Bytes ({0, 255}), 0, null, new Bytes ({}),
        numbers, texts, grid, null, new OahuTest.Point (1.5, -3.25));
    var w = new OahuGtk.Writer ();
    Everything.write_value (w, source);
    var reader = new OahuGtk.Reader (w.data);
    var copy = Everything.read_value (reader);
    reader.finish ();
    assert (copy.maybe_count != null && copy.maybe_count == 0 && copy.maybe_text == null);
    assert (copy.maybe_content != null && copy.maybe_content.length == 0 && copy.maybe_numbers == null);
    assert (copy.numbers[0] == int.MIN && copy.numbers[1] == 0 && copy.grid[0][0] == int64.MAX);
    assert (copy.maybe_texts[0] == null && copy.maybe_texts[1] == "nested" && copy.corner.y == -3.25);
    var again = new OahuGtk.Writer ();
    Everything.write_value (again, copy);
    assert (show (w.data) == show (again.data));

    var branch = new OahuTest.Node ("leaf", new GenericArray<OahuTest.Node> (), null);
    for (int i = 1; i <= 64; ++i) {
        var children = new GenericArray<OahuTest.Node> ();
        children.add (branch);
        branch = new OahuTest.Node ("node", children, null);
        if (i == 63) {
            w = new OahuGtk.Writer ();
            OahuTest.Node.write_value (w, branch);
            reader = new OahuGtk.Reader (w.data);
            var root = OahuTest.Node.read_value (reader);
            reader.finish ();
            for (int n = 1; n < 64; n++) root = root.children[0];
            assert (root.name == "leaf");
        }
    }
    try {
        OahuTest.Node.write_value (new OahuGtk.Writer (), branch);
        error ("Generated codec wrote a value at depth 65");
    } catch (OahuGtk.WireError e) {
        assert (e.message == "too-deep");
    }
    var store = new GLib.ListStore (typeof (BoardRow));
    OahuGtk.apply_batch (store, new OahuGtk.Reader (hex ("0100000001610162")), r => BoardRow.read_value (r));
    assert (((BoardRowHeader) store.get_item (0)).title == "b");
    OahuGtk.apply_batch (store, new OahuGtk.Reader (hex ("0103000101610163")), r => BoardRow.read_value (r));
    assert (((BoardRowCard) store.get_item (0)).text == "c");
    stdout.printf ("PASS GTK nested lists, optional values, recursive records and union rows\n");
}

void guards () {
    var screen = new RenameViewModel ();
    var port = OahuGtk.Port ();
    port.context = screen;
    port.subscribe = (ctx, stream) => {};
    port.fault = (ctx, reason) => assert (reason == "Missing synchronous GTK replay");
    port.unsubscribe = (ctx, stream) => {};
    assert (!screen.attach (port));
    screen.detach ();

    screen = new RenameViewModel ();
    port.context = screen;
    port.subscribe = (ctx, stream) => ((RenameViewModel) ctx).deliver (stream, {0});
    port.fault = (ctx, reason) => assert (reason == "leftover-bytes");
    assert (screen.attach (port));
    int changes = 0;
    screen.notify["count"].connect (() => changes++);
    screen.deliver (2, {2, 0});
    screen.deliver (2, {4});
    assert (screen.count == 0 && changes == 0);
    screen.detach ();

    var events = new OahuGtk.Events<int?> ();
    for (int i = 0; i < 70; ++i) events.publish (i);
    int expected = 6;
    events.collect (n => {
        assert (n == expected++);
        if (n == 6) events.publish (70);
    });
    assert (expected == 71);
    events.clear ();
    stdout.printf ("PASS GTK replay, validation before notification and bounded event delivery\n");
}

int main (string[] args) {
    try {
        assert (args.length >= 3);
        for (int i = 1; i < args.length; i++)
            new Recording ().play (Fixtures.load (args[i]));
        batches ();
        values ();
        guards ();
        return 0;
    } catch (Error e) {
        error ("%s", e.message);
    }
}
