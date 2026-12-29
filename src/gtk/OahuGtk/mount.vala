namespace OahuGtk {
    // Only accessed on the GTK thread. Keep ids exact even beyond 53 bits.
    private HashTable<int64?, Model>? mounts;
    private int64 last_id;

    public int64 register_mount (Model model) {
        if (mounts == null) {
            mounts = new HashTable<int64?, Model> (int64_hash, int64_equal);
            last_id = ((int64) Random.int_range (1 << 21, 1 << 30) << 32) | Random.next_int ();
        }
        if (last_id == int64.MAX) return 0;
        int64 id = ++last_id;
        mounts[id] = model;
        return id;
    }

    public void unregister_mount (int64 id) {
        // Never notify widgets or tear down the sender on its own call stack.
        mounts.remove (id);
    }

    public class Mount : Object {
        public Model? model { get; private set; }

        public static Model? resolve (int64 id) {
            return id > 0 && mounts != null ? mounts[id] : null;
        }

        // An existing placement can outlive registration until the model detaches.
        public Mount (int64 id) {
            model = resolve (id);
            if (model != null) model.detached.connect (clear);
        }

        private void clear () {
            model = null;
        }
    }
}
