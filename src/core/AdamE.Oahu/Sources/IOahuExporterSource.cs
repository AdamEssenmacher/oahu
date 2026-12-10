using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

// A read-only contract stream can expose a built-in source of a narrower value type.
internal interface IOahuExporterSource<out T>
{
    IDisposable SubscribeToExporter(IObserver<T> observer, ExporterStream stream);
}

internal readonly record struct ExporterStream(OahuLoop Loop, int Number)
{
    internal void CheckLoop(OahuLoop sourceLoop)
    {
        if (sourceLoop != Loop)
            throw new OahuFaultException(
                FormattableString.Invariant($"Stream {Number} cannot subscribe to a source bound to a different loop.") +
                " The view model retained a source from an earlier loop on this thread. " +
                "For the new screen, create the view model again with fresh sources.");
    }
}
