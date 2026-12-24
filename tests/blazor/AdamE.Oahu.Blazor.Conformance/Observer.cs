namespace AdamE.Oahu.Blazor.Conformance;

internal sealed class Observer<T>(Action<T> onNext) : IObserver<T>
{
    public void OnCompleted()
    {
    }

    public void OnError(Exception error) => throw new InvalidOperationException("Unexpected error.", error);

    public void OnNext(T value) => onNext(value);
}
