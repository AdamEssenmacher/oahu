using System;
using AdamE.Oahu;

namespace Vectors.Kinds;

// Every kind of value, nullable values and lists, and a record struct beside a record class.
[OahuContract]
public interface IKindsViewModel
{
    IOahuState<Everything> All { get; }
    IOahuEvents<OahuUnit> Pinged { get; }
    IOahuState<Point?> Origin { get; }
    IOahuState<Level?> Level { get; }
    void Set(OahuList<Everything?>? values);
}

public sealed record Everything(
    bool Flag,
    int Count,
    long Total,
    double Ratio,
    string Text,
    DateTimeOffset At,
    TimeSpan Lasts,
    DateOnly On,
    TimeOnly Opens,
    OahuColor Tint,
    OahuBytes Content,
    int? MaybeCount,
    string? MaybeText,
    OahuBytes? MaybeContent,
    OahuList<int> Numbers,
    OahuList<string?> MaybeTexts,
    OahuList<OahuList<long>> Grid,
    OahuList<int>? MaybeNumbers,
    Point Corner);

public readonly record struct Point(double X, double Y);

public enum Level
{
    Low,
    High,
}
