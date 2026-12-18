using AdamE.Oahu;

namespace ReferenceApp;

public sealed record TaskRow(string Key, string Title, bool IsFavorite, bool Completed, long MountId) : IOahuKeyed;
public sealed record TaskMove(string Key, int To);
