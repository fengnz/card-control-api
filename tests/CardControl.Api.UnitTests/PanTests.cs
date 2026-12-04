using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CardControl.Api.Cards;
using CardControl.Api.Errors;
using Microsoft.AspNetCore.Http;

namespace CardControl.Api.UnitTests;

/// <summary>
/// The card number can't be printed by accident (design §4.2, PAN-02): however it ends up in text, in a record or in
/// JSON, at most the last four digits show, and a value that isn't a card number shows no digit at all.
/// </summary>
public class PanTests
{
    private const string Number = "4111111111111111";
    private const string Masked = "************1111";

    private static readonly Pan CardNumber = new(Number);

    public static TheoryData<string> NotCardNumbers => new(PanFormatTests.NotCardNumberValues);

    private sealed record Holder(string Owner, Pan Pan);

    private static int DigitsIn(string text) => text.Count(char.IsDigit);

    // ---- ToString ----

    [Theory]
    [Trait("AC", "PAN-02")]
    [InlineData("123456789012", "********9012")]                  // 12: the shortest
    [InlineData("4111111111111111", "************1111")]
    [InlineData("1234567890123456789", "***************6789")]    // 19: the longest
    public void ToString_CardNumber_ShowsStarsAsLongAsTheNumberAndTheLastFourDigits(string number, string expected)
    {
        Assert.Equal(expected, new Pan(number).ToString());
    }

    [Theory]
    [Trait("AC", "PAN-02")]
    [MemberData(nameof(NotCardNumbers))]
    public void ToString_ValueThatIsNotACardNumber_ShowsNoDigitAtAll(string value)
    {
        var text = new Pan(value).ToString();

        Assert.Equal(0, DigitsIn(text));
        if (value.Length > 0)
            Assert.DoesNotContain(value, text);
    }

    [Fact]
    [Trait("AC", "PAN-02")]
    public void ToString_EveryValueThatIsNotACardNumber_GivesTheSameText()
    {
        // The text can't tell a partner's mistake from another one, or the length of what they sent.
        Assert.Single(PanFormatTests.NotCardNumberValues.Select(value => new Pan(value).ToString()).Distinct());
    }

    // ---- However it is turned into text ----

    [Fact]
    [Trait("AC", "PAN-02")]
    public void Interpolation_Pan_ShowsOnlyTheLastFourDigits()
    {
        Assert.Equal($"card {Masked}", $"card {CardNumber}");
        Assert.Equal(Masked.PadLeft(25), $"{CardNumber,25}");
        Assert.Equal(Masked, $"{CardNumber:N}"); // a format string means nothing to a Pan, and must not change that
    }

    [Fact]
    [Trait("AC", "PAN-02")]
    public void Format_Pan_ShowsOnlyTheLastFourDigits()
    {
        Assert.Equal(Masked, string.Format(CultureInfo.InvariantCulture, "{0}", CardNumber));
        Assert.Equal(Masked, string.Format(CultureInfo.InvariantCulture, "{0:D}", CardNumber));
        Assert.Equal(Masked, new StringBuilder().Append(CardNumber).ToString());
        Assert.Equal(Masked, new StringBuilder().AppendFormat(CultureInfo.InvariantCulture, "{0}", CardNumber).ToString());
        Assert.Equal(Masked, Convert.ToString(CardNumber, CultureInfo.InvariantCulture));
        Assert.Equal(Masked, string.Concat("", CardNumber));
        Assert.Equal(Masked, string.Join(",", new object[] { CardNumber }));
    }

    [Fact]
    [Trait("AC", "PAN-02")]
    public void ToString_RecordThatHoldsAPan_ShowsOnlyTheLastFourDigits()
    {
        var holder = new Holder("Acme", CardNumber);

        var text = holder.ToString();

        Assert.Equal($"Holder {{ Owner = Acme, Pan = {Masked} }}", text);
        Assert.Equal(4, DigitsIn(text));
    }

    [Fact]
    [Trait("AC", "PAN-02")]
    public void Serialize_RecordThatHoldsAPan_WritesNoNumber()
    {
        var holder = new Holder("Acme", CardNumber);

        Assert.Equal("""{"Owner":"Acme","Pan":{}}""", JsonSerializer.Serialize(holder));
        Assert.Equal("""{"owner":"Acme","pan":{}}""", JsonSerializer.Serialize(holder, JsonSerializerOptions.Web));
    }

    [Fact]
    [Trait("AC", "PAN-02")]
    public void ToString_ExceptionThatCarriesAPanInItsData_ShowsOnlyTheLastFourDigits()
    {
        // A common way for a value to get into a log: an exception built with it, or with a message that interpolates it.
        var exception = new InvalidOperationException($"could not tokenise {CardNumber}");

        Assert.Equal(4, DigitsIn(exception.ToString().Split("tokenise ")[1]));
        Assert.Contains(Masked, exception.Message);
    }

    // ---- The one way out ----

    [Theory]
    [InlineData("4111111111111111")]
    [InlineData("4111 1111 1111 1111")]
    [InlineData("")]
    public void Reveal_AnyValue_ReturnsItUntouched(string value)
    {
        Assert.Equal(value, new Pan(value).Reveal());
    }

    [Fact]
    public void Constructor_Null_ThrowsAndTheMessageNamesNoValue()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new Pan(null!));

        Assert.Equal("value", exception.ParamName);
    }

    [Fact]
    [Trait("AC", "PAN-02")]
    public void PublicSurface_Pan_ReturnsTheNumberOnlyFromReveal()
    {
        const BindingFlags everything = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        var carriesText = new[] { typeof(string), typeof(char[]), typeof(byte[]) };

        var methodsThatReturnText = typeof(Pan).GetMethods(everything)
            .Where(m => carriesText.Contains(m.ReturnType))
            .Select(m => m.Name)
            .Order();
        Assert.Equal(["Reveal", "ToString"], methodsThatReturnText);
        // Not properties or fields: serialisers and loggers that walk those would pick the number up.
        Assert.DoesNotContain(typeof(Pan).GetProperties(everything), p => carriesText.Contains(p.PropertyType));
        Assert.DoesNotContain(typeof(Pan).GetFields(everything), f => carriesText.Contains(f.FieldType));
        // No way to get a string by conversion, and no format that could get the digits out.
        Assert.DoesNotContain(typeof(Pan).GetMethods(everything), m => m.Name is "op_Implicit" or "op_Explicit");
        Assert.False(typeof(IFormattable).IsAssignableFrom(typeof(Pan)));
        Assert.True(typeof(Pan).IsSealed);
    }

    // ---- Equality ----

    [Fact]
    public void Equals_SameDigits_IsTrueAndTheHashCodesAgree()
    {
        var other = new Pan(Number);

        Assert.True(CardNumber.Equals(other));
        Assert.True(CardNumber.Equals((object)other));
        Assert.Equal(CardNumber.GetHashCode(), other.GetHashCode());
    }

    [Fact]
    public void Equals_OtherDigitsNullOrAString_IsFalse()
    {
        Assert.False(CardNumber.Equals(new Pan("4111111111111112")));
        Assert.False(CardNumber.Equals(null));
        Assert.False(CardNumber.Equals((object)Number));
    }

    // ---- Asking PanFormat ----

    [Theory]
    [Trait("AC", "JWE-03")]
    [InlineData("4111111111111111", true)]
    [InlineData("123456789012", true)]
    [InlineData("4111 1111 1111 1111", false)]
    [InlineData("12345678901", false)]
    [InlineData("", false)]
    public void IsValid_Value_AgreesWithPanFormat(string value, bool expected)
    {
        Assert.Equal(expected, new Pan(value).IsValid());
        Assert.Equal(PanFormat.IsValid(value), new Pan(value).IsValid());
    }

    [Fact]
    [Trait("AC", "JWE-03")]
    public void EnsureValid_CardNumber_DoesNotThrow()
    {
        CardNumber.EnsureValid();
    }

    [Theory]
    [Trait("AC", "JWE-03")]
    [MemberData(nameof(NotCardNumbers))]
    public void EnsureValid_ValueThatIsNotACardNumber_ThrowsInvalidPanThatSaysNothingAboutTheValue(string value)
    {
        var exception = Assert.IsType<ApiException>(Record.Exception(() => new Pan(value).EnsureValid()));

        Assert.Equal(StatusCodes.Status400BadRequest, exception.StatusCode);
        Assert.Equal(ErrorCodes.InvalidPan, exception.Code);
        Assert.True(exception.IsRejection);
        Assert.Null(exception.Detail);
        if (value.Length > 0)
            Assert.DoesNotContain(value, exception.ToString());
    }

    // ---- The JWE, which is as private as the number ----

    [Fact]
    [Trait("AC", "PAN-02")]
    public void ToString_CardActionInput_LeavesTheEncryptedPanOut()
    {
        const string jwe = "eyJhbGciOiJSU0EtT0FFUC0yNTYifQ.a.b.c.d";
        var input = new CardActionInput("jane.smith@acme.example", "CORP-1001", jwe);

        var text = input.ToString();

        Assert.DoesNotContain(jwe, text);
        Assert.DoesNotContain("eyJ", text);
        Assert.Contains("jane.smith@acme.example", text);
        Assert.Contains("CORP-1001", text);
    }
}
