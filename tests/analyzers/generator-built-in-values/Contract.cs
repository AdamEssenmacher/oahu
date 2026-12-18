using System;
using System.Threading;
using System.Threading.Tasks;
using AdamE.Oahu;

namespace App.Screens;

// One contract with every kind of stream but a keyed list, every shape of method, and every built-in value type.
[OahuContract]
public interface IClockViewModel
{
    IOahuState<int> Count { get; }
    IOahuEditable<string> Title { get; }
    IOahuEvents<OahuUnit> Refreshed { get; }
    IOahuState<bool> Running { get; }
    IOahuState<long> Ticks { get; }
    IOahuState<double> Fraction { get; }
    IOahuState<DateTimeOffset> Started { get; }
    IOahuEditable<TimeSpan> Interval { get; }
    IOahuState<OahuColor> Tint { get; }
    IOahuState<DateOnly> Due { get; }
    IOahuEditable<TimeOnly> Alarm { get; }
    IOahuEditable<OahuBytes> Avatar { get; }
    IOahuEvents<string> Messages { get; }

    void Reset();
    void Add(int amount);
    Task Refresh();
    Task Load(string name);
    Task Sync(CancellationToken cancellation);
    Task Find(string text, CancellationToken cancellation);
    void Skip(DateOnly? day);
    void Attach(OahuBytes? content);
}
