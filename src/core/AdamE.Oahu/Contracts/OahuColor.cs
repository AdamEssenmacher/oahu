using System.Globalization;

namespace AdamE.Oahu;

/// <summary>
/// A color as a contract value: red, green and blue sRGB components and a straight alpha, each a byte from 0 to 255.
/// </summary>
/// <remarks>
/// <para>
/// Use it when the view model decides a color: a color the user picks, a theme the user chooses, or a color that comes
/// with data, such as a category's or a label's. Styles stay in the native screen. A color carries only its four
/// components, and each native screen turns it into its own platform's color type.
/// </para>
/// <para>
/// The components are sRGB. The alpha is straight, not premultiplied: <see cref="Red"/>, <see cref="Green"/> and
/// <see cref="Blue"/> are the color's own whatever its alpha, so a transparent color keeps them. An alpha of 0 is fully
/// transparent and 255 fully opaque.
/// </para>
/// <para>
/// <b>Building one.</b> <see cref="OahuColor(byte, byte, byte)"/> builds an opaque color, and
/// <see cref="OahuColor(byte, byte, byte, byte)"/> one with the alpha given. Each component is a byte, so none can be
/// out of range. A color is immutable: its components are read-only, and a different color is a new one.
/// </para>
/// <para>
/// <b>The default.</b> <see langword="default"/> and <c>new OahuColor()</c> are transparent black, all four components
/// 0, because a struct's default has every field zero. It is the one way to get a color without naming its
/// components, such as the color field of a struct or an array element that was never set.
/// </para>
/// <para>
/// <b>Equal by components.</b> Two colors are equal when their four components are equal. On the wire a color is four
/// bytes, its red, green, blue and alpha in that order, so two colors are equal exactly when their bytes are.
/// </para>
/// </remarks>
public readonly struct OahuColor : IEquatable<OahuColor>
{
    /// <summary>Creates an opaque color: its alpha is 255.</summary>
    /// <param name="red">The red component, from 0 to 255.</param>
    /// <param name="green">The green component, from 0 to 255.</param>
    /// <param name="blue">The blue component, from 0 to 255.</param>
    public OahuColor(byte red, byte green, byte blue)
        : this(red, green, blue, byte.MaxValue)
    {
    }

    /// <summary>Creates a color with the opacity <paramref name="alpha"/>.</summary>
    /// <param name="red">The red component, from 0 to 255.</param>
    /// <param name="green">The green component, from 0 to 255.</param>
    /// <param name="blue">The blue component, from 0 to 255.</param>
    /// <param name="alpha">The opacity, from 0, fully transparent, to 255, fully opaque.</param>
    public OahuColor(byte red, byte green, byte blue, byte alpha)
    {
        Red = red;
        Green = green;
        Blue = blue;
        Alpha = alpha;
    }

    /// <summary>The red component, from 0 to 255.</summary>
    public byte Red { get; }

    /// <summary>The green component, from 0 to 255.</summary>
    public byte Green { get; }

    /// <summary>The blue component, from 0 to 255.</summary>
    public byte Blue { get; }

    /// <summary>The opacity, from 0, fully transparent, to 255, fully opaque.</summary>
    /// <remarks>It is straight, not premultiplied: the other components do not depend on it.</remarks>
    public byte Alpha { get; }

    /// <summary>Two colors are equal when their four components are equal.</summary>
    /// <param name="left">A color.</param>
    /// <param name="right">Another color.</param>
    /// <returns>Whether the two colors are equal, as <see cref="Equals(OahuColor)"/> says.</returns>
    public static bool operator ==(OahuColor left, OahuColor right) => left.Equals(right);

    /// <summary>Two colors differ when any of their four components differ.</summary>
    /// <param name="left">A color.</param>
    /// <param name="right">Another color.</param>
    /// <returns>Whether the two colors are not equal, as <see cref="Equals(OahuColor)"/> says.</returns>
    public static bool operator !=(OahuColor left, OahuColor right) => !left.Equals(right);

    /// <summary>Whether this color and <paramref name="other"/> have the same four components.</summary>
    /// <remarks>
    /// A transparent color keeps its red, green and blue, so two transparent colors with different components, such as
    /// transparent white and transparent black, are not equal, though neither can be seen. The call allocates nothing.
    /// </remarks>
    /// <param name="other">The color to compare with.</param>
    /// <returns>Whether the two colors are equal.</returns>
    public bool Equals(OahuColor other) => Packed == other.Packed;

    /// <summary>Whether <paramref name="obj"/> is an <see cref="OahuColor"/> equal to this one.</summary>
    /// <param name="obj">The object to compare with.</param>
    /// <returns>
    /// Whether <paramref name="obj"/> is an <see cref="OahuColor"/> equal to this color, as
    /// <see cref="Equals(OahuColor)"/> says.
    /// </returns>
    public override bool Equals(object? obj) => obj is OahuColor other && Equals(other);

    /// <summary>Returns a hash code of the four components, consistent with <see cref="Equals(OahuColor)"/>.</summary>
    /// <remarks>
    /// Every color has a hash code of its own, the same in every run of the process. The call allocates nothing.
    /// </remarks>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() => (int)Packed;

    /// <summary>
    /// Returns the color as <c>#rrggbbaa</c>: a <c>#</c>, then the red, green, blue and alpha components, each as two
    /// lowercase hex digits, such as <c>#ff000080</c> for red at about half opacity.
    /// </summary>
    /// <remarks>
    /// The text is the same in every culture. The alpha comes last, as in CSS, where <c>#rrggbbaa</c> means the same
    /// color; some platforms write the alpha first instead, as <c>#aarrggbb</c>.
    /// </remarks>
    /// <returns>The text of the color.</returns>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"#{Red:x2}{Green:x2}{Blue:x2}{Alpha:x2}");

    // The four components in one integer, red in the highest byte, in the order they are written.
    private uint Packed => ((uint)Red << 24) | ((uint)Green << 16) | ((uint)Blue << 8) | Alpha;
}
