using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>What the sources do alike with their loop: binding to it, and delivering to an observer.</summary>
internal static class SourceLoop
{
    private static long s_bindings;
    private static long s_nextReadToken;
    [ThreadStatic] private static long t_bindings;
    [ThreadStatic] private static long t_readToken;

    // A token identifies one physical thread and one generation of bindings. An unobserved shared
    // graph can reuse successful checks until another state binds, without allocating a visited set.
    internal static long ReadToken
    {
        get
        {
            var bindings = Volatile.Read(ref s_bindings);
            if (t_readToken == 0 || t_bindings != bindings)
            {
                t_readToken = Interlocked.Increment(ref s_nextReadToken);
                t_bindings = bindings;
            }

            return t_readToken;
        }
    }

    // Only a built-in state can become a newly bound input of a derived graph.
    internal static void PublishBinding(ref OahuLoop? field, OahuLoop owner, bool affectsDerivedReads)
    {
        Volatile.Write(ref field, owner);
        if (affectsDerivedReads)
            Interlocked.Increment(ref s_bindings);
    }

    // Under the source's binding lock, gate, which the source takes only while it is unbound: returns the loop the
    // source is bound to, binding it to the calling thread's loop if it is not bound yet, or null when it is unbound
    // and this thread has no loop. The first binding wins, so a source never binds to a second loop; a loser's thread
    // check then fails.
    internal static OahuLoop? Bind(object gate, ref OahuLoop? loop, bool affectsDerivedReads)
    {
        lock (gate)
        {
            var bound = loop;
            if (bound is not null)
                return bound;

            bound = OahuLoop.ForCurrentThread;
            if (bound is not null)
                PublishBinding(ref loop, bound, affectsDerivedReads);
            return bound;
        }
    }

    internal static void CheckDerivedReadThread(OahuLoop? owner)
    {
        if (owner is not null && !owner.IsOnThread)
            throw new InvalidOperationException("Read a derived state on the thread that owns its bound inputs and subscriptions.");
    }

    internal static void Deliver<T>(OahuLoop loop, IObserver<T> observer, T value)
    {
        if (loop.TryBeginObserverDelivery())
            loop.NotifyObserver(observer, value);
    }
}
