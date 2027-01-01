// C ABI shared with GtkScreen. Delegates have no hidden closure parameters.
namespace OahuGtk {
    [CCode (has_target = false)]
    public delegate Model CreateModel ();
    [CCode (has_target = false)]
    public delegate bool ShowModel (Model model);

    public struct Provider {
        public uint32 version;
        public uint64 hash;
        public CreateModel create;
        public ShowModel show;
    }

    [CCode (has_target = false)]
    public delegate void Command (void* context, int number);
    [CCode (has_target = false)]
    public delegate void Run (void* context, int member, uint8[] bytes);
    [CCode (has_target = false)]
    public delegate bool RunAwaited (void* context, int member, int64 call, uint8[] bytes);
    [CCode (has_target = false)]
    public delegate void Cancel (void* context, int64 call);
    [CCode (has_target = false)]
    public delegate void Fault (void* context, string message);
    [CCode (has_target = false)]
    public delegate void Close (void* context);

    public struct Port {
        public void* context;
        public Command subscribe;
        public Command unsubscribe;
        public Run run;
        public RunAwaited run_awaited;
        public Cancel cancel;
        public Fault fault;
        public Close close;
    }

    // GLib cannot register a nullable primitive as a GObject property.
    public class Box<T> : Object {
        public T value;
        public Box (owned T value) { this.value = (owned) value; }
    }

    public delegate void Handler<T> (T value);

    // Retain the last 64 events until the screen installs its collector.
    public class Events<T> : Object {
        private Queue<T> queue = new Queue<T> ();
        private Handler<T>? handler;
        private bool draining;

        public void collect (owned Handler<T> callback) {
            handler = (owned) callback;
            drain ();
        }

        public void publish (owned T item) {
            if (handler == null && queue.length == 64)
                queue.pop_head ();
            queue.push_tail ((owned) item);
            drain ();
        }

        private void drain () {
            if (draining) return;
            draining = true;
            while (handler != null && !queue.is_empty ())
                handler (queue.pop_head ());
            draining = false;
        }

        public void clear () {
            handler = null;
            queue.clear ();
        }
    }

    public abstract class Model : Object {
        private Port port;
        private int streams;
        private int replay = -1;
        private bool failed;
        private int64 next_call;
        private HashTable<int64?, bool> pending = new HashTable<int64?, bool> (int64_hash, int64_equal);

        public signal void detached ();
        public signal void call_completed (int64 call);

        public bool attach (Port callbacks) {
            port = callbacks;
            subscribe ();
            return !failed;
        }

        protected abstract void subscribe ();
        protected abstract void receive (int stream, Reader reader) throws WireError;
        protected virtual void disconnect_events () {}

        public void deliver (int stream, uint8[] message) {
            if (failed || port.context == null) return;
            if (stream < 0 || stream >= streams) {
                fault ("Unknown GTK stream");
                return;
            }
            if (stream == replay) replay = -1;
            try {
                receive (stream, new Reader (message));
            } catch (WireError error) {
                fault (error.message);
            }
        }

        protected void observe (int stream, bool state = true) {
            if (failed) return;
            assert (stream == streams);
            streams++;
            if (state) replay = stream;
            port.subscribe (port.context, stream);
            if (replay != -1) fault ("Missing synchronous GTK replay");
        }

        protected void fault (string reason) {
            if (!failed && port.context != null) {
                failed = true;
                port.fault (port.context, reason);
            }
        }

        protected void send (int member, uint8[] bytes = {}) {
            if (!failed && port.context != null)
                port.run (port.context, member, bytes);
        }

        // Zero means the call ended synchronously. The exporter owns cancellation on close.
        protected int64 send_awaited (int member, uint8[] bytes = {}) {
            if (failed || port.context == null) return 0;
            if (next_call == int64.MAX) {
                fault ("GTK call IDs exhausted");
                return 0;
            }
            int64 call = ++next_call;
            if (port.run_awaited (port.context, member, call, bytes) || failed || port.context == null)
                return 0;
            pending[call] = false;
            return call;
        }

        public void cancel_call (int64 call) {
            if (!failed && pending.contains (call) && !pending[call]) {
                pending[call] = true;
                port.cancel (port.context, call);
            }
        }

        public void complete (int64 call) {
            if (!failed && pending.remove (call))
                call_completed (call);
        }

        public void request_close () {
            if (port.context != null)
                port.close (port.context);
        }

        public void detach () {
            if (port.context == null) return;
            Port saved = port;
            port = Port ();
            pending.remove_all ();
            disconnect_events ();
            for (int stream = 0; stream < streams; stream++)
                saved.unsubscribe (saved.context, stream);
            detached ();
        }
    }

    // Consume the reference transferred to the managed owner by CreateModel.
    public void release (owned Model model) {
        model.detach ();
    }
}
