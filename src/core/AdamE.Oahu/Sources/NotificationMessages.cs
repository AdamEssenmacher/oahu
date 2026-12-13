namespace AdamE.Oahu;

// The messages of a state made from notifications, which name the factory the app called to make it.
internal sealed class NotificationMessages
{
    public static readonly NotificationMessages FromNotification = new("OahuState.FromNotification", ownListen: true);

    public static readonly NotificationMessages FromProperty = new("OahuState.FromProperty", ownListen: false);

    public static readonly NotificationMessages FromCanExecute = new("OahuState.FromCanExecute", ownListen: false);

    // A factory that takes the app's listen function names it in the messages about listening; the others listen to
    // an event, whose handler Oahu adds and removes.
    private NotificationMessages(string factory, bool ownListen)
    {
        var what = "state made with " + factory;
        NoLoop =
            $"A {what} was subscribed to on a thread that has no Oahu loop. It binds to the loop of the thread it is " +
            "first subscribed to on: subscribe on the UI thread.";
        SubscribedOffThread =
            $"A {what} was subscribed to off its loop's thread. It is subscribed to only on the thread of the loop it " +
            "is bound to: the UI thread.";
        DisposedOffThread =
            $"A subscription to a {what} was disposed off its loop's thread. A subscription is disposed only on the " +
            "thread of the loop its state is bound to: the UI thread.";
        SignalOffThread =
            $"A {what} was signalled off its loop's thread. A state changes only on the thread of the loop it is " +
            "bound to: the UI thread. Move the notification to the UI thread before it reaches the state.";
        Busy = ownListen
            ? $"A {what} was subscribed to while it was starting or stopping to listen. Its listen function, and the " +
              "disposable that function returns, must not subscribe to the state."
            : $"A {what} was subscribed to while it was adding or removing its event handler. Code that runs then, " +
              "such as the event's add and remove, must not subscribe to the state.";
        NullListener =
            $"The listen function of a {what} returned null. It must return the disposable that stops the " +
            "notifications.";
        Abandoned = $"An exception interrupted a {what} while it stopped listening. Observers can miss its changes.";
    }

    public string NoLoop { get; }

    public string SubscribedOffThread { get; }

    public string DisposedOffThread { get; }

    public string SignalOffThread { get; }

    public string Busy { get; }

    public string NullListener { get; }

    public string Abandoned { get; }
}
