namespace CardControl.Api.Security;

/// <summary>Claim names as the identity provider issues them. Inbound claim mapping is switched off.</summary>
public static class PartnerClaims
{
    /// <summary>The app role that allows locking and unlocking cards.</summary>
    public const string WriteRole = "CardControl.Write";

    /// <summary>The claim that holds the app roles.</summary>
    public const string Roles = "roles";

    /// <summary>The client ID of the partner that obtained the token (the "authorised party").</summary>
    public const string AuthorizedParty = "azp";
}
