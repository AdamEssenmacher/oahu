using System.Globalization;
using System.Runtime.CompilerServices;

namespace Systematic.App;

/// <summary>
/// Code of an app whose namespace begins as the runtime's namespaces do, for the check that Oahu reads no culture:
/// <see cref="AdamE.Oahu.Tests.Loop.CultureReads"/> tells the runtime's code by its assembly, not by a name.
/// </summary>
internal static class Formats
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string WithTheCultureOfTheThread(int value) => value.ToString(CultureInfo.CurrentCulture);
}
