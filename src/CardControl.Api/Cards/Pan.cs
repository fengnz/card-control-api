using CardControl.Api.Errors;

namespace CardControl.Api.Cards;

/// <summary>
/// The card number the partner sent, as it comes out of the JWE. Logging it, putting it in a string, or logging a
/// record that holds it shows at most the last four digits (design §4.2).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>It holds whatever the JWE decrypted to, and doesn't promise that this is a card number: the decryptor leaves
/// that to <see cref="PanFormat"/> (D22). <see cref="EnsureValid"/> asks it.</item>
/// <item><see cref="ToString"/> is the masked form: stars and the last four digits for a value that passes
/// <see cref="PanFormat"/>, and no digit at all for anything else, so a partner's mistake never reaches a log, not even
/// its tail.</item>
/// <item>The number comes out in one way, <see cref="Reveal"/>, and that is a method and not a property, so a
/// serialiser or a logger that walks the public properties can't pick it up: <c>JsonSerializer.Serialize</c> of a
/// record that holds a <see cref="Pan"/> writes <c>{}</c>. There is no property at all, no string property, no conversion to
/// <see cref="string"/> and no <see cref="IFormattable"/>. In this API only the tokenisation client calls it.</item>
/// <item>A .NET string can't be wiped, so the number is in memory until it is collected (design §4.2, §9).</item>
/// </list>
/// </remarks>
public sealed class Pan : IEquatable<Pan>
{
    private const int VisibleDigits = 4;
    private const string NotACardNumber = "[not a card number]";

    private readonly string _value;

    public Pan(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>Whether the value is 12 to 19 ASCII digits (<see cref="PanFormat"/>). A method, so that nothing walking the properties picks it up.</summary>
    public bool IsValid() => PanFormat.IsValid(_value);

    /// <exception cref="ApiException">400 <see cref="ErrorCodes.InvalidPan"/> when <see cref="IsValid"/> is false.</exception>
    public void EnsureValid() => PanFormat.EnsureValid(_value);

    /// <summary>The number, unmasked. Only for sending it to the tokenisation API.</summary>
    public string Reveal() => _value;

    public override string ToString() =>
        IsValid()
            ? string.Concat(new string('*', _value.Length - VisibleDigits), _value.AsSpan(_value.Length - VisibleDigits))
            : NotACardNumber;

    public bool Equals(Pan? other) => other is not null && string.Equals(_value, other._value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as Pan);

    public override int GetHashCode() => _value.GetHashCode();
}
