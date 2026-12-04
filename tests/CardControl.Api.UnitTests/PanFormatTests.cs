using CardControl.Api.Cards;
using CardControl.Api.Errors;
using Microsoft.AspNetCore.Http;

namespace CardControl.Api.UnitTests;

/// <summary>
/// What a decrypted value must look like before it goes to the tokenisation API (design §3 step 5, JWE-03): 12 to 19
/// ASCII digits, used exactly as decrypted.
/// </summary>
public class PanFormatTests
{
    [Theory]
    [Trait("AC", "JWE-03")]
    [InlineData("123456789012")]            // 12: the shortest
    [InlineData("4111111111111111")]
    [InlineData("1234567890123456789")]     // 19: the longest
    [InlineData("0000000000000")]
    public void IsValid_TwelveToNineteenAsciiDigits_ReturnsTrue(string value)
    {
        Assert.True(PanFormat.IsValid(value));
    }

    [Fact]
    [Trait("AC", "JWE-03")]
    public void IsValid_NumberThatFailsTheLuhnCheck_ReturnsTrue()
    {
        // The Luhn check belongs to the tokenisation API (design §3), so it is not repeated here.
        Assert.True(PanFormat.IsValid("4111111111111112"));
    }

    /// <summary>Shared with <c>PanTests</c>: one list of what isn't a card number.</summary>
    internal static readonly string[] NotCardNumberValues =
    [
        "",
        "12345678901",                        // 11 digits
        "12345678901234567890",               // 20 digits
        "4111 1111 1111 1111",                // spaces
        "4111-1111-1111-1111",                // dashes
        " 4111111111111111",
        "4111111111111111 ",
        "4111111111111111\n",
        "4111111111111111\0",
        "411111111111111a",
        "+4111111111111111",
        "4.111111111111e15",
        "0x4111111111111",
        "\uFEFF4111111111111111",             // a byte order mark
        "4111111111111111\uFFFD",             // what bytes that aren't UTF-8 become when decoded
        "\u0664\u0661\u0661\u0661\u0661\u0661\u0661\u0661\u0661\u0661\u0661\u0661\u0661\u0661\u0661\u0661",   // Arabic-Indic digits: char.IsDigit says yes
        "\uFF14\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11\uFF11",   // full-width digits
    ];

    public static TheoryData<string> NotCardNumbers => new(NotCardNumberValues);

    [Theory]
    [Trait("AC", "JWE-03")]
    [MemberData(nameof(NotCardNumbers))]
    public void IsValid_WrongLengthOrNotOnlyAsciiDigits_ReturnsFalse(string value)
    {
        Assert.False(PanFormat.IsValid(value));
    }

    [Theory]
    [Trait("AC", "JWE-03")]
    [MemberData(nameof(NotCardNumbers))]
    public void EnsureValid_WrongLengthOrNotOnlyAsciiDigits_ThrowsInvalidPanThatSaysNothingAboutTheValue(string value)
    {
        var exception = Assert.IsType<ApiException>(Record.Exception(() => PanFormat.EnsureValid(value)));

        Assert.Equal(StatusCodes.Status400BadRequest, exception.StatusCode);
        Assert.Equal(ErrorCodes.InvalidPan, exception.Code);
        Assert.True(exception.IsRejection);
        Assert.Null(exception.Detail);
        Assert.Null(exception.InnerException);
        if (value.Length > 0)
            Assert.DoesNotContain(value, exception.Message);
    }

    [Theory]
    [Trait("AC", "JWE-03")]
    [InlineData("4111111111111111")]
    [InlineData("123456789012")]
    public void EnsureValid_TwelveToNineteenAsciiDigits_DoesNotThrow(string value)
    {
        PanFormat.EnsureValid(value);
    }

    [Fact]
    [Trait("AC", "JWE-03")]
    public void EnsureValid_EveryBadValue_GivesTheSameError()
    {
        var errors = NotCardNumberValues
            .Select(value => Assert.IsType<ApiException>(Record.Exception(() => PanFormat.EnsureValid(value))))
            .Select(e => (e.StatusCode, e.Code, e.Message, e.Detail, e.IsRejection))
            .Distinct();

        Assert.Single(errors);
    }
}
