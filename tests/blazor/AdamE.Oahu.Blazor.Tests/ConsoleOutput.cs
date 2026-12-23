namespace AdamE.Oahu.Blazor.Tests;

/// <summary>Captures what is written to standard output and to standard error until it is disposed.</summary>
/// <remarks>
/// The whole process shares both, and a host writes every fault to standard error. So each test class whose hosts fault
/// is in <see cref="Collection"/>, whose tests run one at a time.
/// </remarks>
internal sealed class ConsoleOutput : IDisposable
{
    internal const string Collection = "Console output";

    private readonly TextWriter _originalOut = Console.Out;
    private readonly TextWriter _originalError = Console.Error;
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();

    internal ConsoleOutput()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
    }

    internal string Out => _out.ToString();

    internal string Error => _error.ToString();

    public void Dispose()
    {
        Console.SetOut(_originalOut);
        Console.SetError(_originalError);
        _out.Dispose();
        _error.Dispose();
    }
}
