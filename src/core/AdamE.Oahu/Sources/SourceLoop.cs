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
        lock (gate)
        {
            var bound = loop;
            if (bound is not null)
                return bound;

            bound = OahuLoop.ForCurrentThread;
            if (bound is not null)
                Volatile.Write(ref loop, bound);
            return bound;
        }
    }

    internal static void Deliver<T>(OahuLoop loop, IObserver<T> observer, T value)
    {
        if (loop.TryBeginObserverDelivery())
            NotifyObserver(loop, observer, value);
    }

    // Called after TryBeginObserverDelivery succeeds. An observer that throws is a fault, and the delivery goes on
    // with the next observer. An OahuFaultException another loop threw to the observer is a fault here too; raising one
    // this loop reported already reports nothing. Only this loop's end of the app goes on out, as it goes out of the
    // turn: it is there to end the app.
    internal static void NotifyObserver<T>(OahuLoop loop, IObserver<T> observer, T value)
    {
        try
        {
            observer.OnNext(value);
        }
        catch (Exception fault) when (!loop.IsEndOfApp(fault))
        {
            loop.RaiseFault(fault);
        }
    }
}
