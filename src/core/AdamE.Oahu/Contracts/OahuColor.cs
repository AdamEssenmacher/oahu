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
/// transparent and 255 fully opaque. <c>new OahuColor(r, g, b)</c> is opaque, and <see langword="default"/> is
/// transparent black, all four components 0.
/// </para>
/// <para>
/// Two colors are equal when their four components are equal. On the wire a color is four bytes, its red, green, blue
/// and alpha in that order, so two colors are equal exactly when their bytes are.
/// </para>
/// </remarks>
/// <param name="Red">The red component, from 0 to 255.</param>
/// <param name="Green">The green component, from 0 to 255.</param>
/// <param name="Blue">The blue component, from 0 to 255.</param>
/// <param name="Alpha">The opacity, from 0, fully transparent, to 255, fully opaque. It is 255 when left out.</param>
public readonly record struct OahuColor(byte Red, byte Green, byte Blue, byte Alpha = 255)
{
    /// <summary>
    /// Returns the color as <c>#rrggbbaa</c>: a <c>#</c>, then the red, green, blue and alpha components, each as two
    /// lowercase hex digits, such as <c>#ff000080</c> for red at about half opacity.
    /// </summary>
    /// <remarks>
    /// The text is the same in every culture. The alpha comes last, as in CSS, where <c>#rrggbbaa</c> means the same
    /// color; some platforms write the alpha first instead, as <c>#aarrggbb</c>.
    /// </remarks>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"#{Red:x2}{Green:x2}{Blue:x2}{Alpha:x2}");
}
