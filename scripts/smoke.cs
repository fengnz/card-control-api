#:property PublishAot=false
#:property Nullable=enable
#:property ImplicitUsings=enable

// smoke: runs the checks in docs/design.md section 7.3 against the real services.
//
//   dotnet run scripts/smoke.cs
//
// Needs the identity provider (5090), tokenisation stub (5070), card platform stub (5080) and this API (5100,
// or SMOKE_API_URL) running, and the dev key from "dotnet run tools/jwe-tool.cs -- keygen" in starter/.dev-keys/.
// Resets both stubs first, so it can be run again and again. Exit code: 0 all passed, 1 a check failed, 2 not
// ready to run (a service is down, or setup failed).
//
// While it runs, watch the API's console output: none of these PANs should appear in it.

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

const string IdentityProvider = "http://localhost:5090";
const string Tokenisation = "http://localhost:5070";
const string CardPlatform = "http://localhost:5080";
const string Audience = "api://card-control";

const string ActivePan = "4111111111111111"; // CORP-1001, Active, ctok_8f3a1c2e9b7d4a01
const string ActiveCard = "ctok_8f3a1c2e9b7d4a01";
const string LockedPan = "4242424242424242"; // CORP-1001, Locked, ctok_2b9e7f4c1a6d3e02
const string LockedCard = "ctok_2b9e7f4c1a6d3e02";
const string OtherCorporatePan = "4012888888881881"; // a CORP-2002 card
const string NoCorporatePan = "4000000000003220"; // a card with no corporate
const string UnknownPan = "4000000000000002"; // a valid number the card platform doesn't know
const string NotEnabledPan = "4000002500003155"; // a CORP-3003 card: CORP-3003 is enabled for nobody
const string FailsLuhnPan = "4111111111111112"; // twelve to nineteen digits, but the tokenisation API refuses it
const string CancelledPan = "4000056655665556"; // CORP-2002, Cancelled, ctok_9e4b2d7a1c8f5e04
const string CancelledCard = "ctok_9e4b2d7a1c8f5e04";

var api = (Environment.GetEnvironmentVariable("SMOKE_API_URL") ?? "http://localhost:5100").TrimEnd('/');
var starter = Path.Combine(RepoRoot(), "starter");
var publicKey = Path.Combine(".dev-keys", "bank-dev-1.public.pem"); // relative to starter/, as jwe-tool expects
using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

int passed = 0, failed = 0;
var auditBaseline = 0; // how many lock and unlock attempts the card platform has recorded when the refused requests start
var notFoundBodies = new List<string>();

try
{
    // ---- Is everything there? ----
    Console.WriteLine("Preflight");
    var ready = true;
    foreach (var (name, url, hint) in new[]
    {
        ("identity provider", IdentityProvider, "cd starter && dotnet run --project mock-identity-provider --urls http://localhost:5090"),
        ("tokenisation stub", Tokenisation, "cd starter && dotnet run --project tokenisation-stub --urls http://localhost:5070"),
        ("card platform stub", CardPlatform, "cd starter && dotnet run --project card-platform-stub --urls http://localhost:5080"),
        ("card control API", api, "dotnet run --project src/CardControl.Api --launch-profile http"),
    })
    {
        var up = await IsUpAsync($"{url}/healthz");
        Console.WriteLine($"  {(up ? "ok  " : "DOWN")}  {name,-20} {url}");
        if (!up)
        {
            Console.WriteLine($"        start it with: {hint}");
            ready = false;
        }
    }

    var keyFound = File.Exists(Path.Combine(starter, publicKey));
    Console.WriteLine($"  {(keyFound ? "ok  " : "MISSING")}  dev key              starter/{publicKey.Replace('\\', '/')}");
    if (!keyFound)
    {
        Console.WriteLine("        create it with: cd starter && dotnet run tools/jwe-tool.cs -- keygen");
        ready = false;
    }

    if (!ready)
        return 2;

    // ---- Fresh state, tokens and encrypted PANs ----
    await PostAsync($"{Tokenisation}/admin/reset");
    await PostAsync($"{CardPlatform}/admin/reset");

    var partner = await TokenAsync("partner-app", "dev-only-partner-app-secret");
    var readOnly = await TokenAsync("partner-readonly", "dev-only-partner-readonly-secret");
    var expired = await TokenAsync("partner-app", "dev-only-partner-app-secret", lifetimeSeconds: -60);
    var otherAudience = await TokenAsync("partner-app", "dev-only-partner-app-secret", scope: "api://other-api/.default");

    var activeJwe = await EncryptAsync(ActivePan);
    var lockedJwe = await EncryptAsync(LockedPan);
    var otherCorporateJwe = await EncryptAsync(OtherCorporatePan);
    var noCorporateJwe = await EncryptAsync(NoCorporatePan);
    var unknownJwe = await EncryptAsync(UnknownPan);
    var notEnabledJwe = await EncryptAsync(NotEnabledPan);
    var failsLuhnJwe = await EncryptAsync(FailsLuhnPan);
    var cancelledJwe = await EncryptAsync(CancelledPan);

    // ---- The checks, in the order of design section 7.3 ----
    Console.WriteLine();
    Console.WriteLine("Checks");

    await CheckAsync($"Lock {ActivePan} as CORP-1001: 200 Locked, no card token or name, audit has the initiating user and channel", async () =>
    {
        var response = await CardCallAsync("lock", partner, "  smoke.tester@acme.example  ", "CORP-1001", activeJwe);
        if (response.Status != HttpStatusCode.OK)
            return Unexpected(response);

        using var body = JsonDocument.Parse(response.Body);
        var root = body.RootElement;
        if (root.GetProperty("status").GetString() != "Locked")
            return $"status is not Locked: {response.Body}";
        if (!root.TryGetProperty("maskedPan", out _) || !root.TryGetProperty("updatedAt", out _))
            return $"maskedPan or updatedAt is missing: {response.Body}";
        if (root.TryGetProperty("cardToken", out _) || root.TryGetProperty("cardholderName", out _))
            return $"the card token or cardholder name was returned: {response.Body}";

        return await AuditEntryAsync(ActiveCard, "Lock", "smoke.tester@acme.example");
    });

    // The card platform decides these and records the attempt, so the audit trail grows here, before the baseline.
    await CheckAsync($"Lock {LockedPan} (already locked) as CORP-1001: 409 CardAlreadyLocked, the attempt is in the audit trail", async () =>
        ExpectProblem(await CardCallAsync("lock", partner, "smoke.tester@acme.example", "CORP-1001", lockedJwe), HttpStatusCode.Conflict, "CardAlreadyLocked")
        ?? await AuditEntryAsync(LockedCard, "Lock", "smoke.tester@acme.example", "CardAlreadyLocked"));

    await CheckAsync($"Unlock {LockedPan} as CORP-1001: 200 Active, audit entry", async () =>
    {
        var response = await CardCallAsync("unlock", partner, "smoke.tester@acme.example", "CORP-1001", lockedJwe);
        if (response.Status != HttpStatusCode.OK)
            return Unexpected(response);

        using var body = JsonDocument.Parse(response.Body);
        if (body.RootElement.GetProperty("status").GetString() != "Active")
            return $"status is not Active: {response.Body}";

        return await AuditEntryAsync(LockedCard, "Unlock", "smoke.tester@acme.example");
    });

    // From here on the card platform's audit trail must not grow: these requests are refused by this API.
    auditBaseline = await AuditTotalAsync();

    await CheckAsync($"Lock {OtherCorporatePan} (a CORP-2002 card) as CORP-1001: 404 CardNotFound, nothing changed", () =>
        ExpectCardNotFoundAsync(partner, otherCorporateJwe));

    await CheckAsync($"Lock {NoCorporatePan} (a card with no corporate) as CORP-1001: 404 CardNotFound, nothing changed", () =>
        ExpectCardNotFoundAsync(partner, noCorporateJwe));

    await CheckAsync($"Lock {UnknownPan} (not a seed card) as CORP-1001: 404 CardNotFound, nothing changed", () =>
        ExpectCardNotFoundAsync(partner, unknownJwe));

    await CheckAsync("The three CardNotFound responses are identical apart from traceId", () =>
        Task.FromResult(notFoundBodies.Count == 3 && notFoundBodies.Distinct().Count() == 1
            ? null
            : notFoundBodies.Count != 3
                ? "needs the three checks above to pass first"
                : $"the bodies differ:{Environment.NewLine}        {string.Join($"{Environment.NewLine}        ", notFoundBodies)}"));

    await CheckAsync($"Lock {NotEnabledPan} as CORP-3003 (enabled for nobody): 403 CorporateNotEnabled, nothing changed", async () =>
        ExpectProblem(await CardCallAsync("lock", partner, "smoke.tester@acme.example", "CORP-3003", notEnabledJwe), HttpStatusCode.Forbidden, "CorporateNotEnabled")
        ?? await AuditTotalIsAsync(auditBaseline));

    await CheckAsync($"Lock {FailsLuhnPan} (fails the Luhn check) as CORP-1001: 400 InvalidPan, nothing changed, the answer repeats neither the number nor the JWE", async () =>
    {
        var response = await CardCallAsync("lock", partner, "smoke.tester@acme.example", "CORP-1001", failsLuhnJwe);
        return ExpectProblem(response, HttpStatusCode.BadRequest, "InvalidPan")
            ?? (response.Body.Contains(FailsLuhnPan) || response.Body.Contains(failsLuhnJwe)
                ? "the answer repeats the number or the JWE"
                : null)
            ?? await AuditTotalIsAsync(auditBaseline);
    });

    // From here the card platform records attempts again, so each of these takes its own measure of the audit trail.
    await CheckAsync($"Lock {CancelledPan} (cancelled) as CORP-2002: 422 CardCancelled, the attempt is in the audit trail", async () =>
        ExpectProblem(await CardCallAsync("lock", partner, "smoke.tester@acme.example", "CORP-2002", cancelledJwe), HttpStatusCode.UnprocessableEntity, "CardCancelled")
        ?? await AuditEntryAsync(CancelledCard, "Lock", "smoke.tester@acme.example", "CardCancelled"));

    await CheckAsync($"Lock {OtherCorporatePan} as CORP-2002 while the card platform fails every call: 503 DownstreamUnavailable, nothing reached the audit trail", async () =>
    {
        var before = await AuditTotalAsync();
        await SetCardPlatformFaultsAsync(errorRate: 1);
        try
        {
            var response = await CardCallAsync("lock", partner, "smoke.tester@acme.example", "CORP-2002", otherCorporateJwe);
            return ExpectProblem(response, HttpStatusCode.ServiceUnavailable, "DownstreamUnavailable")
                ?? (response.Body.Contains("Injected") ? "the answer repeats the card platform's text" : null)
                ?? await AuditTotalIsAsync(before);
        }
        finally
        {
            await SetCardPlatformFaultsAsync(errorRate: 0);
        }
    });

    await CheckAsync("partner-readonly token (no role): 403 Forbidden, the card platform was not called", async () =>
        ExpectProblem(await CardCallAsync("lock", readOnly, "smoke.tester@acme.example", "CORP-1001", activeJwe), HttpStatusCode.Forbidden, "Forbidden")
        ?? await AuditCountIsAsync(ActiveCard, 1));

    await CheckAsync("Token that expired 60 seconds ago: 401 Unauthorized, the card platform was not called", async () =>
        ExpectProblem(await CardCallAsync("lock", expired, "smoke.tester@acme.example", "CORP-1001", activeJwe), HttpStatusCode.Unauthorized, "Unauthorized")
        ?? await AuditCountIsAsync(ActiveCard, 1));

    await CheckAsync("Token for api://other-api: 401 Unauthorized, the card platform was not called", async () =>
        ExpectProblem(await CardCallAsync("lock", otherAudience, "smoke.tester@acme.example", "CORP-1001", activeJwe), HttpStatusCode.Unauthorized, "Unauthorized")
        ?? await AuditCountIsAsync(ActiveCard, 1));

    await CheckAsync("Development: /openapi/v1.json describes lock and unlock, /swagger opens, both without a token", async () =>
    {
        var document = await http.GetAsync($"{api}/openapi/v1.json");
        if (document.StatusCode != HttpStatusCode.OK)
            return $"/openapi/v1.json answered {(int)document.StatusCode}";

        using var body = JsonDocument.Parse(await document.Content.ReadAsStringAsync());
        var paths = body.RootElement.GetProperty("paths");
        if (!paths.TryGetProperty("/v1/cards/lock", out _) || !paths.TryGetProperty("/v1/cards/unlock", out _))
            return "the document doesn't describe both /v1/cards/lock and /v1/cards/unlock";

        var page = await http.GetAsync($"{api}/swagger/index.html");
        return page.StatusCode == HttpStatusCode.OK ? null : $"/swagger/index.html answered {(int)page.StatusCode}";
    });
}
catch (SetupException ex)
{
    Console.WriteLine();
    Console.WriteLine($"Setup problem: {ex.Message}");
    return 2;
}

Console.WriteLine();
Console.WriteLine($"{passed} passed, {failed} failed");
Console.WriteLine("Now look at the API's console output: none of these PANs should appear in it.");
return failed == 0 ? 0 : 1;

// ---- Helpers ----

async Task CheckAsync(string name, Func<Task<string?>> run)
{
    string? failure;
    try
    {
        failure = await run();
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
    {
        failure = $"{ex.GetType().Name}: {ex.Message}";
    }

    if (failure is null)
    {
        passed++;
        Console.WriteLine($"  PASS  {name}");
    }
    else
    {
        failed++;
        Console.WriteLine($"  FAIL  {name}");
        Console.WriteLine($"        {failure}");
    }
}

async Task<bool> IsUpAsync(string url)
{
    try
    {
        using var response = await http.GetAsync(url);
        return response.IsSuccessStatusCode;
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        return false;
    }
}

async Task PostAsync(string url)
{
    using var response = await http.PostAsync(url, content: null);
    if (!response.IsSuccessStatusCode)
        throw new SetupException($"POST {url} answered {(int)response.StatusCode}");
}

async Task<string> TokenAsync(string clientId, string clientSecret, string? scope = null, int? lifetimeSeconds = null)
{
    // Form encoding is done by the framework, so a value like "api://card-control/.default" can't be mangled.
    var form = new Dictionary<string, string>
    {
        ["grant_type"] = "client_credentials",
        ["client_id"] = clientId,
        ["client_secret"] = clientSecret,
        ["scope"] = scope ?? $"{Audience}/.default",
    };
    if (lifetimeSeconds is not null)
        form["lifetime_seconds"] = lifetimeSeconds.Value.ToString();

    using var response = await http.PostAsync($"{IdentityProvider}/oauth2/token", new FormUrlEncodedContent(form));
    if (!response.IsSuccessStatusCode)
        throw new SetupException($"the identity provider refused a token for {clientId}: {(int)response.StatusCode}");

    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    return body.RootElement.GetProperty("access_token").GetString()!;
}

// Encrypts as the partner does: with jwe-tool and the bank's public key.
async Task<string> EncryptAsync(string pan)
{
    var start = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = starter,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    foreach (var argument in new[] { "run", "tools/jwe-tool.cs", "--", "encrypt", "--key", publicKey.Replace('\\', '/'), pan })
        start.ArgumentList.Add(argument);

    using var process = Process.Start(start) ?? throw new SetupException("couldn't start jwe-tool");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();

    if (process.ExitCode != 0)
        throw new SetupException($"jwe-tool failed: {(await error).Trim()}");

    var jwe = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
    return jwe is not null && jwe.Count(c => c == '.') == 4 ? jwe : throw new SetupException("jwe-tool didn't print a compact JWE");
}

async Task<ApiResponse> CardCallAsync(string action, string token, string? initiatingUser, string corporateId, string encryptedPan)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, $"{api}/v1/cards/{action}");
    request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
    if (initiatingUser is not null)
        request.Headers.TryAddWithoutValidation("X-Initiating-User", initiatingUser);
    request.Content = new StringContent(JsonSerializer.Serialize(new { corporateId, encryptedPan }), Encoding.UTF8, "application/json");

    using var response = await http.SendAsync(request);
    return new ApiResponse(response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsStringAsync());
}

// Lock as CORP-1001 and expect the one answer for a card that isn't that corporate's. Its body is kept for comparison.
async Task<string?> ExpectCardNotFoundAsync(string token, string jwe)
{
    var response = await CardCallAsync("lock", token, "smoke.tester@acme.example", "CORP-1001", jwe);
    var problem = ExpectProblem(response, HttpStatusCode.NotFound, "CardNotFound");
    if (problem is not null)
        return problem;

    var body = JsonNode.Parse(response.Body)!.AsObject();
    body.Remove("traceId");
    notFoundBodies.Add(body.ToJsonString());
    return await AuditTotalIsAsync(auditBaseline);
}

// The total number of lock and unlock attempts the card platform has recorded, for every card.
async Task<int> AuditTotalAsync() =>
    JsonDocument.Parse(await http.GetStringAsync($"{CardPlatform}/admin/audit")).RootElement.GetArrayLength();

async Task<string?> AuditTotalIsAsync(int expected)
{
    var total = await AuditTotalAsync();
    return total == expected ? null : $"the card platform has {total} audit entries, expected {expected}: the request reached it";
}

// Failures the card platform stub injects into every /cards call. /admin/reset clears them, and so does the start of a run.
async Task SetCardPlatformFaultsAsync(double errorRate)
{
    using var response = await http.PutAsJsonAsync($"{CardPlatform}/admin/faults", new { latencyMs = 0, errorRate });
    if (!response.IsSuccessStatusCode)
        throw new InvalidOperationException($"PUT /admin/faults answered {(int)response.StatusCode}");
}

async Task<JsonElement[]> AuditAsync(string cardToken)
{
    var json = await http.GetStringAsync($"{CardPlatform}/cards/{cardToken}/audit");
    return JsonDocument.Parse(json).RootElement.EnumerateArray().ToArray();
}

// The newest audit entry is this action with this outcome, and carries the trimmed initiating user and the partner as channel.
async Task<string?> AuditEntryAsync(string cardToken, string action, string initiatingUser, string outcome = "Success")
{
    var entry = (await AuditAsync(cardToken)).LastOrDefault();
    if (entry.ValueKind != JsonValueKind.Object)
        return "the card platform has no audit entry for the card";

    string Get(string name) => entry.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
    return Get("action") == action && Get("outcome") == outcome && Get("initiatingUser") == initiatingUser && Get("channel") == "partner-app"
        ? null
        : $"audit entry is {entry.GetRawText()}, expected {action} / {outcome} / {initiatingUser} / partner-app";
}

async Task<string?> AuditCountIsAsync(string cardToken, int expected)
{
    var count = (await AuditAsync(cardToken)).Length;
    return count == expected ? null : $"the card has {count} audit entries, expected {expected}: the request reached the card platform";
}

string? ExpectProblem(ApiResponse response, HttpStatusCode status, string code)
{
    if (response.Status != status)
        return Unexpected(response);
    if (response.ContentType != "application/problem+json")
        return $"content type is {response.ContentType}, expected application/problem+json";

    using var body = JsonDocument.Parse(response.Body);
    return body.RootElement.TryGetProperty("code", out var actual) && actual.GetString() == code
        ? null
        : $"code is not {code}: {response.Body}";
}

string Unexpected(ApiResponse response) => $"unexpected {(int)response.Status}: {Truncate(response.Body)}";

static string Truncate(string text) => text.Length <= 300 ? text : text[..300] + "...";

// The repository root is the parent of the folder this file is in, wherever the script is run from.
static string RepoRoot([CallerFilePath] string scriptPath = "") =>
    Path.GetFullPath(Path.Combine(Path.GetDirectoryName(scriptPath)!, ".."));

record ApiResponse(HttpStatusCode Status, string? ContentType, string Body);

class SetupException(string message) : Exception(message);
