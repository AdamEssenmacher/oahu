namespace AdamE.Oahu.Testing.Previews;

/// <summary>A second contract, with a state only, for the tests' own fixtures.</summary>
[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }
}

/// <summary>A contract of a day, a time of day and bytes, for the tests' own fixtures.</summary>
[OahuContract]
public interface IScheduleViewModel
{
    IOahuState<DateOnly> Day { get; }

    IOahuState<TimeOnly> Time { get; }

    IOahuState<OahuBytes> Attachment { get; }
}
