namespace AdamE.Oahu.Blazor.Tests;

/// <summary>Captures what is written to standard error until it is disposed.</summary>
/// <remarks>
/// The whole process shares standard error, and a host writes every fault there. So each test class whose hosts fault is
/// in <see cref="Collection"/>, whose tests run one at a time.
/// </remarks>
internal sealed class StandardError : IDisposable
{
    internal const string Collection = "Standard error";

    private readonly TextWriter _original = Console.Error;
    private readonly StringWriter _written = new();

    internal StandardError() => Console.SetError(_written);

    internal string Written => _written.ToString();

    public void Dispose()
    {
        Console.SetError(_original);
        _written.Dispose();
    }
}
