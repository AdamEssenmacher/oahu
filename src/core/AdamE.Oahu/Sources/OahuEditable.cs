using System.ComponentModel;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>Editables over values another system holds.</summary>
public static class OahuEditable
{
    /// <summary>
    /// An editable over a property of an object that raises <see cref="INotifyPropertyChanged.PropertyChanged"/>:
    /// <paramref name="read"/> gives the property's value, and an edit sets it with <paramref name="write"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The value.</b> As a state, it is the one <see cref="OahuState.FromProperty{T}"/> makes, and every rule of
    /// that state holds for it: <see cref="IOahuState{T}.Current"/> is what <paramref name="read"/> returns, each
    /// <see cref="INotifyPropertyChanged.PropertyChanged"/> for the property, or with a null or empty name, is a
    /// signal, and it listens only while it is observed or watched.
    /// </para>
    /// <para>
    /// <b>An edit.</b> <see cref="IOahuEditable{T}.Edit"/> binds the editable to the calling thread's loop, as its
    /// first subscribe does, and checks the thread, as an edit of an <see cref="EditableSource{T}"/> does. It then
    /// calls <paramref name="write"/> with the proposal, and signals the editable itself: the property's value is read
    /// back at its delivery. So the editable settles on what the property holds once the setter returns, whether the
    /// setter raised the event or not: the proposal, another value, such as trimmed text, or the value it held, if the
    /// setter refused the proposal. A setter that raises the event as well is delivered once. When the value read back
    /// is equal to the one an observer last received, nothing is delivered to it. A setter that throws is signalled
    /// for all the same, and what it threw goes to the code that edited at once; the delivery reads the property when
    /// the loop next drains, so it delivers what the setter changed before it threw. From a screen, the exporter
    /// reports the failure before the outer native call drains, and the screen then receives that value.
    /// </para>
    /// <para>
    /// <b>A setter that applies the value later</b> is not reliably caught, the settlement check of
    /// <c>AdamE.Oahu.VerifyEditSettlement</c> included: the editable reads back the value the property holds at its
    /// delivery. The check faults only if, once every delivery round of the turn has finished, the last value sent
    /// still differs from the property. A value that lands later in the same turn, as from an observer the setter set
    /// off, faults when it is assigned without the event, as nothing then sends it; assigned with the event, it is
    /// delivered in another round of that turn, and the check passes. If it lands in a later turn,
    /// after an <see langword="await"/>, a timer or a posted callback, the check compares the value sent with the
    /// property as it still is, and passes: the screen is sent the old value. If the setter raises the event as it
    /// applies the value, the screen then shows the new one as a later change; if it does not, the screen shows the
    /// old value until the next signal.
    /// </para>
    /// <para>
    /// <b>In a graph and on a screen.</b> A contract property typed <see cref="IOahuEditable{T}"/> may return it. The
    /// exporter checks its loop, as it does for an <see cref="EditableSource{T}"/>, and an edit from a screen of
    /// another loop is a fault, which names the factory, raised before <paramref name="write"/> runs.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of the value: a type a contract value may have, except <see cref="OahuUnit"/>.</typeparam>
    /// <param name="owner">The object that raises the event.</param>
    /// <param name="propertyName">The name of the property, as the event gives it.</param>
    /// <param name="read">Gives the property's value now.</param>
    /// <param name="write">Sets the property: it may set the proposal, another value, or nothing.</param>
    /// <returns>The editable.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is empty.</exception>
    public static IOahuEditable<T> FromProperty<T>(
        INotifyPropertyChanged owner, string propertyName, Func<T> read, Action<T> write)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        return new PropertyEditable<T>(
            read, (signal, _) => new OahuState.PropertyListener(owner, propertyName, signal), write);
    }

    // A state over a property, made from its notifications, that an edit sets through the property's setter.
    private sealed class PropertyEditable<T>(
        Func<T> read, Func<Action, Action<Exception>, IDisposable> listen, Action<T> write)
        : NotificationState<T>(read, listen, NotificationMessages.EditableFromProperty), IOahuEditable<T>, IOahuBuiltInEditable
    {
        private const string NoLoopMessage =
            "An editable made with OahuEditable.FromProperty was edited on a thread that has no Oahu loop. An edit " +
            "binds it to the loop of the thread it is made on: edit on the UI thread.";

        private const string EditedOffThreadMessage =
            "An editable made with OahuEditable.FromProperty was edited off its loop's thread. It is edited only on " +
            "the thread of the loop it is bound to: the UI thread.";

        public string Kind => "an editable made with OahuEditable.FromProperty";

        public void Edit(T value)
        {
            BindForEdit().CheckThread(EditedOffThreadMessage);
            try
            {
                write(value);
            }
            finally
            {
                // What the setter left, whether it raised the event or threw, is read back at the delivery.
                SignalItself();
            }
        }

        public OahuLoop BindForEdit() => Bind(NoLoopMessage);
    }
}
