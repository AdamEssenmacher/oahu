using OahuGtk;
using Fixtures;

// Interpret the portable fixture schema. Only the test knows about JSON.
class Vectors {
    HashTable<string, Json.Object> types = new HashTable<string, Json.Object> (str_hash, str_equal);
    const string[] operations = { "insert", "remove", "move", "replace", "clear" };
    const string[] channels = { "red", "green", "blue", "alpha" };

    void fields (Reader r, Json.Builder b, Json.Array members) throws WireError {
        b.begin_object ();
        foreach (unowned Json.Node field in members.get_elements ()) {
            unowned var f = field.get_object ();
            b.set_member_name (f.get_string_member ("name"));
            read (r, b, f.get_string_member ("type"));
        }
        b.end_object ();
    }

    void read (Reader r, Json.Builder b, string type) throws WireError {
        switch (type) {
        case "unit": b.add_null_value (); return;
        case "varuint": b.add_string_value (r.varuint ().to_string ()); return;
        case "count": b.add_int_value (r.count ()); return;
        case "int": b.add_int_value (r.integer ()); return;
        case "bool": b.add_boolean_value (r.flag ()); return;
        case "duration": case "long": b.add_string_value (r.wide ().to_string ()); return;
        case "instant": b.add_string_value (r.instant ().to_string ()); return;
        case "day": b.add_int_value (r.day ()); return;
        case "time": b.add_string_value (r.time ().to_string ()); return;
        case "color":
            uint32 rgba = r.color ();
            b.begin_object ();
            foreach (string name in channels) {
                b.set_member_name (name).add_int_value (rgba >> 24);
                rgba <<= 8;
            }
            b.end_object ();
            return;
        case "bytes": b.add_string_value (show (r.bytes ().get_data ())); return;
        case "double":
            uint64 raw = Codec.bits (r.real ()).to_big_endian ();
            b.add_string_value (show (((uint8[]) (&raw))[0:8]));
            return;
        case "string": b.add_string_value (r.text ()); return;
        }
        if (type.has_suffix ("?")) {
            if (r.flag (true))
                read (r, b, type[0:-1]);
            else
                b.add_null_value ();
            return;
        }
        bool batch = type.has_prefix ("batch<");
        if (batch || type.has_prefix ("list<")) {
            int n = r.items (batch);
            string item = type[batch ? 6 : 5:-1];
            b.begin_array ();
            for (int i = 0; i < n; i++) {
                if (!batch) {
                    read (r, b, item);
                    continue;
                }
                int tag = r.index (5, true);
                b.begin_object ().set_member_name (operations[tag]).begin_object ();
                if (tag == 2) {
                    b.set_member_name ("from").add_int_value (r.count ());
                    b.set_member_name ("to").add_int_value (r.count ());
                } else if (tag != 4) {
                    b.set_member_name ("index").add_int_value (r.count ());
                    if (tag == 0 || tag == 3) {
                        b.set_member_name ("item");
                        read (r, b, item);
                    }
                }
                b.end_object ().end_object ();
            }
            b.end_array ();
            return;
        }
        var schema = types[type];
        if (schema.has_member ("enum")) {
            var names = schema.get_array_member ("enum");
            b.add_string_value (names.get_string_element (r.index ((int) names.get_length ())));
            return;
        }
        r.enter ();
        if (schema.has_member ("record"))
            fields (r, b, schema.get_array_member ("record"));
        else {
            var cases = schema.get_array_member ("union");
            var selected = cases.get_object_element (r.index ((int) cases.get_length ()));
            b.begin_object ().set_member_name (selected.get_string_member ("name"));
            fields (r, b, selected.get_array_member ("fields"));
            b.end_object ();
        }
        r.leave ();
    }

    void write_fields (Writer w, Json.Array members, Json.Object value, bool row) throws WireError {
        foreach (unowned Json.Node field in members.get_elements ()) {
            var f = field.get_object ();
            string name = f.get_string_member ("name");
            write (w, f.get_string_member ("type"), value.get_member (name), row && name == "Key");
        }
    }

    // JSON represents ill-formed UTF-16 as code units. Convert them before
    // crossing the Vala string boundary, keeping invalid keys invalid.
    void write_text (Writer w, Json.Node value, bool key) throws WireError {
        if (value.get_node_type () == Json.NodeType.ARRAY) {
            var units = value.get_array ();
            var result = new StringBuilder ();
            for (uint i = 0; i < units.get_length (); i++) {
                int c = (int) units.get_int_element (i);
                if (c >= 0xd800 && c <= 0xdfff) {
                    int next = i + 1 < units.get_length () ? (int) units.get_int_element (i + 1) : -1;
                    if (c < 0xdc00 && next >= 0xdc00 && next <= 0xdfff) {
                        c = 0x10000 + (c - 0xd800) * 1024 + next - 0xdc00;
                        i++;
                    } else if (!key)
                        c = 0xfffd;
                }
                // A surrogate left in a key produces ill-formed UTF-8 for the
                // writer to reject instead of a valid replacement character.
                result.append_unichar ((unichar) c);
            }
            w.utf8 (result.str.data, key);
        } else {
            if (!value.get_string ().contains ("\ue555")) {
                w.utf8 (value.get_string ().data, key);
                return;
            }
            var data = new ByteArray ();
            foreach (string part in value.get_string ().split ("\ue555")) {
                data.append (part.data);
                data.append ({0});
            }
            w.utf8 (data.data[0:data.len - 1], key);
        }
    }

    void write (Writer w, string type, Json.Node v, bool key = false) throws WireError {
        switch (type) {
        case "unit": return;
        case "varuint": w.varuint (uint64.parse (v.get_string ())); return;
        case "count": w.count ((int) v.get_int ()); return;
        case "bool": w.flag (v.get_boolean ()); return;
        case "int": w.integer ((int) v.get_int ()); return;
        case "duration": case "long": w.wide (int64.parse (v.get_string ())); return;
        case "instant": w.instant (int64.parse (v.get_string ())); return;
        case "day": w.day ((int) v.get_int ()); return;
        case "time": w.time (int64.parse (v.get_string ())); return;
        case "double": w.real (Codec.from_bits (uint64.parse (v.get_string (), 16))); return;
        case "bytes": w.bytes (new Bytes (hex (v.get_string ()))); return;
        case "string": write_text (w, v, key); return;
        case "color":
            uint32 rgba = 0;
            foreach (string name in channels)
                rgba = (rgba << 8) | (uint32) v.get_object ().get_int_member (name);
            w.color (rgba);
            return;
        }
        if (type.has_suffix ("?")) {
            w.flag (!v.is_null ());
            if (!v.is_null ())
                write (w, type[0:-1], v);
            return;
        }
        bool batch = type.has_prefix ("batch<");
        if (batch || type.has_prefix ("list<")) {
            string item = type[batch ? 6 : 5:-1];
            w.items ((int) v.get_array ().get_length (), batch);
            foreach (unowned Json.Node child in v.get_array ().get_elements ()) {
                if (!batch) {
                    write (w, item, child);
                    continue;
                }
                string tag = child.get_object ().get_members ().data;
                var op = child.get_object ().get_object_member (tag);
                int index = 0;
                while (operations[index] != tag) index++;
                w.index (index, 5);
                if (tag == "move") {
                    w.count ((int) op.get_int_member ("from"));
                    w.count ((int) op.get_int_member ("to"));
                } else if (tag != "clear") {
                    w.count ((int) op.get_int_member ("index"));
                    if (op.has_member ("item"))
                        write (w, item, op.get_member ("item"), true);
                }
            }
            return;
        }
        var schema = types[type];
        if (schema.has_member ("enum")) {
            var names = schema.get_array_member ("enum");
            int index = 0;
            while (names.get_string_element (index) != v.get_string ()) index++;
            w.index (index, (int) names.get_length ());
            return;
        }
        w.enter ();
        if (schema.has_member ("record"))
            write_fields (w, schema.get_array_member ("record"), v.get_object (), key);
        else {
            var cases = schema.get_array_member ("union");
            string name = v.get_object ().get_members ().data;
            int index = 0;
            while (cases.get_object_element (index).get_string_member ("name") != name) index++;
            w.index (index, (int) cases.get_length ());
            write_fields (w, cases.get_object_element (index).get_array_member ("fields"),
                          v.get_object ().get_object_member (name), key);
        }
        w.leave ();
    }

    void check (Json.Object test) {
        string type = test.get_string_member ("type");
        string kind = test.get_string_member ("kind");
        string name = test.get_string_member ("name");
        if (kind != "reject" && (kind != "decode-only" || test.has_member ("writes"))) {
            var w = new Writer ();
            try {
                write (w, type, test.get_member ("value"));
                if (kind == "refuse" || show (w.data) != test.get_string_member (test.has_member ("writes") ? "writes" : "hex"))
                    error ("%s: unexpected encoding %s", name, show (w.data));
            } catch (WireError e) {
                if (kind != "refuse" || test.get_string_member ("reason") != e.message)
                    error ("%s: unexpected refusal %s", name, e.message);
            }
        }
        if (kind == "refuse") return;
        var r = new Reader (hex (test.get_string_member ("hex")));
        var b = new Json.Builder ();
        // The builder requires an object or array at the root.
        b.begin_array ();
        try {
            read (r, b, type);
            r.finish ();
            b.end_array ();
            var actual = b.get_root ().get_array ().get_element (0);
            if (kind == "reject")
                error ("%s: accepted invalid bytes", name);
            var expected = test.get_member (kind == "encode-only" ? "reads" : "value");
            if (type == "string" && !expected.is_null ()) {
                if (expected.get_string ().replace ("\ue555", "\ufffd") != actual.get_string ())
                    error ("%s: unexpected decoded string", name);
            } else if (!actual.equal (expected))
                error ("%s: unexpected decoding %s", name, Json.to_string (actual, false));
        } catch (WireError e) {
            if (kind != "reject" || test.get_string_member ("reason") != e.message)
                error ("%s: unexpected rejection %s", name, e.message);
        }
    }

    public void run (Json.Object root) {
        foreach (unowned Json.Node node in root.get_array_member ("types").get_elements ())
            types[node.get_object ().get_string_member ("name")] = node.get_object ();
        var vectors = root.get_array_member ("vectors");
        foreach (unowned Json.Node node in vectors.get_elements ())
            check (node.get_object ());
        stdout.printf ("PASS %u GTK wire vectors\n", vectors.get_length ());
    }
}

int main (string[] args) {
    try {
        new Vectors ().run (Fixtures.load (args[1]));
        return 0;
    } catch (Error e) {
        error ("%s", e.message);
    }
}
