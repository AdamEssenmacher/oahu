namespace Fixtures {
    public uint8[] hex (string text) {
        assert (text.length % 2 == 0);
        uint8[] data = new uint8[text.length / 2];
        for (int i = 0; i < data.length; i++)
            data[i] = (uint8) (text[2*i].xdigit_value () * 16 + text[2*i+1].xdigit_value ());
        return data;
    }

    public string show (uint8[] data) {
        var result = new StringBuilder ();
        foreach (uint8 b in data)
            result.append_printf ("%02x", b);
        return result.str;
    }

    public Json.Object load (string path) throws Error {
        string json;
        FileUtils.get_contents (path, out json);
        // Protect embedded NULs from the C string API in JSON-GLib.
        assert (!json.contains ("\\ue555") && !json.contains ("\ue555"));
        var parser = new Json.Parser ();
        parser.load_from_data (json.replace ("\\u0000", "\\ue555"));
        return parser.get_root ().get_object ();
    }
}
