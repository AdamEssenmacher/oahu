int main (string[] args) {
    var parser = new Json.Parser ();
    try {
        parser.load_from_file (args[1]);
    } catch (Error error) {
        stderr.printf ("%s\n", error.message);
        return 1;
    }
    var vectors = parser.get_root ().get_object ().get_array_member ("vectors");
    uint checked = 0;
    for (uint i = 0; i < vectors.get_length (); i++) {
        var test = vectors.get_object_element (i);
        if (test.get_string_member ("type") != "int")
            continue;
        string hex = test.get_string_member ("hex");
        uint8[] bytes = new uint8[hex.length / 2];
        for (int j = 0; j < bytes.length; j++)
            bytes[j] = (uint8) (hex[2 * j].xdigit_value () * 16 + hex[2 * j + 1].xdigit_value ());
        int result = 0;
        bool ok = false;
        try {
            var reader = new OahuGtk.Reader (bytes);
            result = reader.integer ();
            reader.finish ();
            ok = true;
        } catch (OahuGtk.WireError e) {
            if (e.message != test.get_string_member ("reason"))
                error ("Unexpected integer rejection %s", e.message);
        }
        if (ok != (test.get_string_member ("kind") != "reject") ||
            (ok && result != test.get_int_member ("value")))
            error ("Failed integer vector %s", test.get_string_member ("name"));
        checked++;
    }
    assert (checked > 0);
    stdout.printf ("PASS %u GTK integer vectors\n", checked);
    return 0;
}
