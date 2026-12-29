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
    public delegate void Close (void* context);

    public struct Port {
        public void* context;
        public Command subscribe;
        public Command run;
        public Close close;
    }

    public abstract class Model : GLib.Object {
        private Port port;
        public signal void detached ();

        // Copy the callbacks before subscribing. Each subscription replays synchronously.
        public void attach (Port callbacks) {
            port = callbacks;
            subscribe ();
        }

        protected abstract void subscribe ();
        protected abstract bool receive (int stream, uint8[] message);

        public bool deliver (int stream, uint8[] message) {
            return port.context != null && receive (stream, message);
        }

        protected void observe (int stream) {
            port.subscribe (port.context, stream);
        }

        protected void send (int member) {
            if (port.context != null)
                port.run (port.context, member);
        }

        public void request_close () {
            if (port.context != null)
                port.close (port.context);
        }

        internal void detach () {
            port = Port ();
            detached ();
        }
    }

    // Consume the reference transferred to the managed owner by CreateModel.
    public void release (owned Model model) {
        model.detach ();
    }
}
