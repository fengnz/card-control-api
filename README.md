# Card Control API

A partner locks or unlocks a corporate card on behalf of one of its users. The API checks the partner's token and its
corporates, decrypts the card number (PAN) from a JWE, exchanges it for a card token, checks that the card belongs to the
corporate, and asks the card platform to change the card, passing the initiating user for its audit trail. C# / .NET 10,
ASP.NET Core minimal API, no storage.

[docs/design.md](docs/design.md) is the source of truth: the contract, error codes, security rules, acceptance criteria
(IDs such as ENT-03, carried by the tests as traits) and the decision log. This README is how to run it and what to
know before reading the code.

| Port | Service |
|---|---|
| 5090 | Mock identity provider (starter) |
| 5070 | Tokenisation stub (starter) |
| 5080 | Card platform stub (starter) |
| 5100 | This API |

## Run it

You need the **.NET 10 SDK** (`global.json` pins it). `jq` is only for the bash snippet below. Everything here was run on
macOS; Windows and Linux are not tested.

### One command

From the repository root:

```bash
dotnet run scripts/demo.cs
```

It builds, creates the bank's dev key pair in `starter/.dev-keys/` if it is missing, starts the identity provider, both
stubs and the API, then prints a token, the seed cards, the URLs, and what to try. Ctrl+C stops everything, and it
checks the API's log for card numbers on the way out. It stops with a message if one of the four ports is taken.

### By hand

What the script does, one terminal each. The first three run from `starter/` (as its README says), the API from the
repository root:

```bash
# Once: the bank's dev key pair, in starter/.dev-keys/
(cd starter && dotnet run tools/jwe-tool.cs -- keygen)

# Terminals 1-3, from starter/
dotnet run --project mock-identity-provider --urls http://localhost:5090
dotnet run --project tokenisation-stub --urls http://localhost:5070
dotnet run --project card-platform-stub --urls http://localhost:5080

# Terminal 4, from the repository root
dotnet run --project src/CardControl.Api --launch-profile http
```

The `http` profile sets `ASPNETCORE_ENVIRONMENT=Development`, so `appsettings.Development.json` points the API at the
local services and at the dev key, and Swagger UI is on. Nothing else needs configuring. In any other environment the
settings come from the environment, for example `CardPlatform__BaseUrl` (design [§6](docs/design.md#6-configuration)),
and the API refuses to start if one is missing or wrong.

## Try it in Swagger UI

1. Open <http://localhost:5100/swagger> (Development only).
2. Get a token and paste it into **Authorize**, without the word `Bearer`. The demo prints one; otherwise use the curl
   or PowerShell command below.
3. Make the `encryptedPan` the way the partner does, with the starter's jwe-tool, from the repository root:

   ```bash
   dotnet run starter/tools/jwe-tool.cs -- encrypt --key starter/.dev-keys/bank-dev-1.public.pem 4111111111111111
   ```

4. Open `POST /v1/cards/lock`, **Try it out**, and fill in:

   | Field | Value |
   |---|---|
   | `X-Initiating-User` (header) | `jane.smith@acme.example` |
   | `corporateId` | `CORP-1001` |
   | `encryptedPan` | the output of step 3 |

   The answer is `200` with `"status": "Locked"` and `"maskedPan": "411111******1111"`.

## A sample call

**curl** (bash, needs `jq`), from the repository root:

```bash
TOKEN=$(curl -s -X POST http://localhost:5090/oauth2/token \
  -d grant_type=client_credentials \
  -d client_id=partner-app \
  -d client_secret=dev-only-partner-app-secret \
  -d scope=api://card-control/.default | jq -r .access_token)

PAN_JWE=$(dotnet run starter/tools/jwe-tool.cs -- encrypt --key starter/.dev-keys/bank-dev-1.public.pem 4111111111111111)

curl -i -X POST http://localhost:5100/v1/cards/lock \
  -H "Authorization: Bearer $TOKEN" \
  -H 'X-Initiating-User: jane.smith@acme.example' \
  -H 'Content-Type: application/json' \
  -d "{\"corporateId\":\"CORP-1001\",\"encryptedPan\":\"$PAN_JWE\"}"
```

```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"status":"Locked","maskedPan":"411111******1111","updatedAt":"2026-12-04T10:33:32.851391+00:00"}
```

**PowerShell** (the token request is the starter's own snippet; PowerShell isn't installed on the machine this was
written on, so this one was not run):

```powershell
$TOKEN = (Invoke-RestMethod -Method Post -Uri http://localhost:5090/oauth2/token -Body @{
  grant_type    = 'client_credentials'
  client_id     = 'partner-app'
  client_secret = 'dev-only-partner-app-secret'
  scope         = 'api://card-control/.default'
}).access_token

$PAN_JWE = dotnet run starter/tools/jwe-tool.cs -- encrypt --key starter/.dev-keys/bank-dev-1.public.pem 4111111111111111

Invoke-RestMethod -Method Post -Uri http://localhost:5100/v1/cards/lock `
  -Headers @{ Authorization = "Bearer $TOKEN"; 'X-Initiating-User' = 'jane.smith@acme.example' } `
  -ContentType 'application/json' `
  -Body (@{ corporateId = 'CORP-1001'; encryptedPan = $PAN_JWE } | ConvertTo-Json)
```

An error status throws in `Invoke-RestMethod`; the Problem Details body is in `$_.ErrorDetails.Message`.

**A `.http` file:** [src/CardControl.Api/CardControl.Api.http](src/CardControl.Api/CardControl.Api.http) holds the same
calls, with the expected status above each one, for the REST Client extension in VS Code, Rider and Visual Studio.
Paste the jwe-tool output into `@jwe` and send the requests from the top.

### More to try

Each row was run against the demo and answered as shown. Encrypt the card number first, as above. A failure body is
Problem Details with a `code`, a `traceId` and never the card number.

| Card number | `corporateId` | Answer |
|---|---|---|
| 4111111111111111 (CORP-1001, Active) | `CORP-1001` | 200, `Locked`; the same again: 409 `CardAlreadyLocked`; then `unlock`: 200 |
| 4111111111111111 | `CORP-2002` | 404 `CardNotFound` (the partner may act for CORP-2002, but it isn't that corporate's card) |
| 4012888888881881 (CORP-2002, Active) | `CORP-2002` | 200 |
| 4000002500003155 (CORP-3003) | `CORP-3003` | 403 `CorporateNotEnabled` (nobody is enabled for it) |
| 4242424242424242 (CORP-1001, starts Locked) | `CORP-1001` | `lock`: 409 `CardAlreadyLocked`; `unlock`: 200 |
| 4000056655665556 (CORP-2002, Cancelled) | `CORP-2002` | 422 `CardCancelled` |
| 4000000000003220 (no corporate) | `CORP-1001` | 404 `CardNotFound`, the same answer as for an unknown card |
| 4111111111111112 (fails the Luhn check) | `CORP-1001` | 400 `InvalidPan` |
| anything, without `X-Initiating-User` | | 400 `InvalidRequest` |
| anything, without a token | | 401 `Unauthorized` |
| anything, with a `partner-readonly` token (no role) | | 403 `Forbidden` |

`curl -X POST http://localhost:5080/admin/reset` puts the seed cards back. The card platform's audit trail is at
<http://localhost:5080/admin/audit>: every attempt that reached it, with the initiating user and the channel
(`partner-app`, from the token, never from the request).

## Tests

```bash
dotnet test                      # from the repository root; no services, no keys, no network
dotnet run scripts/smoke.cs      # 15 end-to-end checks against running services; resets the stubs' data first
```

- **Unit** (`tests/CardControl.Api.UnitTests`, 649 tests): no host. Classes are tested alone with NSubstitute doubles for
  their interfaces. Named `Method_Scenario_Expected`.
- **Integration** (`tests/CardControl.Api.IntegrationTests`, 335 tests): the real API in `WebApplicationFactory`, with the
  downstream services faked at the `HttpMessageHandler`, or with the real starter stubs running in the test process.
  Tokens are signed with a test key, not by the mock identity provider.
- **Smoke** (`scripts/smoke.cs`): the whole system as separate processes, including the real identity provider and
  jwe-tool.
- Every acceptance criterion in design [§7.1](docs/design.md#71-acceptance-criteria) has tests carrying its ID
  (`[Trait("AC", "ENT-03")]`). Every Fakes and Stubs test that sends a card number also scans everything the API logged,
  at every level, and the response, for the number and its JWE (PAN-01).
- Coverage (lines, measured with coverlet): unit alone 71.2%, integration alone 95.8%, both 99.0% (98.6% of branches).
  The unit figure is low on purpose: host wiring is covered by the integration tests. I don't gate on 100%.
- Some tests were also checked by changing the code: for the `Pan` type, the leak scan, the key store and the exception
  handlers, bugs were injected one at a time and a named test had to fail each. That was a throwaway script and isn't in
  the repository (design [§9](docs/design.md#9-future-work) has it as a pipeline step with Stryker.NET).

## How the code is organised

```
src/CardControl.Api/
  Security/        JWT validation (issuer, audience, lifetime, role) and Security/Jwe/: the key store and the decryptor
  Entitlement/     the partner's corporates, and the card-belongs-to-the-corporate check
  Cards/           the request reader, CardActionService (the steps of design §3), and Pan
  Downstream/      the tokenisation and card platform clients, and DownstreamCaller: timeouts, one budget, one retry
  Endpoints/       the two routes and /healthz
  Errors/          Problem Details, the error codes, ApiException
  Documentation/   OpenAPI and Swagger UI, Development only
tests/             UnitTests, IntegrationTests, and Shared (code linked into both)
scripts/           demo.cs and smoke.cs
starter/           the starter kit, unchanged
```

The request flow is design [§3](docs/design.md#3-request-flow). What shapes the code:

- **A `Pan` that masks itself.** The decrypted card number is a `Pan` from the decryptor to the tokenisation client.
  Logging it, or a record that holds it, shows at most the last four digits, and it is revealed in exactly one place:
  the body of the tokenisation request ([§4.2](docs/design.md#42-pan-protection), D25).
- **Entitlement is enforced here,** not by the identity provider: the token's `azp` must be a configured partner, and
  `corporateId` one of its corporates, before the card number is even decrypted (D5). A card the corporate doesn't own
  is the same 404 as an unknown card (D3).
- **Downstream rules live in one place.** Timeouts per call (3 s tokenisation, 5 s card platform), a 10 s budget for the
  whole request, and one retry only for the two reads. Lock and unlock are never retried, because the API can't know
  whether a timed-out attempt was applied (D8, D23, [§5](docs/design.md#5-downstream-integration)).
- **Every injected class has an interface** and consumers take it (D24), so the order of the steps is a unit test.

## Assumptions

From design [§8](docs/design.md#8-assumptions-and-open-questions), where the open questions are too.

1. One partner today, `partner-app`, enabled for `CORP-1001` and `CORP-2002`; configuration is keyed by client ID, so
   more can be added.
2. `X-Initiating-User` is an opaque ID the authenticated partner asserts. The API checks its shape and can't verify it.
3. `corporateId` is an opaque, case-sensitive identifier.
4. The card platform is the source of truth for card state and for the audit trail, so the API never checks a card's
   status itself: a rejected lock still reaches the audit trail (D4).
5. TLS for partner traffic ends at the ingress, and service-to-service traffic is protected by the mesh's mTLS.
6. The partner can handle Problem Details, and the `code` values are part of the contract.
7. Each request is independent; the API has no storage.
8. The card token is an internal surrogate, not card data, so it is safe to log. It still isn't returned.
9. The initiating user is personal data. It is logged only in the security event of a request the API refuses itself,
   because nothing else records who tried; a request that reaches the card platform is in its audit trail and the
   API's log keeps no copy (D30). How long those logs are kept and who can read them is set where they are stored.
10. In production the identity provider is Entra ID, and the API's app registration asks for v2.0 access tokens
    (`api.requestedAccessTokenVersion: 2` in the app manifest, `accessTokenAcceptedVersion` in its older format).
    Those carry `azp`, and the API's client ID as `aud`; a v1.0 token is refused.
11. The partner puts the bank key's `kid` in every JWE header, as jwe-tool does, so a new key can be added before the
    old one is retired.

Open questions I'd put to the product owner: whether unlock needs stronger controls than lock; whether a repeated lock
should be 200 and not the 409 chosen here (it makes a retry after a 5xx safe); whether the initiating user is always an
email, or could be an opaque staff ID so that less personal data is kept; whether requests the API itself rejects
should also reach the card platform's audit trail; and whether partners need rate limits.

Three decisions a reviewer is likely to question: 409 and not 200 for a repeated lock ([§2](docs/design.md#2-api-contract));
the request is read by hand, with `ReadFromJsonAsync` and explicit rules, and not bound by the framework (D27); and
retries stay in the app while the mesh gets connection-level protection only (D28).

## Shortcuts, and what I'd do with more time

The full list is design [§9](docs/design.md#9-future-work). The main points:

- **Key handling.** The JWE private key is a file, as the starter provides it. In production it should be in Key Vault
  with unwrapping done there, and AKS Workload Identity. Replay protection for JWEs is not built. The partner
  authenticates with a client secret, the only kind the mock identity provider supports; in production it should be a
  certificate, required through the token's `azpacr` claim.
- **The PAN is a .NET string in memory** for the time the request takes. The `Pan` type keeps it out of logs and
  responses, but a string can't be wiped. Bytes, zeroed after use, with Key Vault unwrapping and no crash dumps, would
  shorten that, not remove it.
- **Operations.** No rate limiting, OpenTelemetry, container image, Helm chart or readiness probe. A circuit breaker and
  a limit on concurrent downstream calls belong in the mesh (D28); a retry budget and honouring a 429 would go in
  `DownstreamCaller`.
- **Tests.** A pipeline run on a test cluster (image, stubs, identity provider and mesh, then `smoke.cs` against it),
  with a coverage floor and Stryker.NET; contract tests against the real tokenisation API and card platform.
- **API description.** The OpenAPI document is generated from the code. Next: commit it as a snapshot and diff it in the
  pipeline (for example with `oasdiff`), and write it first if the API grows.
- **More operations** (status, cancel), and some hardening: a 16 KiB body limit, `Retry-After` on 503, stricter
  `corporateId` characters.

What is built has limits too:

- The leak scan finds a card number or JWE it was told about, or text shaped like one. A number that someone reversed,
  split or encoded would pass, and it can't see process memory or the stubs' own logs.
- That `Pan.Reveal()` has one caller in `src/` is a rule in `CLAUDE.md`, a review point and a test of the type's public
  surface, not something the compiler enforces.
- The mesh settings in D28 are documented and can't be tested here. Istio's default retries have changed between
  versions: from at least 1.10 to 1.23 they also retried a 503, which would send a lock twice, and 1.24 put that behind
  a flag. They need checking against the version in use ([§5](docs/design.md#5-downstream-integration)).
- A few interfaces have one implementation, because the rule is an interface for every injected class (D24).
- Only macOS was used.

### Changes to `starter/`

None. `git diff f194aee -- starter` is empty (`f194aee` is the commit that added the starter kit).

## Time spent

About 12 hours in total.

## How AI was used

I used Claude Code (Anthropic's CLI agent) throughout, and `CLAUDE.md` is the standing brief it worked from: the stack,
the rules about the PAN, the design principles, and the workflow.

- **Design first.** The design document came before the code, and the code follows it. When a decision changed, the
  design was changed in the same commit; the decision log (D1 to D30) is the trail.
- **One step at a time.** Each step of the delivery plan ([§10](docs/design.md#10-delivery-plan)) was planned in Claude
  Code's plan mode, and I approved the plan before it wrote any code. It then implemented the step, wrote the tests with
  their acceptance criteria IDs, and ran the result against the real stubs with `demo.cs` and `smoke.cs`. For the PAN
  handling and what followed it also broke its own code on purpose to see the tests fail. Commits were made when I
  asked for them, small, with history kept.
- **Questions I asked,** which changed the design: how much coverage the unit tests give and whether it should be 100%;
  why the framework's request binding and JSON handling aren't used; whether downstream throttling and resilience are
  needed, or left to the service mesh; whether the initiating user is personal data that shouldn't be logged. The
  answers became D27, D28 and D30 and the notes above.
- **What the checks found.** The scan for the PAN in every log entry found the HTTP client factory logging the whole
  exception of a failed downstream call, which can carry the number: its logging is switched off, so `DownstreamCaller`,
  which logs only the exception's type name, is the only writer (D26). A unit test for the key store found that a
  public key was accepted as the private one and failed only at the first request: the key must now prove it can
  unwrap a key at startup (D29).
