using System.Text.RegularExpressions;
using Xunit.Sdk;

namespace CardControl.Api.Tests.Shared;

/// <summary>A value that must never show up in what the API logs or returns, and what kind of value it is.</summary>
public sealed record Secret(string Value, string Kind)
{
    public static Secret Pan(string value) => new(value, "a card number");

    public static Secret Jwe(string value) => new(value, "an encrypted PAN");
}

/// <summary>
/// Looks for a card number or its JWE in everything the API logged and returned (PAN-01). A log entry counts as a
/// whole: its message, each structured value, and the exception with its inner exceptions and stack. It finds the
/// secrets it is told about and, for numbers nobody told it about, anything that looks like one: a 12 to 19 digit
/// number standing alone, and a five-part dotted JWE.
/// </summary>
/// <remarks>
/// What it reports never contains the secret: a number found is shown as a label, so a failing test doesn't print one.
/// It can't find a value that was changed on the way (reversed, split, encoded), and it only sees what was passed to it.
/// </remarks>
public static class LeakScan
{
    /// <summary>
    /// A shorter secret is not looked for: a 4-digit value, or the empty string, is in some log by chance, and the
    /// shortest card number is 12 digits.
    /// </summary>
    public const int MinSecretLength = 12;

    // A number is on its own when no letter, digit, '_' or '-' touches it (so a GUID or a span ID made of digits
    // doesn't count) and it isn't part of a decimal. A full stop at the end of a sentence still ends it.
    private static readonly Regex Number = new(
        @"(?<![A-Za-z0-9_-])(?<![0-9]\.)[0-9]{12,19}(?![A-Za-z0-9_-])(?!\.[0-9])", RegexOptions.CultureInvariant);

    // Five dot-separated parts and the header of a JWE (base64url of '{"'). An access token has three parts.
    private static readonly Regex Jwe = new(
        @"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+", RegexOptions.CultureInvariant);

    /// <summary>One line for each place a secret was found, without the secret.</summary>
    public static IReadOnlyList<string> Find(
        IEnumerable<LogEntry> entries, IEnumerable<Secret> secrets, params (string Where, string Text)[] texts)
    {
        var known = secrets.Where(s => s.Value.Length >= MinSecretLength).Distinct().ToList();
        var found = new List<string>();

        foreach (var entry in entries)
        {
            var where = $"log entry {entry.Level} {entry.Category} #{entry.EventId.Id}";
            Scan($"{where}, message", entry.Message, known, found);
            foreach (var value in entry.StateValues ?? [])
                Scan($"{where}, structured value", value, known, found);
            if (entry.Exception is not null)
                Scan($"{where}, exception", entry.Exception.ToString(), known, found);
        }

        foreach (var (where, text) in texts)
            Scan(where, text, known, found);

        return found;
    }

    /// <summary>Fails with every place a secret was found.</summary>
    public static void AssertNone(
        IEnumerable<LogEntry> entries, IEnumerable<Secret> secrets, params (string Where, string Text)[] texts)
    {
        var found = Find(entries, secrets, texts);
        if (found.Count > 0)
            throw new XunitException("The PAN or its JWE leaked:\n  " + string.Join("\n  ", found));
    }

    private static void Scan(string where, string text, List<Secret> known, List<string> found)
    {
        // What is known is reported as that, and taken out before looking for the shapes, so one number in one place
        // is one line. A different number in the same place is still found.
        var rest = text;
        foreach (var secret in known)
        {
            if (!rest.Contains(secret.Value, StringComparison.Ordinal))
                continue;
            found.Add($"{where}: holds {secret.Kind} that was sent to the API: {Excerpt(rest, secret.Value)}");
            rest = rest.Replace(secret.Value, "[known]", StringComparison.Ordinal);
        }

        if (Number.IsMatch(rest))
            found.Add($"{where}: holds a 12 to 19 digit number: {Excerpt(rest, Number.Match(rest).Value)}");
        if (Jwe.IsMatch(rest))
            found.Add($"{where}: holds a five-part dotted token that looks like a JWE: {Excerpt(rest, Jwe.Match(rest).Value)}");
    }

    /// <summary>A little of the text around the secret, with the secret itself left out.</summary>
    private static string Excerpt(string text, string secret)
    {
        var at = text.IndexOf(secret, StringComparison.Ordinal);
        var from = Math.Max(0, at - 40);
        var before = text[from..at];
        var after = text[(at + secret.Length)..][..Math.Min(40, text.Length - at - secret.Length)];
        return $"…{before}[secret]{after}…".ReplaceLineEndings(" ");
    }
}
