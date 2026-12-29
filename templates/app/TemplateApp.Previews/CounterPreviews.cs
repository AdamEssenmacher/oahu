using AdamE.Oahu.Testing;

namespace @TemplateApp;

public static class CounterPreviews
{
    [OahuPreview]
    public static ICounterViewModel Incremented()
    {
        var counter = new CounterViewModel();
        counter.Increment();
        return counter;
    }
}
