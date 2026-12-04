#:property PublishAot=false
#:property Nullable=enable
#:property ImplicitUsings=enable

// demo: starts everything the API talks to, and the API, so that it can be tried by hand in a browser.
//
//   dotnet run scripts/demo.cs
//
// It builds the solution and the mock identity provider, creates the bank's dev key if there isn't one, starts the
// identity provider (5090), the tokenisation stub (5070), the card platform stub (5080) and the API (5100), gets a
// token for the partner, and prints the URLs and the commands you need. Press Ctrl+C to stop everything.
//
// It never kills a process it didn't start: if one of the ports is already in use it says which and stops.
// The services' output goes to files, listed when it starts. On exit it checks the API's log for card numbers,
// encrypted card numbers and tokens (design section 7.4).
//
// Exit code: 0 after a normal stop, 1 if a service stopped by itself or the API log had something in it that must
// never be logged, 2 if it could not start. Only tested on macOS so far.
//
// To run the checks against what this starts: dotnet run scripts/smoke.cs (it resets the stubs' data first).

using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

const string IdentityProvider = "http://localhost:5090";
const string Audience = "api://card-control";
const string KeyName = "bank-dev-1";

var root = RepoRoot();
var starter = Path.Combine(root, "starter");
var logDirectory = Path.Combine(Path.GetTempPath(), $"card-control-demo-{DateTime.Now:yyyyMMdd-HHmmss}");
var starterKeys = Path.Combine(starter, ".dev-keys");

// The seed data from starter/README.md. These are well-known public test card numbers, not real cards.
var seedCards = new[]
{
    new SeedCard("4111111111111111", "ctok_8f3a1c2e9b7d4a01", "CORP-1001", "Active"),
    new SeedCard("4242424242424242", "ctok_2b9e7f4c1a6d3e02", "CORP-1001", "Locked"),
    new SeedCard("4012888888881881", "ctok_5d1c8a3f7e2b9c03", "CORP-2002", "Active"),
    new SeedCard("4000056655665556", "ctok_9e4b2d7a1c8f5e04", "CORP-2002", "Cancelled"),
    new SeedCard("4000002500003155", "ctok_3a7f9c1e5b2d8a05", "CORP-3003", "Active"),
    new SeedCard("4000000000003220", "ctok_7c2e5a9f3d1b6c06", "(none)", "Active"),
};
// Also checked for in the API log: the PAN of a card the card platform doesn't know (a valid number, see the README).
var panWatchList = seedCards.Select(card => card.Pan).Append("4000000000000002").ToArray();

var services = new[]
{
    new Service("identity provider", 5090, IdentityProvider, "identity-provider.log", starter,
        ["run", "--no-build", "--project", "mock-identity-provider", "--urls", IdentityProvider]),
    new Service("tokenisation stub", 5070, "http://localhost:5070", "tokenisation.log", starter,
        ["run", "--no-build", "--project", "tokenisation-stub", "--urls", "http://localhost:5070"]),
    new Service("card platform stub", 5080, "http://localhost:5080", "card-platform.log", starter,
        ["run", "--no-build", "--project", "card-platform-stub", "--urls", "http://localhost:5080"]),
    new Service("card control API", 5100, "http://localhost:5100", "api.log", root,
        ["run", "--no-build", "--project", Path.Combine("src", "CardControl.Api"), "--launch-profile", "http"]),
};
var api = services[^1];

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // let the clean-up below run
    stop.Cancel();
};
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
{
    context.Cancel = true;
    stop.Cancel();
});
AppDomain.CurrentDomain.ProcessExit += (_, _) => KillAll();

int code;
try
{
    code = await RunAsync();
}
catch (OperationCanceledException)
{
    Console.WriteLine();
    Console.WriteLine("Cancelled before everything was up.");
    code = 2;
}
finally
{
    await StopAllAsync();
}

if (File.Exists(api.LogPath))
    code = Math.Max(code, CheckApiLog());

return code;

// ---- The demo ----

async Task<int> RunAsync()
{
    Console.WriteLine("Building (the first time takes a little longer)...");
    foreach (var (label, project) in new[]
    {
        ("the solution", Path.Combine(root, "CardControl.sln")),
        ("the identity provider", Path.Combine(starter, "mock-identity-provider")),
    })
    {
        var build = await RunToEndAsync(root, "build", project, "--nologo", "-v", "q");
        if (build.ExitCode != 0)
        {
            Console.WriteLine($"  {label} didn't build:");
            Console.WriteLine(Indent(Tail(build.Output, 30)));
            return 2;
        }
    }

    // The API holds the private half, the partner encrypts with the public half (design section 4.2).
    if (!File.Exists(Path.Combine(starterKeys, $"{KeyName}.private.pem")) || !File.Exists(Path.Combine(starterKeys, $"{KeyName}.public.pem")))
    {
        Console.WriteLine("Creating the bank's dev key pair in starter/.dev-keys/ (git ignores that folder)...");
        var keygen = await RunToEndAsync(starter, "run", Path.Combine("tools", "jwe-tool.cs"), "--", "keygen");
        if (keygen.ExitCode != 0)
        {
            Console.WriteLine("  jwe-tool keygen failed:");
            Console.WriteLine(Indent(Tail(keygen.Output, 15)));
            Console.WriteLine("  If only one of the two key files exists, delete starter/.dev-keys/ and run this again.");
            return 2;
        }
    }

    var listening = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(endpoint => endpoint.Port).ToHashSet();
    var busy = services.Where(service => listening.Contains(service.Port)).ToList();
    if (busy.Count > 0)
    {
        foreach (var service in busy)
            Console.WriteLine($"Port {service.Port} ({service.Name}) is already in use.");
        Console.WriteLine("Something else is listening, perhaps an earlier demo or services started by hand. This script doesn't");
        Console.WriteLine("stop processes it didn't start: stop it, then run this again.");
        return 2;
    }

    Directory.CreateDirectory(logDirectory);
    Console.WriteLine();
    Console.WriteLine("Starting the services...");
    foreach (var service in services)
        Start(service);

    foreach (var service in services)
        if (!await WaitUntilHealthyAsync(service))
            return 2;

    var partner = await TokenAsync("partner-app", "dev-only-partner-app-secret");
    var readOnly = await TokenAsync("partner-readonly", "dev-only-partner-readonly-secret");

    PrintGuide(partner, readOnly);

    // Wait for Ctrl+C, or for a service that stops by itself.
    var finished = new TaskCompletionSource<Service?>();
    foreach (var service in services)
    {
        service.Process!.EnableRaisingEvents = true;
        service.Process.Exited += (_, _) => finished.TrySetResult(service);
    }
    using var cancelled = stop.Token.Register(() => finished.TrySetResult(null));

    var died = await finished.Task;
    if (died is not null)
    {
        // Ctrl+C reaches the services too, so one of them can be seen to stop just before this script hears about it.
        await Task.Delay(500);
        if (stop.IsCancellationRequested)
            died = null;
    }

    Console.WriteLine();
    if (died is null)
    {
        Console.WriteLine("Stopping...");
        return 0;
    }

    Console.WriteLine($"The {died.Name} stopped by itself. The end of its log ({died.LogPath}):");
    Console.WriteLine(Indent(Tail(ReadLog(died.LogPath), 15)));
    Console.WriteLine("Stopping the rest...");
    return 1;
}

void PrintGuide((string Token, DateTime Expires) partner, (string Token, DateTime Expires) readOnly)
{
    var jweCommand = $"dotnet run {Path.Combine("starter", "tools", "jwe-tool.cs")} -- encrypt --key {Path.Combine("starter", ".dev-keys", $"{KeyName}.public.pem")}";
    var activeCard = seedCards[0];

    Console.WriteLine();
    Console.WriteLine("Everything is up. Logs: " + logDirectory);
    Console.WriteLine();
    Console.WriteLine("1. Open Swagger UI");
    Console.WriteLine("     http://localhost:5100/swagger");
    Console.WriteLine($"   Click Authorize and paste this token (the token only, without the word Bearer). It works until {partner.Expires:HH:mm}.");
    Console.WriteLine();
    Console.WriteLine("     " + partner.Token);
    Console.WriteLine();
    Console.WriteLine("2. Encrypt a card number, as the partner does before it calls the API. From this repository's folder:");
    Console.WriteLine();
    Console.WriteLine($"     {jweCommand} {activeCard.Pan}");
    Console.WriteLine();
    Console.WriteLine("   It prints the encrypted card number: that is the encryptedPan to send. The seed cards (public test numbers):");
    Console.WriteLine();
    Console.WriteLine($"     {"card number",-17} {"card token",-23} {"corporate",-10} status");
    foreach (var card in seedCards)
        Console.WriteLine($"     {card.Pan,-17} {card.Token,-23} {card.Corporate,-10} {card.Status}");
    Console.WriteLine();
    Console.WriteLine("3. In Swagger UI, try POST /v1/cards/lock");
    Console.WriteLine("     X-Initiating-User   jane.smith@acme.example");
    Console.WriteLine("     corporateId         CORP-1001");
    Console.WriteLine("     encryptedPan        the output of step 2");
    Console.WriteLine($"   Card {activeCard.Pan} belongs to CORP-1001, so the answer is 200 with status Locked. Things to try next:");
    Console.WriteLine("     - the same card with corporateId CORP-2002             -> 404 CardNotFound (it isn't that corporate's card)");
    Console.WriteLine("     - card 4012888888881881 with CORP-2002                 -> 200 (the partner may act for CORP-2002 too)");
    Console.WriteLine("     - card 4000002500003155 with CORP-3003                 -> 403 CorporateNotEnabled (nobody is enabled for it)");
    Console.WriteLine("     - lock card 4242424242424242 (it starts Locked)        -> 409 CardAlreadyLocked, and the card platform's audit trail has the attempt");
    Console.WriteLine("     - POST /v1/cards/unlock for card 4242424242424242      -> 200, status Active (it starts Locked)");
    Console.WriteLine("     - lock card 4000056655665556 with CORP-2002            -> 422 CardCancelled (the card is cancelled)");
    Console.WriteLine("     - the token below, which has no role                   -> 403 Forbidden");
    Console.WriteLine();
    Console.WriteLine("     " + readOnly.Token);
    Console.WriteLine();
    Console.WriteLine("4. See what happened. These are plain GETs, so a browser can open them:");
    var links = new (string Url, string What)[]
    {
        ("http://localhost:5080/admin/audit", "every lock and unlock, with the initiating user and channel"),
        ($"http://localhost:5080/cards/{activeCard.Token}", "a card's state"),
        ($"http://localhost:5080/cards/{activeCard.Token}/audit", "one card's audit trail"),
        ("http://localhost:5080/admin/faults", "failures the card platform stub is set to inject"),
        ("http://localhost:5100/openapi/v1.json", "the API's OpenAPI document"),
        ($"{IdentityProvider}/.well-known/openid-configuration", "the identity provider's discovery document"),
        ($"{IdentityProvider}/jwks", "its signing keys"),
        ("http://localhost:5100/healthz", "is it up? (also on 5090, 5070 and 5080)"),
    };
    var width = links.Max(link => link.Url.Length);
    foreach (var (url, what) in links)
        Console.WriteLine($"     {url.PadRight(width)}   {what}");
    Console.WriteLine();
    Console.WriteLine("Also:");
    Console.WriteLine("  A new token (the token above lasts an hour). On Windows PowerShell use curl.exe:");
    Console.WriteLine($"     curl -s -X POST {IdentityProvider}/oauth2/token -d grant_type=client_credentials -d client_id=partner-app -d client_secret=dev-only-partner-app-secret -d scope={Audience}/.default");
    Console.WriteLine("  Back to the seed data and an empty audit trail (a browser can't send a POST):");
    Console.WriteLine("     curl -X POST http://localhost:5080/admin/reset && curl -X POST http://localhost:5070/admin/reset");
    Console.WriteLine("  Make the card platform fail every call (the API answers 503 DownstreamUnavailable), then stop it. latencyMs makes it slow instead; past 5 seconds the API answers 504:");
    Console.WriteLine("     curl -X PUT http://localhost:5080/admin/faults -H 'Content-Type: application/json' -d '{\"latencyMs\":0,\"errorRate\":1}'");
    Console.WriteLine("     curl -X PUT http://localhost:5080/admin/faults -H 'Content-Type: application/json' -d '{\"latencyMs\":0,\"errorRate\":0}'");
    Console.WriteLine("  Run the automated end-to-end checks against these services (they reset the data first):");
    Console.WriteLine("     dotnet run scripts/smoke.cs");
    Console.WriteLine();
    Console.WriteLine("Press Ctrl+C to stop everything.");
}

// ---- Starting and stopping ----

void Start(Service service)
{
    var info = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = service.WorkingDirectory,
        RedirectStandardInput = true, // not the terminal: a service has no use for the keyboard
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
    };
    foreach (var argument in service.Arguments)
        info.ArgumentList.Add(argument);

    service.LogPath = Path.Combine(logDirectory, service.LogFile);
    service.Log = new StreamWriter(new FileStream(service.LogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };

    var process = Process.Start(info) ?? throw new InvalidOperationException($"couldn't start the {service.Name}");
    DataReceivedEventHandler write = (_, e) =>
    {
        if (e.Data is null)
            return;
        lock (service)
            if (!service.Closed)
                service.Log?.WriteLine(e.Data);
    };
    process.OutputDataReceived += write;
    process.ErrorDataReceived += write;
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    process.StandardInput.Close();
    service.Process = process;
}

async Task<bool> WaitUntilHealthyAsync(Service service)
{
    var deadline = DateTime.UtcNow.AddSeconds(60);
    while (DateTime.UtcNow < deadline)
    {
        stop.Token.ThrowIfCancellationRequested();

        if (service.Process!.HasExited)
        {
            Console.WriteLine($"  DOWN  {service.Name} stopped with exit code {service.Process.ExitCode}. The end of its log ({service.LogPath}):");
            Console.WriteLine(Indent(Tail(ReadLog(service.LogPath), 15)));
            return false;
        }

        try
        {
            using var response = await http.GetAsync($"{service.Url}/healthz", stop.Token);
            if (response.IsSuccessStatusCode)
            {
                Console.WriteLine($"  ok    {service.Name,-20} {service.Url}");
                return true;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !stop.IsCancellationRequested))
        {
            // Not listening yet.
        }

        await Task.Delay(250, stop.Token);
    }

    Console.WriteLine($"  DOWN  {service.Name} didn't answer {service.Url}/healthz within 60 seconds. The end of its log ({service.LogPath}):");
    Console.WriteLine(Indent(Tail(ReadLog(service.LogPath), 15)));
    return false;
}

void KillAll()
{
    foreach (var service in services)
    {
        try
        {
            if (service.Process is { HasExited: false } process)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }
}

async Task StopAllAsync()
{
    var started = services.Where(service => service.Process is not null).ToList();
    if (started.Count == 0)
        return;

    KillAll();
    foreach (var service in started)
    {
        // WaitForExit() with no timeout also waits until the redirected output has been read to its end.
        await Task.Run(() => service.Process!.WaitForExit(10_000));
        lock (service)
        {
            service.Closed = true;
            service.Log?.Dispose();
        }
    }

    // Nothing may be left listening: a leftover process would block the next run.
    var stillListening = new List<int>();
    for (var attempt = 0; attempt < 20; attempt++)
    {
        var listening = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(endpoint => endpoint.Port).ToHashSet();
        stillListening = services.Where(service => listening.Contains(service.Port)).Select(service => service.Port).ToList();
        if (stillListening.Count == 0)
            break;
        await Task.Delay(250);
    }

    Console.WriteLine(stillListening.Count == 0
        ? $"Stopped everything. Ports {string.Join(", ", services.Select(service => service.Port))} are free again."
        : $"Warning: something is still listening on port {string.Join(", ", stillListening)}. Look for a leftover dotnet process.");
}

// ---- The API log ----

// Nothing the API logs may be a card number, an encrypted card number or a token (CLAUDE.md, design section 4.5).
// Reports the lines and what kind of thing was found, never the text itself.
int CheckApiLog()
{
    var lines = ReadLog(api.LogPath).Split('\n');
    var tokenShape = new Regex(@"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*\.[A-Za-z0-9_-]+");
    var findings = new List<string>();
    for (var i = 0; i < lines.Length; i++)
    {
        if (panWatchList.Any(pan => lines[i].Contains(pan, StringComparison.Ordinal)))
            findings.Add($"line {i + 1} has a card number from the seed data");
        if (tokenShape.IsMatch(lines[i]))
            findings.Add($"line {i + 1} has text shaped like a token or an encrypted card number");
    }

    var nonEmpty = lines.Count(line => line.Trim().Length > 0);
    if (findings.Count == 0)
    {
        Console.WriteLine(nonEmpty == 0
            ? $"The API log is empty, so there was nothing to check ({api.LogPath})."
            : $"API log ({api.LogPath}): {nonEmpty} lines, no card number, encrypted card number or token in them.");
        return 0;
    }

    Console.WriteLine($"WARNING, the API log ({api.LogPath}) has something in it that must never be logged:");
    foreach (var finding in findings.Take(20))
        Console.WriteLine("  " + finding);
    return 1;
}

// ---- Helpers ----

async Task<(string Token, DateTime Expires)> TokenAsync(string clientId, string clientSecret)
{
    // Form encoding is done by the framework, so a value like "api://card-control/.default" can't be mangled.
    var form = new Dictionary<string, string>
    {
        ["grant_type"] = "client_credentials",
        ["client_id"] = clientId,
        ["client_secret"] = clientSecret,
        ["scope"] = $"{Audience}/.default",
    };

    using var response = await http.PostAsync($"{IdentityProvider}/oauth2/token", new FormUrlEncodedContent(form), stop.Token);
    if (!response.IsSuccessStatusCode)
        throw new InvalidOperationException($"the identity provider refused a token for {clientId}: {(int)response.StatusCode}");

    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(stop.Token));
    var expiresIn = body.RootElement.GetProperty("expires_in").GetInt32();
    return (body.RootElement.GetProperty("access_token").GetString()!, DateTime.Now.AddSeconds(expiresIn));
}

// Runs "dotnet <arguments>" to the end and returns what it printed, for the steps whose output isn't wanted on screen.
static async Task<(int ExitCode, string Output)> RunToEndAsync(string workingDirectory, params string[] arguments)
{
    var info = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = workingDirectory,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    foreach (var argument in arguments)
        info.ArgumentList.Add(argument);

    using var process = Process.Start(info) ?? throw new InvalidOperationException("couldn't start dotnet");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    return (process.ExitCode, await output + await error);
}

// The log is being written by the service while it is read, so it is opened for sharing.
static string ReadLog(string path)
{
    if (!File.Exists(path))
        return "";

    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    using var reader = new StreamReader(stream);
    return reader.ReadToEnd();
}

static string Tail(string text, int lines) =>
    string.Join(Environment.NewLine, text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).TakeLast(lines));

static string Indent(string text) =>
    string.Join(Environment.NewLine, text.Split('\n').Select(line => "    " + line.TrimEnd('\r')));

// The repository root is the parent of the folder this file is in, wherever the script is run from.
static string RepoRoot([CallerFilePath] string scriptPath = "") =>
    Path.GetFullPath(Path.Combine(Path.GetDirectoryName(scriptPath)!, ".."));

record SeedCard(string Pan, string Token, string Corporate, string Status);

sealed class Service(string name, int port, string url, string logFile, string workingDirectory, string[] arguments)
{
    public string Name { get; } = name;

    public int Port { get; } = port;

    public string Url { get; } = url;

    public string LogFile { get; } = logFile;

    public string WorkingDirectory { get; } = workingDirectory;

    public string[] Arguments { get; } = arguments;

    public string LogPath { get; set; } = "";

    public Process? Process { get; set; }

    public StreamWriter? Log { get; set; }

    public bool Closed { get; set; }
}
