namespace OahuGtk {
    // Compiled only into native preview executables. Each model owns its entry,
    // so the port is valid even if the caller drops the temporary catalog.
    public abstract class Preview : Object {
        public string id { get; private set; }
        public string title { get; private set; }
        private HashTable<int, Bytes> messages = new HashTable<int, Bytes> (direct_hash, direct_equal);
        private HashTable<int, int> edits = new HashTable<int, int> (direct_hash, direct_equal);

        protected Preview (string id, string title) {
            this.id = id;
            this.title = title;
        }

        protected void replay (int stream, string[] parts) {
            messages[stream] = new Bytes.take (Base64.decode (string.joinv ("", parts)));
        }

        protected void edit (int member, int stream) {
            edits[member] = stream;
        }

        protected void connect_model (Model model) throws WireError {
            model.set_data<Preview> ("oahu-preview", this);
            var port = Port ();
            port.context = model;
            port.subscribe = (ctx, stream) => {
                unowned var instance = (Model) ctx;
                unowned var entry = instance.get_data<Preview> ("oahu-preview");
                if (entry.messages.contains (stream))
                    instance.deliver (stream, entry.messages[stream].get_data ());
            };
            port.unsubscribe = (ctx, stream) => {};
            port.run = (ctx, member, bytes) => {
                unowned var instance = (Model) ctx;
                unowned var entry = instance.get_data<Preview> ("oahu-preview");
                if (entry.edits.contains (member))
                    instance.deliver (entry.edits[member], bytes);
            };
            port.run_awaited = (ctx, member, call, bytes) => true;
            port.cancel = (ctx, call) => {};
            port.close = ctx => ((Model) ctx).detach ();
            port.fault = (ctx, reason) => ((Model) ctx).set_data<string> ("oahu-preview-error", reason);
            if (!model.attach (port)) {
                model.detach ();
                throw new WireError.INVALID ("Cannot load %s: %s", id, model.get_data<string> ("oahu-preview-error"));
            }
        }
    }
}
