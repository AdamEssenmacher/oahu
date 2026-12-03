using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>What the sources do alike with their loop: binding to it, and delivering to an observer.</summary>
internal static class SourceLoop
{
    // Under the source's binding lock, gate, which the source takes only while it is unbound: returns the loop the
    // source is bound to, binding it to the calling thread's loop if it is not bound yet, or null when it is unbound
    // and this thread has no loop. The first binding wins, so a source never binds to a second loop; a loser's thread
    // check then fails.
    internal static OahuLoop? Bind(object gate, ref OahuLoop? loop)
    {
        // Looking up the current loop can release input subscriptions from a loop that ended.
        var candidate = OahuLoop.ForCurrentThread;
        lock (gate)
        {
            if (loop is not null)
                return loop;

            if (candidate is not null)
                Volatile.Write(ref loop, candidate);
            return candidate;
        }
    }

    internal static void Deliver<T>(OahuLoop loop, IObserver<T> observer, T value)
    {
        if (loop.TryBeginObserverDelivery())
            loop.NotifyObserver(observer, value);
    }
}
