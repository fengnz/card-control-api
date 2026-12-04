using CardControl.Api.Errors;

namespace CardControl.Api.Cards;

/// <summary>
/// What a decrypted value must look like before it is sent to the tokenisation API: 12 to 19 ASCII digits and
/// nothing else (design §3 step 5).
/// </summary>
/// <remarks>
/// The value is used as it is: no trimming and no clean-up of spaces or dashes, so what the partner meant to send
/// is exactly what the tokeniser gets. The Luhn check is left to the tokenisation API, which owns the bank's rules
/// for card numbers (design §3). Nothing about the value ever goes into an error.
/// </remarks>
public static class PanFormat
{
    public const int MinLength = 12;
    public const int MaxLength = 19;

    public static bool IsValid(string value) =>
        value.Length is >= MinLength and <= MaxLength && value.All(char.IsAsciiDigit);

    /// <exception cref="ApiException">400 <see cref="ErrorCodes.InvalidPan"/> when <see cref="IsValid"/> is false.</exception>
    public static void EnsureValid(string value)
    {
        if (!IsValid(value))
            throw CardErrors.InvalidPan();
    }
}
