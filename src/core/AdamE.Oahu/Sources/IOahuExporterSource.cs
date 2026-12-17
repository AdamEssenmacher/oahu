using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

// A read-only contract stream can expose a built-in source of a narrower value type.
internal interface IOahuExporterSource<out T>
{
    IDisposable SubscribeToExporter(IObserver<T> observer, ExporterStream stream);
}

// The exporter names the stream in a fault's message. It is held only while the subscription is made.
internal readonly record struct ExporterStream(OahuLoop Loop, int Number, OahuExporter? Exporter = null)
{
    internal void CheckLoop(OahuLoop sourceLoop)
    {
        if (sourceLoop != Loop)
            throw new OahuFaultException(
                (Exporter?.StreamText(Number) ?? FormattableString.Invariant($"Stream {Number}")) +
                " cannot subscribe to a source bound to a different loop." +
                " A source stays bound to its first loop. " +
                "For the new screen, create the view model again with fresh sources.");
    }
}
