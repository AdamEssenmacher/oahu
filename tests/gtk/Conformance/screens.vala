namespace OahuTest {
    private OahuGtk.Model create () { return new SessionViewModel (); }

    // No display is needed. Use the production GTK host, GLib loop and C# exporter.
    private bool show (OahuGtk.Model model) {
        var screen = (SessionViewModel) model;
        Idle.add (() => {
            assert (screen.entries.get_n_items () == 1);
            assert (((Entry) screen.entries.get_item (0)).key == "a");
            var level = screen.level;
            assert (level.total == int64.MAX && level.took == int64.MIN);
            assert (level.tags.length == 1 && level.tags[0] == "tag");
            assert (level.tint == 0x01020304 && level.content.length == 0);

            string text = level.total.to_string ();
            screen.edit_title ("  " + text + "  ");
            assert (screen.title == text);
            screen.choose (null);
            screen.choose (Shade.DARK);

            int notices = 0;
            int pings = 0;
            screen.notices.collect (item => {
                assert (item is NoticeSaved && ((NoticeSaved) item).name == text);
                notices++;
            });
            screen.pings.collect (ping => { assert (ping); pings++; });
            screen.fail ();
            screen.reset ();
            assert (notices == 1 && pings == 1);

            assert (screen.load_awaited (new Query (text, 1)) == 0);
            int64 active = screen.load_awaited (new Query (text, 2));
            assert (active > 0);
            int64 cancelled = 0;
            ulong handler = 0;
            handler = screen.call_completed.connect (call => {
                if (call == active) {
                    cancelled = screen.load_awaited (new Query (text, 3));
                    assert (cancelled > active);
                    screen.cancel_call (cancelled);
                    screen.cancel_call (cancelled);
                } else {
                    assert (call == cancelled);
                    screen.disconnect (handler);
                    assert (screen.load_awaited (new Query (text, 4)) > cancelled);
                    screen.request_close ();
                }
            });
            return Source.REMOVE;
        });
        return true;
    }

    [CCode (cname = "oahu_gtk_lookup")]
    public bool lookup (string name, out OahuGtk.Provider provider) {
        provider = OahuGtk.Provider ();
        if (name != SessionViewModel.CONTRACT_NAME)
            return false;
        provider.version = 2;
        provider.hash = SessionViewModel.CONTRACT_HASH;
        provider.create = create;
        provider.show = show;
        return true;
    }
}
