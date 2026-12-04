using System.Net;
using CardControl.Api.Downstream;
using CardControl.Api.Errors;
using Microsoft.AspNetCore.Http;

namespace CardControl.Api.UnitTests;

/// <summary>
/// What each answer of the card platform to a lock or unlock means (design §5). A status counts only together with
/// its code, and everything else is an answer this API doesn't know, which the caller turns into a 502.
/// </summary>
public class CardPlatformChangeAnswerTests
{
    private static readonly HttpStatusCode[] Statuses =
    [
        HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound,
        HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity, HttpStatusCode.TooManyRequests,
        HttpStatusCode.InternalServerError, HttpStatusCode.BadGateway, HttpStatusCode.GatewayTimeout,
    ];

    /// <summary><c>null</c> is a body with no code, or one with a code this client doesn't know.</summary>
    private static readonly string?[] Codes =
    [
        null, "CardNotFound", "CardAlreadyLocked", "CardNotLocked", "CardCancelled", "InvalidRequest", "ServiceUnavailable",
    ];

    private static readonly (HttpStatusCode Status, string Code)[] KnownAnswers =
    [
        (HttpStatusCode.NotFound, "CardNotFound"),
        (HttpStatusCode.Conflict, "CardAlreadyLocked"),
        (HttpStatusCode.Conflict, "CardNotLocked"),
        (HttpStatusCode.UnprocessableEntity, "CardCancelled"),
        (HttpStatusCode.BadRequest, "InvalidRequest"),
    ];

    public static TheoryData<HttpStatusCode, string> Known
    {
        get
        {
            var data = new TheoryData<HttpStatusCode, string>();
            foreach (var (status, code) in KnownAnswers)
                data.Add(status, code);
            return data;
        }
    }

    public static TheoryData<HttpStatusCode, string?> Unknown
    {
        get
        {
            var data = new TheoryData<HttpStatusCode, string?>();
            foreach (var status in Statuses)
                foreach (var code in Codes)
                    if (!KnownAnswers.Contains((status, code!)))
                        data.Add(status, code);
            return data;
        }
    }

    [Theory]
    [Trait("AC", "OPS-03")]
    [Trait("AC", "OPS-04")]
    [Trait("AC", "OPS-05")]
    [InlineData(HttpStatusCode.Conflict, "CardAlreadyLocked", StatusCodes.Status409Conflict, "CardAlreadyLocked", "The card is already locked")]
    [InlineData(HttpStatusCode.Conflict, "CardNotLocked", StatusCodes.Status409Conflict, "CardNotLocked", "The card isn't locked")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "CardCancelled", StatusCodes.Status422UnprocessableEntity, "CardCancelled", "The card is cancelled")]
    [InlineData(HttpStatusCode.NotFound, "CardNotFound", StatusCodes.Status404NotFound, "CardNotFound", "Card not found")]
    public void RecogniseChange_AnswerWithItsOwnCode_ReturnsTheSameStatusAndCodeWithFixedText(
        HttpStatusCode status, string code, int expectedStatus, string expectedCode, string expectedTitle)
    {
        var error = CardPlatformClient.RecogniseChange(status, code);

        Assert.NotNull(error);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(expectedCode, error.Code);
        Assert.Equal(expectedTitle, error.Message);
        Assert.Null(error.Detail);
        Assert.Null(error.InnerException);
    }

    [Theory]
    [Trait("AC", "AUD-02")]
    [MemberData(nameof(Known))]
    public void RecogniseChange_AnswerTheApiKnows_IsNotARejectionBecauseTheCardPlatformRecordedIt(HttpStatusCode status, string code)
    {
        var error = CardPlatformClient.RecogniseChange(status, code);

        Assert.NotNull(error);
        Assert.False(error.IsRejection);
    }

    [Fact]
    [Trait("AC", "DS-06")]
    public void RecogniseChange_BadRequestAboutTheRequest_Is500InternalErrorThatSaysNothingAboutTheCause()
    {
        var error = CardPlatformClient.RecogniseChange(HttpStatusCode.BadRequest, "InvalidRequest");

        Assert.NotNull(error);
        Assert.Equal(StatusCodes.Status500InternalServerError, error.StatusCode);
        Assert.Equal(ErrorCodes.InternalError, error.Code);
        Assert.Equal("Internal error", error.Message);
        Assert.Null(error.Detail);
        Assert.False(error.IsRejection);
    }

    [Theory]
    [Trait("AC", "DS-05")]
    [Trait("AC", "DS-06")]
    [MemberData(nameof(Unknown))]
    public void RecogniseChange_StatusAndCodeThatDontBelongTogether_ReturnsNull(HttpStatusCode status, string? code)
    {
        Assert.Null(CardPlatformClient.RecogniseChange(status, code));
    }
}
