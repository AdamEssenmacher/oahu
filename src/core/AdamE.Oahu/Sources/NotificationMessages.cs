namespace AdamE.Oahu;

// The messages of a state made from notifications, which name the factory the app called to make it.
internal sealed class NotificationMessages
{
    public static readonly NotificationMessages FromNotification = new("OahuState.FromNotification", ownListen: true);

    public static readonly NotificationMessages FromProperty = new("OahuState.FromProperty", ownListen: false);

    public static readonly NotificationMessages FromCanExecute = new("OahuState.FromCanExecute", ownListen: false);

    public static readonly NotificationMessages EditableFromProperty =
        new("OahuEditable.FromProperty", ownListen: false, what: "editable");

    // A factory that takes the app's listen function names it in the messages about listening; the others listen to
    // an event, whose handler Oahu adds and removes.
    private NotificationMessages(string factory, bool ownListen, string what = "state")
    {
        // With its article: "a state made with ...", "an editable made with ...".
        var named = (what == "editable" ? "an " : "a ") + what + " made with " + factory;
        var capitalised = char.ToUpperInvariant(named[0]) + named[1..];
        NoLoop =
            $"{capitalised} was subscribed to on a thread that has no Oahu loop. It binds to the loop of the thread it is " +
            "first subscribed to on: subscribe on the UI thread.";
        SubscribedOffThread =
            $"{capitalised} was subscribed to off its loop's thread. It is subscribed to only on the thread of the loop it " +
            "is bound to: the UI thread.";
        DisposedOffThread =
            $"A subscription to {named} was disposed off its loop's thread. A subscription is disposed only on the " +
            "thread of the loop its state is bound to: the UI thread.";
        SignalOffThread =
            $"{capitalised} was signalled off its loop's thread. A state changes only on the thread of the loop it is " +
            "bound to: the UI thread. Move the notification to the UI thread before it reaches the state.";
        Busy = ownListen
            ? $"{capitalised} was subscribed to while it was starting or stopping to listen. Its listen function, and the " +
              "disposable that function returns, must not subscribe to the state."
            : $"{capitalised} was subscribed to while it was adding or removing its event handler. Code that runs then, " +
              "such as the event's add and remove, must not subscribe to the state.";
        NullListener =
            $"The listen function of {named} returned null. It must return the disposable that stops the " +
            "notifications.";
        Abandoned = $"An exception interrupted {named} while it stopped listening. Observers can miss its changes.";
    }

    public string NoLoop { get; }

    public string SubscribedOffThread { get; }

    public string DisposedOffThread { get; }

    public string SignalOffThread { get; }

    public string Busy { get; }

    public string NullListener { get; }

    public string Abandoned { get; }
}
