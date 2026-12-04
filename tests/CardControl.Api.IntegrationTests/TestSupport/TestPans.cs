namespace CardControl.Api.IntegrationTests.TestSupport;

/// <summary>Test card numbers from the starter seed data (starter README, "Seed data").</summary>
public static class TestPans
{
    public const string CorporateOneActive = "4111111111111111";   // ctok_8f3a1c2e9b7d4a01, CORP-1001, Active
    public const string CorporateOneLocked = "4242424242424242";   // ctok_2b9e7f4c1a6d3e02, CORP-1001, Locked

    public const string CorporateTwoActive = "4012888888881881";   // ctok_5d1c8a3f7e2b9c03, CORP-2002, Active
    public const string CorporateTwoCancelled = "4000056655665556"; // ctok_9e4b2d7a1c8f5e04, CORP-2002, Cancelled
    public const string NoCorporate = "4000000000003220";          // ctok_7c2e5a9f3d1b6c06, no corporate, Active
    public const string UnknownToThePlatform = "4000000000000002"; // valid Luhn, so it gets a token the platform doesn't know

    public const string ActiveCardToken = "ctok_8f3a1c2e9b7d4a01";
    public const string CorporateTwoActiveCardToken = "ctok_5d1c8a3f7e2b9c03";
    public const string CancelledCardToken = "ctok_9e4b2d7a1c8f5e04";
    public const string NoCorporateCardToken = "ctok_7c2e5a9f3d1b6c06";
    public const string LockedCardToken = "ctok_2b9e7f4c1a6d3e02";
}
