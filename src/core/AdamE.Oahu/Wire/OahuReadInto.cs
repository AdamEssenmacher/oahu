namespace AdamE.Oahu.Wire;

/// <summary>Reads one value from <paramref name="reader"/> into the supplied destination.</summary>
/// <typeparam name="T">The type of the value read.</typeparam>
/// <param name="reader">The reader to advance past the value.</param>
/// <param name="value">The destination for the decoded value.</param>
public delegate void OahuReadInto<T>(ref OahuReader reader, out T value);
