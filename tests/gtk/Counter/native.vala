namespace OahuCounter {
    // Native comparison. No .NET host, generated model or Oahu runtime.
    public class CounterViewModel : GLib.Object {
        public int count { get; private set; default = 41; }
        public void increment () { count++; }
        public void reset () { count = 41; }
    }

    public int main (string[] args) {
        bool check = "--check" in args;
        var app = new Adw.Application ("org.oahu.Counter.Native", ApplicationFlags.NON_UNIQUE);
        app.activate.connect (() => {
            var window = new CounterWindow (app, new CounterViewModel ());
            window.present ();
            if (check)
                exercise (app, false);
        });
        int result = app.run ({args[0]});
        return check && !passed ? 1 : result;
    }
}
