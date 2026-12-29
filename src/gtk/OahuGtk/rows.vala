namespace OahuGtk {
    public abstract class Row : Object {
        public string key { get; protected set; }
    }

    public delegate Row ReadRow (Reader reader) throws WireError;

    // gio-2.0.vapi declares Object[] for a gpointer* argument. Match the C
    // signature and borrow the staged GPtrArray until splice takes references.
    [CCode (cname = "g_list_store_splice", cheader_filename = "gio/gio.h")]
    private extern void splice (ListStore store, uint position, uint removed, void** additions, uint count);

    // The view sees one stable GListModel. Validate operations against a private
    // snapshot, preserving references to unaffected rows, then commit once.
    public void apply_batch (ListStore store, Reader reader, ReadRow read_row) throws WireError {
        int count = reader.items (true);
        var next = new GenericArray<Row> ();
        var keys = new HashTable<string, bool> (str_hash, str_equal);
        uint old_count = store.get_n_items ();
        for (uint at = 0; at < old_count; at++) {
            var row = (Row) store.get_item (at);
            next.add (row);
            keys[row.key] = true;
        }
        for (int i = 0; i < count; i++) {
            int tag = reader.index (5, true);
            if (tag == 4) {
                next = new GenericArray<Row> ();
                keys.remove_all ();
                continue;
            }
            int at = reader.count ();
            if (at > next.length || (at == next.length && tag != 0))
                throw new WireError.INVALID ("row-index");
            switch (tag) {
            case 0:
                var row = read_row (reader);
                if (keys.contains (row.key))
                    throw new WireError.INVALID ("duplicate-key");
                keys[row.key] = true;
                next.insert (at, row);
                break;
            case 1:
                keys.remove (next[at].key);
                next.remove_index (at);
                break;
            case 2:
                int to = reader.count ();
                if (to >= next.length)
                    throw new WireError.INVALID ("move-index");
                Row moved = next[at];
                next.remove_index (at);
                next.insert (to, moved);
                break;
            case 3:
                var replacement = read_row (reader);
                if (replacement.key != next[at].key)
                    throw new WireError.INVALID ("changed-key");
                next.remove_index (at);
                next.insert (at, replacement);
                break;
            }
        }
        reader.finish ();

        // Keep the unchanged prefix and suffix mounted, including during a move.
        uint start = 0;
        uint end = next.length;
        while (start < old_count && start < end && store.get_item (start) == next[start])
            start++;
        while (old_count > start && end > start && store.get_item (old_count - 1) == next[end - 1]) {
            old_count--;
            end--;
        }
        void** additions = end > start ? (void**) &next.data[start] : null;
        splice (store, start, old_count - start, additions, end - start);
    }
}
