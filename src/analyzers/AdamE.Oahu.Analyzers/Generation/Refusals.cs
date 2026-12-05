using System.Collections.Generic;
using Microsoft.CodeAnalysis.CSharp;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>
/// What generated code does with a value the wire format has no bytes for: a null where the type has no <c>?</c>, an
/// enum value that is none of its enum's members, and a union value that is none of its union's cases. It refuses the
/// value through the writer's own members, which throw Oahu's fault with a message that names where the value is, so
/// the end of the app says what to fix.
/// </summary>
/// <remarks>
/// A null is refused where it is read, by the code that knows the position's name: a stream's value, a record's field,
/// a field of a union's case, or a list's item. So the method that writes a record or a union never receives a null,
/// and has no check of its own.
/// </remarks>
internal static class Refusals
{
    /// <summary>The expression for a value that must not be null, read at a position generated code can name.</summary>
    /// <param name="type">The value's type as generated code names it, with no <c>?</c>.</param>
    /// <param name="value">The expression that reads the value.</param>
    /// <param name="position">Where the value is, such as <c>Stream FileName's value</c>.</param>
    public static string NotNull(string type, string value, Position position) =>
        $"{ValueCode.Writer}.NotNull<{type}>({value}, {Literal(position.ToString())})";

    /// <summary>
    /// The statements of the <c>default</c> arm of the switch that gives an enum's value its index. The compiler does
    /// not know that the refusal never returns, so the arm leaves the method after it.
    /// </summary>
    /// <param name="enumType">The enum as generated code names it.</param>
    /// <param name="enumName">The enum's name, as the contract has it.</param>
    /// <param name="value">The expression that reads the value.</param>
    public static IEnumerable<string> UndeclaredEnumValue(string enumType, string enumName, string value) =>
        [$"{ValueCode.Writer}.ThrowUndeclaredEnumValue<{enumType}>({Literal(enumName)}, {value});", "return;"];

    /// <summary>
    /// The statements of the <c>default</c> arm of the switch that writes a union's value by its case. No null
    /// reaches the arm: a null is refused where it is read.
    /// </summary>
    /// <remarks>
    /// The value's type is asked of it as an object. A union can declare a <c>GetType</c> of its own that hides
    /// <see cref="object.GetType"/>, and generated code runs none of the app's code to word a refusal.
    /// </remarks>
    /// <param name="unionName">The union's name, as the contract has it.</param>
    /// <param name="value">The expression that reads the value.</param>
    public static IEnumerable<string> NotACase(string unionName, string value) =>
        [$"{ValueCode.Writer}.ThrowNotACase({Literal(unionName)}, ((object){value}).GetType());", "return;"];

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);
}
