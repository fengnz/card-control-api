# Card Control API – Design

**Status:** As built (every step in §10 is done) · **Last updated:** 2026-12-05

**How to read this.** For a first pass: the contract (§2), the request flow (§3), security (§4) and the acceptance criteria (§7.1). §5 covers the downstream services: error mapping, timeouts and retries. The decision log (§11) is reference; the other sections cite its entries as D1 to D31.

## 1. Scope

The first slice of the bank's partner-facing Card Control API: an external partner locks or unlocks a corporate card on behalf of one of its users.

- **In scope:** lock and unlock endpoints, partner authentication and authorisation, PAN decryption, entitlement, passing the initiating user to the card platform's audit trail, automated tests.
- **Out of scope:** other card operations (status, cancel), storage in this API, rate limiting, deployment manifests (see §9).
- The starter kit (mock identity provider, tokenisation stub, card platform stub, jwe-tool) lives unchanged in `starter/`, as its README asks. This API and its tests live alongside it in `src/` and `tests/`.
- **Downstream** means a service this API calls, as the request flows on from the partner: the tokenisation API and the card platform. It never means the partner.

## 2. API contract

| Method | Path | Access | Purpose |
|---|---|---|---|
| `POST` | `/v1/cards/lock` | Bearer token with `CardControl.Write` | Lock a card |
| `POST` | `/v1/cards/unlock` | Bearer token with `CardControl.Write` | Unlock a card |
| `GET` | `/healthz` | Anonymous | Liveness probe |
| `GET` | `/openapi/v1.json` | Anonymous, Development only | OpenAPI description of this API |
| `GET` | `/swagger` | Anonymous, Development only | Swagger UI, for trying the API by hand |

### Request

```http
POST /v1/cards/lock
Authorization: Bearer <access token>
X-Initiating-User: jane.smith@acme.example
Content-Type: application/json

{ "corporateId": "CORP-1001", "encryptedPan": "<compact JWE>" }
```

| Input | Rules |
|---|---|
| `X-Initiating-User` header | Required, exactly once; trimmed; 1–128 characters; no control characters |
| `corporateId` | Required, not blank; at most 64 characters; no control characters (a rejected value is logged, §4.7); compared exactly (ordinal), so it is not trimmed |
| `encryptedPan` | Required, not empty; compact JWE; at most 2,048 characters |
| Body | JSON object (`Content-Type: application/json`); unknown fields are ignored. Malformed JSON, a wrong field type or another content type is `InvalidRequest` in the error shape below, not the framework's default |

The encrypted PAN goes in the body, never in the URL, because URLs end up in access logs. A request with more than one `X-Initiating-User` header is rejected: ASP.NET Core would otherwise join the values (`alice,bob`) and that string would reach the audit trail.

### Success: `200 OK`

```json
{ "status": "Locked", "maskedPan": "411111******1111", "updatedAt": "2026-12-03T08:15:00+00:00" }
```

The card token and cardholder name are deliberately not returned. The partner doesn't need them, and the card token is an internal identifier.

### Errors

Every error, including 401 and 403, is an RFC 9457 Problem Details object with a machine-readable `code` and a `traceId`, matching the style of the downstream services:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5",
  "title": "Card not found",
  "status": 404,
  "code": "CardNotFound",
  "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01"
}
```

| Status | `code` | When |
|---|---|---|
| 400 | `InvalidRequest` | A header or body field is missing or invalid. The `detail` names the field or rule that failed, never the value |
| 400 | `InvalidEncryptedPan` | The JWE can't be decrypted (one response for every cause) |
| 400 | `InvalidPan` | The decrypted value isn't a valid card number |
| 401 | `Unauthorized` | Token missing, invalid, expired or issued for another audience |
| 403 | `Forbidden` | Token doesn't carry `CardControl.Write`, or has no `azp` to identify the partner |
| 403 | `CorporateNotEnabled` | The corporate isn't enabled for this partner |
| 404 | `CardNotFound` | Unknown card, another corporate's card, or a card with no corporate |
| 409 | `CardAlreadyLocked` | Lock requested on a locked card |
| 409 | `CardNotLocked` | Unlock requested on a card that isn't locked |
| 422 | `CardCancelled` | Any change to a cancelled card |
| 500 | `InternalError` | Unexpected failure in this API |
| 502 | `DownstreamError` | A downstream service returned something unexpected |
| 503 | `DownstreamUnavailable` | A downstream service is unavailable |
| 504 | `DownstreamTimeout` | A downstream service didn't respond in time. For lock and unlock, the outcome is unknown |

A repeated lock or unlock returns 409, not 200 (see the open questions in §8). This makes retries safe for the partner: after a 5xx, a retry either succeeds or returns 409, which means the card is already in the requested state.

### OpenAPI and Swagger UI

While the service runs in the Development environment, `/swagger` opens Swagger UI and `/openapi/v1.json` is the OpenAPI document behind it. In every other environment neither route is mapped: with a valid token they answer 404, and without one 401, like any route that doesn't exist (§4.1, D16). The document describes `lock` and `unlock`: the `X-Initiating-User` header, the request body, the success body, the error responses as Problem Details, and a bearer scheme, so the **Authorize** button sends a token. Every error in the table above is listed, as Problem Details.

To try a call: get a token from the mock identity provider and paste it into **Authorize**, make the `encryptedPan` with jwe-tool (the field's description says how), then use **Try it out**. `/healthz` is left out of the document.

## 3. Request flow

Lock is shown; unlock differs only in the final call.

```mermaid
sequenceDiagram
    autonumber
    participant P as Partner
    participant A as Card Control API
    participant T as Tokenisation API
    participant C as Card platform
    P->>A: POST /v1/cards/lock (token, X-Initiating-User, corporateId, encryptedPan)
    A->>A: Check token, role, input and allow-list
    A->>A: Decrypt JWE to PAN
    A->>T: POST /tokens (PAN)
    T-->>A: cardToken
    A->>C: GET /cards/{cardToken}
    C-->>A: Card (corporateId, status)
    A->>A: Ownership check
    A->>C: POST /cards/{cardToken}/lock (initiatingUser, channel)
    C-->>A: Updated card, or 409 / 422
    A-->>P: 200 card summary, or Problem Details
```

1. **Authenticate and authorise** (framework): validate the token and require `CardControl.Write`.
2. **Validate input** against the rules in §2 → 400 `InvalidRequest`. The request is read by hand and not bound by the framework (D27).
3. **Check the allow-list:** the partner (the token's `azp`) must be configured, and `corporateId` must be one of its enabled corporates → 403 `CorporateNotEnabled`. This runs before decryption and before any downstream call, because it's cheap and needs no card data.
4. **Decrypt the JWE** → 400 `InvalidEncryptedPan` on any failure.
5. **Check the PAN format:** 12–19 ASCII digits → 400 `InvalidPan`. The value is used exactly as decrypted: nothing is trimmed, and spaces or dashes are not removed. Whatever decrypts but isn't such a number, including bytes that aren't valid UTF-8, is `InvalidPan`, not `InvalidEncryptedPan` (D22). The Luhn check is left to the tokenisation API, whose refusal is the same 400 `InvalidPan` (§5).
6. **Tokenise** the PAN. The PAN isn't used after this step.
7. **Get the card and check ownership:** the card's `corporateId` must equal the requested `corporateId`. A card with no corporate never matches → 404 `CardNotFound`.
8. **Lock or unlock,** sending `initiatingUser` (from the header) and `channel` (the token's `azp`). The card platform decides whether the change is allowed; the API maps its response (§5).

The API never checks the card's status itself. If it rejected "already locked" or "cancelled" on its own, those attempts would never reach the card platform's audit trail.

## 4. Security

### 4.1 Authentication and authorisation

- JWT bearer authentication using the identity provider's discovery document. Signing keys come from its JWKS and refresh automatically (the mock identity provider creates a new key every time it starts).
- Checked: signature (RS256 only), issuer, audience `api://card-control`, expiry and not-before, with a **clock skew of 30 seconds**. The default of 5 minutes would accept tokens up to 5 minutes after they expire.
- `CardControl.Write` (from the `roles` claim) is required by the **fallback authorisation policy**, so every endpoint is protected unless it's explicitly marked anonymous. Only `/healthz` is, plus the OpenAPI document in Development, where it is mapped (§2). Swagger UI is middleware, so it is placed before authorisation: the fallback policy would otherwise answer 401 for its files. It is also Development only. For the same reason, a request for a route that doesn't exist gets 401 without a token, not 404.
- `RequireHttpsMetadata` is turned off only in Development, because the mock identity provider uses plain HTTP.
- Missing or invalid token → 401. Valid token without the role, or without the `azp` claim that identifies the partner → 403.

### 4.2 PAN protection

**Decryption rules** (compact JWE, RFC 7516):

- Exactly five parts, each strictly base64url: no `=` padding, no white space, nothing outside the alphabet (.NET's decoder accepts the first two, so the API checks the characters itself, D21). The protected header must be a JSON object with `alg` = `RSA-OAEP-256`, `enc` = `A256GCM` and a `kid` string that matches a configured key. Headers containing `zip` or `crit` are rejected, whatever their value: the API doesn't decompress, and understands no critical extension.
- The decrypted content key must be 32 bytes, the IV 12 bytes and the tag 16 bytes. The additional authenticated data is the encoded protected header exactly as received.
- Every failure of the JWE itself returns the same 400 `InvalidEncryptedPan` with no detail, so error responses can't be used to probe the key. What was inside is a different question: once the tag has authenticated the content, a value that isn't a card number is 400 `InvalidPan` (§3 step 5, D22).
- Implemented with .NET's `RSA` (OAEP with SHA-256) and `AesGcm` (decision D2).

**Handling the PAN:**

- The decrypted PAN is held in a `Pan` type from the decryption to the tokenisation call. Its `ToString()` returns only a masked value (`************1111`: stars and the last four digits), so logging the object, formatting it into a string, or logging a record that contains it can't reveal the number (PAN-02). `Pan` holds whatever the JWE decrypted to and doesn't promise that it is a card number, because the decryptor leaves that to `PanFormat` (D22); a value that fails the format shows no digit at all (`[not a card number]`), so a partner's mistake isn't logged either, not even its tail.
- The number comes out of a `Pan` in one way, the method `Reveal()`, and the only caller is the tokenisation client, which writes it into the body of its request with a private JSON converter. `Pan` has no property, no conversion to `string` and isn't `IFormattable`, so a serialiser or logger that walks the public properties finds nothing: serialising a record that holds a `Pan` writes `{}`. A unit test checks that surface, so adding a `Value` property fails it (D25).
- `CardActionInput` leaves the JWE out of its printed form, for the same reason.
- The PAN is never parsed as a number: .NET puts the input value into number-parsing exception messages, which end up in logs.
- It's never logged, returned or stored; it's only sent to the tokenisation API, at its configured address: a redirect isn't followed (§5).
- The content key and decrypted bytes are wiped with `CryptographicOperations.ZeroMemory` as soon as they've been used, as the starter's jwe-tool does. The PAN string itself can't be wiped in .NET, so it's kept only until the tokenisation call.
- No request or response bodies are logged, and IdentityModel's `ShowPII` stays off.

**Keys** are looked up by `kid`, so a new key can be added before an old one is retired. At startup each key must be a usable private key of at least 2048 bits. A key that can't undo its own encryption is refused, so a public key configured by mistake stops the app and doesn't turn every request into an `InvalidEncryptedPan`. Locally the private key is the PEM file that jwe-tool creates in `starter/.dev-keys/` (ignored by git). In production it would live in Azure Key Vault, ideally with Key Vault unwrapping the content key (RSA-OAEP-256) so the private key never leaves it.

### 4.3 Entitlement

- Each partner (identified by `azp`) has a configured list of enabled corporates: `partner-app` → `CORP-1001`, `CORP-2002`. A client with the role but no partner entry gets 403 `CorporateNotEnabled`, the same answer as for a corporate that isn't enabled, so the response doesn't say which it was. Partner and corporate IDs are compared exactly.
- Ownership: the card's `corporateId`, as returned by the card platform, must equal the requested `corporateId`. Both checks are needed; the allow-list alone would let a partner act on any card by naming one of its enabled corporates.
- Unknown cards, other corporates' cards and cards with no corporate all get the same 404, so the API can't be used to find out which card numbers belong to the bank.

### 4.4 Audit

- Every lock and unlock call to the card platform includes `initiatingUser` (from `X-Initiating-User`) and `channel` (the token's `azp`).
- The card platform is the system of record and records every attempt it receives, including rejected ones. It doesn't record its own 400s or injected 503s, so the API validates the initiating user before calling it.
- Requests the API rejects itself (validation, decryption, the card number checks, the allow-list, the ownership check) never reach the card platform, so the API logs each one as a security event: a Warning with event ID 1001 `RequestRejected`, the partner, the reason (the error code and, for validation, the rule), the corporate, the initiating user, and the trace ID that is also in the error response. The corporate and the initiating user are logged only once they have passed validation, so a caller can't forge a log line with them; before that they appear as `-`. Never the PAN, the JWE or a value that failed validation. The initiating user is personal data, and this entry is the only place it is logged (§4.5, D30).
- Failures that come from a downstream service aren't security events of this kind: the card platform records its own decisions (409, 422) in its audit trail. The one exception is the tokenisation API refusing the number (`InvalidPan`): nothing records that, so it is logged like the API's own format check (D22). Authentication and role failures (401, and 403 `Forbidden`) happen before this code runs and aren't covered by it.
- Reading the card for the ownership check (`GET /cards/{cardToken}`) isn't recorded by the card platform, so a request that fails the check leaves nothing in its audit trail.

### 4.5 Logging

| Logged | Never logged |
|---|---|
| Trace ID, partner, corporate ID, card token, action, outcome, downstream status and recognised error code. The initiating user, only in the security event of a request the API refuses itself (§4.4) | PAN, JWE, access token, request and response bodies (ours and the downstream services'), unrecognised downstream error codes. The initiating user of a request that reached the card platform |

The initiating user is personal data: an email address names a person, and an opaque staff ID still identifies one to the partner that issued it. Unlike the PAN it isn't banned from logs, but it is logged only where it has a purpose. A request the API refuses itself never reaches the card platform, so its security event is the only record of who tried; without the user, a run of refusals could be traced to the partner but not to the person. A request that reaches the card platform is in its audit trail, the system of record, which already holds who, when and through which channel. The success log has the card token, so the action and the time find that entry, and the API's logs don't keep a second copy. `CardActionInput` leaves the user out of its `ToString()` for the same reason (D30, AUD-03).

### 4.6 Transport

- Partner → API: TLS, ending at the AKS ingress or API gateway. Locally the API can serve HTTPS with the ASP.NET Core development certificate. There's no HTTP-to-HTTPS redirect: by the time a redirect is sent, the token has already gone over plain HTTP.
- API → downstream services and identity provider: plain HTTP locally, as provided by the starter kit. In production the service mesh provides mTLS, and Entra ID uses HTTPS.
- Certificate validation is never turned off.

### 4.7 Threats and mitigations

| Threat | Mitigation |
|---|---|
| Forged, expired or misdirected token | Signature checked against the JWKS (RS256 only); issuer, audience and expiry checks; 30-second skew |
| Client without the role | Fallback policy → 403 |
| A leaked partner client secret | Accepted for v1: the starter's identity provider supports only secrets. Whoever holds it can act only for the partner's corporates and on cards whose numbers they know. They can also put any name in `X-Initiating-User`, so the audit trail would record someone who did nothing (§8, assumption 2). Every request the API refuses is logged with the partner (§4.4). Future: a certificate credential (§9) |
| The API's contract and a call-it-from-a-page tool open to anyone | OpenAPI and Swagger UI are mapped only in Development (DOC-02) |
| Partner acts on another corporate's card | Per-partner allow-list plus ownership check |
| Finding out which card numbers exist | Same 404 for unknown, not-yours and no-corporate cards |
| PAN leaks into logs or errors | `Pan` type, no body logging (including downstream responses), generic error details, log-scan test |
| A misconfigured tokeniser, ingress or proxy redirects the tokenisation call, and the PAN goes with it | The downstream clients don't follow redirects; a 3xx is a 502 (DS-10, D31) |
| Tampered JWE or substituted algorithm | Strict `alg`/`enc`/`kid` checks, AES-GCM tag check, one generic 400 |
| Abusing the cost of RSA decryption | Authenticate and check the allow-list before decrypting; cap the JWE length |
| Log injection through `X-Initiating-User` | Reject control characters; structured logging only |
| Replay of a captured request | Accepted for v1: lock and unlock only set a state, and TLS plus short token lifetimes limit exposure. Future: nonce or `jti` checks |
| The card moves to another corporate between the ownership check and the lock | Accepted for v1: reassignment is rare and the window is very short. A conditional lock on the card platform would close it |

## 5. Downstream integration

| Call | Downstream result | API response |
|---|---|---|
| `POST /tokens` | 200 | Continue |
| `POST /tokens` | 400 `InvalidPan` | 400 `InvalidPan` |
| `GET /cards/{cardToken}` | 200 and the corporate matches | Continue |
| `GET /cards/{cardToken}` | 200 with another or no corporate, or 404 | 404 `CardNotFound` |
| `POST /cards/{cardToken}/lock` or `/unlock` | 200 | 200 with the card summary |
| `POST /cards/{cardToken}/lock` or `/unlock` | 404 `CardNotFound`, 409 `CardAlreadyLocked` or `CardNotLocked`, 422 `CardCancelled` | Same status and `code`, with this API's own fixed title |
| `POST /cards/{cardToken}/lock` or `/unlock` | 400 `InvalidRequest` | 500 `InternalError`: the API validates input first, so this is a bug. Logged as an Error with the status and code |
| Any | 503 or connection failure | 503 `DownstreamUnavailable` |
| Any | Timeout | 504 `DownstreamTimeout` |
| Any | Any other or unreadable response | 502 `DownstreamError` |

A status counts only together with its code. A 409 with `CardCancelled`, a 404 or 422 with no code, or a 403 are answers the API doesn't know, so they are a 502 like any other unexpected answer. The card platform records its own 404, 409 and 422 in its audit trail, so none of them is a security event of this API (§4.4). A 404 on the change, after the read found the card, means the card was removed in between; the partner gets the same `CardNotFound`.

Downstream error bodies are never passed through to the partner or written to logs. Only the status and a recognised `code` are logged; any other code is logged as `Unrecognised`. The tokenisation API is the one service that receives the PAN, so an error that echoed it must not reach the logs.

**Timeouts and retries**

- Each attempt has a timeout from configuration (tokenisation 3 s, card platform 5 s), and all downstream calls for one partner request share an overall budget of 10 s, which starts when the first downstream call does. The `HttpClient` default of 100 s is far too long, and the card platform's fault injection can add up to 120 s. A timeout covers reading the answer as well as getting it, and an attempt never outlives the budget.
- Only idempotent calls are retried: `POST /tokens` (the same PAN always gets the same token) and `GET /cards/{cardToken}`. At most one retry, after `Downstream:RetryDelay` (200 ms), on a 503, a timeout or a connection failure. Any other answer, a 500 included, is not retried: it is either a real answer or not one a second try would change. If the budget runs out during the pause or the second attempt, the answer is 504 and there is no further attempt.
- **Lock and unlock are never retried automatically.** In general the API can't tell whether a timed-out attempt was applied, and every attempt adds an audit entry. (The stub injects its faults before applying a change, but a real platform gives no such guarantee.) The partner can retry instead (§2). So a 504 for a lock or unlock says that the outcome is unknown and that repeating the request is safe, because it either succeeds or returns 409.
- A partner who disconnects ends the downstream calls and isn't logged as a timeout: a cancellation by the caller is told apart from the budget running out.
- A 2xx answer must be JSON with the fields this API needs. One that isn't is a 502, not a retry. An error body is read only if it is JSON and at most 64 KiB, and only for its `code`; only a code on the call's list of known codes is looked at, and the rest are treated as no code.
- Redirects aren't followed. On a 307 or 308, .NET would send the same request again, body included, to whatever `Location` names, and the body of the tokenisation request is the PAN. A 3xx is an answer the API doesn't know, so it is a 502, not retried (DS-10, D31).

**In a service mesh.** The retries, timeouts and budget above stay in the application (D28). Only the app knows that tokenisation and the card read may be repeated and that lock and unlock may not, the budget is shared by three calls, and the errors have to be this API's own. The mesh is asked for what is about connections: mTLS, connection pool limits and circuit breaking by outlier detection. Retries must not multiply, so the mesh's own retries for the tokenisation API and the card platform are turned off or limited to failures that never reached the service. A mesh that retried a lock would send it twice (DS-02) and write two audit entries. Istio's default, for a route with no retry policy of its own, is two retries ([Istio docs](https://istio.io/latest/docs/concepts/traffic-management/#retries)), and the default policy has no condition on the method, so a POST is retried like a GET. What it retries has changed between versions. From at least 1.10 to 1.23 the default also retried a 503 answer ([1.10](https://github.com/istio/istio/blob/release-1.10/pilot/pkg/networking/core/v1alpha3/route/retry/retry.go), [1.23](https://github.com/istio/istio/blob/release-1.23/pilot/pkg/networking/core/route/retry/retry.go)), which would send a lock twice. 1.24 put that behind a feature flag, `Exclude503FromDefaultRetries` in the [source](https://github.com/istio/istio/blob/release-1.24/pilot/pkg/networking/core/route/retry/retry.go), and the current source has dropped it: a plain HTTP call is retried only after a connection failure or a refused stream, neither of which reached the service ([source](https://github.com/istio/istio/blob/master/pilot/pkg/networking/core/route/retry/retry.go)). So the version in use has to be checked, and from 1.24 that flag too; it is deployment configuration that no test here can see.

**What is logged.** Each failed attempt is one entry with the service, the call, the attempt number, the outcome, the status and the recognised code. It is a Warning for a 503, a timeout, a connection failure and an answer the API doesn't know, Information for an answer it does know (409, 422 and the 404s) and Error where the answer means this API did something wrong (the card platform's 400). For a connection failure only the exception's type name is logged, never its message or the address in it. The HTTP client factory's own request logging is switched off for the two clients (`RemoveAllLoggers`): it writes the address and, for a failed request, the whole exception with its message at Information, which is exactly what this rule keeps out (D26).

## 6. Configuration

Environment variables override the settings files. The variable name is the key with `:` replaced by `__`, for example `CardPlatform__BaseUrl`. All settings are validated at startup, so a missing or malformed value stops the app instead of failing the first request. Downstream URLs and partners aren't set in the base settings file, so a production deployment that's missing one fails at startup instead of calling `localhost` or refusing every request.

| Key | Local (Development) | Production (AKS) |
|---|---|---|
| `Authentication:Authority` | `http://localhost:5090` | Entra ID: `https://login.microsoftonline.com/{tenant}/v2.0` |
| `Authentication:Audience` | `api://card-control` | The API's client ID, a GUID: Entra ID puts it in the `aud` of a v2.0 token, where the mock puts the App ID URI (§8) |
| `Authentication:ClockSkew` | `00:00:30` | `00:00:30` |
| `Tokenisation:BaseUrl` | `http://localhost:5070/` | In-cluster service URL |
| `Tokenisation:Timeout` | `00:00:03` | `00:00:03` |
| `CardPlatform:BaseUrl` | `http://localhost:5080/` | In-cluster service URL |
| `CardPlatform:Timeout` | `00:00:05` | `00:00:05` |
| `Downstream:RequestBudget` | `00:00:10` | `00:00:10` |
| `Downstream:RetryDelay` | `00:00:00.200` | `00:00:00.200` |
| `Partners:0:ClientId` | `partner-app` | Per partner: its app's client ID, the token's `azp` |
| `Partners:0:AllowedCorporates` | `CORP-1001`, `CORP-2002` | Per partner |
| `Jwe:Keys:0:Kid` | `bank-dev-1` | Current key ID |
| `Jwe:Keys:0:PrivateKeyPath` | `../../starter/.dev-keys/bank-dev-1.private.pem` | Replaced by Key Vault (§4.2) |

The timeouts, the budget and the retry delay have these values as defaults in code, so the settings file needn't repeat them; the tests set the retry delay to zero. Each timeout and the budget must be above zero and at most 2 minutes, and the retry delay from zero to 10 seconds.

Base URLs must end with `/`, and request paths must not start with `/`. Otherwise part of the base path is silently dropped when the two are combined.

Relative file paths are resolved against the API's content root. Under `dotnet run --project src/CardControl.Api`, that's the project folder, so the local key path points back to the key jwe-tool created in `starter/`.

## 7. Testing and acceptance criteria

| Layer | Covers | How |
|---|---|---|
| Unit | JWE decryption, PAN rules, entitlement, input rules, settings validation, timeouts, retries and the request budget of downstream calls, error mapping, the order of the steps in §3, the calls the two clients describe, the endpoint handler, `Pan` masking, the leak scan itself and what the service logs and throws for each outcome | xUnit, in `tests/CardControl.Api.UnitTests`: no host, no network, and a reference to the API project only. NSubstitute doubles the API's interfaces (D24) |
| Integration with the real stubs | Main flows: success, entitlement with the seed cards, the audit trail, the card platform's 404, 409 and 422, injected 503s | In `tests/CardControl.Api.IntegrationTests`. `WebApplicationFactory` hosts the API and both stubs in the test process; the API's HTTP clients are routed to the stubs' in-memory servers. Every request is scanned for a leaked PAN (§7.2) |
| Integration with fakes | What the stubs can't produce precisely: timeouts, unexpected or unreadable responses, a 400 from the card platform, retries | The same project. A fake `HttpMessageHandler`. Every request is scanned for a leaked PAN (§7.2) |
| Smoke | The whole system as separate processes, including the real identity provider and jwe-tool | `dotnet run scripts/smoke.cs` against the running services (§7.3); not part of `dotnet test` |

The unit tests check a rule at its edges (every length limit, every bad character); the integration tests check that the pieces work together. Five helpers that both projects need (`TestJwe`, `TestJweKeys`, `TestLogCapture`, `BadJwe` and `LeakScan`) live in `tests/Shared/` and are compiled into both (D18).

Integration tests use tokens signed with a test key instead of the mock identity provider, generate their own JWE keys, and scan logs with `TestLogCapture`. So `dotnet test` needs no running services, no `.dev-keys/` and no network access.

The in-memory connection to a stub is wrapped so that a call the API has cancelled, for example on a timeout, gives no response, as a real connection the client has closed wouldn't. Without it the in-memory server answers a cancelled request with a 499 that races with the cancellation, and a timeout can look like an unexpected answer.

To host the stubs, the test project references `starter/tokenisation-stub` and `starter/card-platform-stub` with an alias (for example `Aliases="CardPlatformStub"`), because each stub declares `Program` and its other public types in the global namespace. Every test gets fresh stub instances, so the seed data starts clean, and fault injection uses the card platform's own `PUT /admin/faults`. The starter kit itself isn't modified.

### 7.1 Acceptance criteria

Each criterion is one testable statement, and every criterion has at least one automated test that carries its ID (§7.2). **Layer** says where the test runs: **Unit** (no host), **Stubs** (the API plus the real tokenisation and card platform stubs, in the test process) or **Fakes** (the API with a fake `HttpMessageHandler`). Where a criterion names two layers, each has tests for it: the unit tests check the rule at its edges, the other layer checks that it is applied. Card numbers refer to the seed cards in §7.3.

| ID | Given / when | Then | Layer |
|---|---|---|---|
| AUTH-01 | No `Authorization` header | 401 `Unauthorized` with `WWW-Authenticate: Bearer`; no downstream call | Fakes |
| AUTH-02 | Token signed with an unknown key, or with an `alg` other than RS256 (including `none`) | 401 `Unauthorized`; no downstream call | Fakes |
| AUTH-03 | Token with the wrong issuer, or for audience `api://other-api` | 401 `Unauthorized` | Fakes |
| AUTH-04 | Token that expired 60 seconds ago | 401 `Unauthorized` | Fakes |
| AUTH-05 | Token that expired 10 seconds ago (inside the 30-second skew) | Accepted; the request succeeds | Fakes |
| AUTH-06 | Valid token without `CardControl.Write` | 403 `Forbidden`; no downstream call | Fakes |
| AUTH-07 | Valid token with the role but no `azp` | 403 `Forbidden`; no downstream call | Fakes |
| AUTH-08 | `GET /healthz` with no token | 200 | Fakes |
| IN-01 | `X-Initiating-User` missing, empty after trimming, longer than 128 characters, or containing a control character | 400 `InvalidRequest`; no downstream call | Fakes, Unit |
| IN-02 | `X-Initiating-User` sent twice | 400 `InvalidRequest`; no downstream call | Fakes, Unit |
| IN-03 | `corporateId` missing, blank, longer than 64 characters or containing a control character | 400 `InvalidRequest`; no downstream call | Fakes, Unit |
| IN-04 | `encryptedPan` missing or longer than 2,048 characters | 400 `InvalidRequest`; no downstream call | Fakes, Unit |
| IN-05 | Body isn't valid JSON, isn't a JSON object, has a field of the wrong type, or isn't sent as JSON | 400 `InvalidRequest`, in this API's error shape; no downstream call | Fakes, Unit |
| ENT-01 | `corporateId` not enabled for the partner (`CORP-3003`), even with an undecryptable `encryptedPan` | 403 `CorporateNotEnabled`; no downstream call | Fakes, Unit |
| ENT-02 | The token's `azp` isn't a configured partner | 403 `CorporateNotEnabled`; no downstream call | Fakes, Unit |
| ENT-03 | 4012888888881881 (a `CORP-2002` card) sent as `CORP-1001` | 404 `CardNotFound`; lock/unlock never called | Stubs, Unit |
| ENT-04 | 4000000000003220 (no corporate) sent as `CORP-1001` | 404 `CardNotFound`; lock/unlock never called | Stubs, Unit |
| ENT-05 | 4000000000000002 (a valid number the card platform doesn't know) | 404 `CardNotFound` | Stubs, Unit |
| ENT-06 | The responses from ENT-03, ENT-04 and ENT-05 | Identical apart from `traceId` | Stubs, Unit |
| JWE-01 | A JWE built the way jwe-tool builds it, with a configured `kid` | Decrypts to the original PAN | Unit |
| JWE-02 | Each of: wrong `alg`; wrong `enc`; unknown, missing or non-string `kid`; a `zip` or `crit` header (any value); a header that isn't a JSON object; encrypted with another public key; any of the five parts changed; not five parts; a part with padding, white space or a character outside the base64url alphabet; a content key that isn't 32 bytes, an IV that isn't 12 or a tag that isn't 16 | 400 `InvalidEncryptedPan`; all responses identical apart from `traceId`; no downstream call | Unit, Fakes |
| JWE-03 | The JWE decrypts, but the value isn't 12–19 ASCII digits: empty, too short or too long, spaces or dashes in it, a line break, a letter, another script's digits, bytes that aren't UTF-8 | 400 `InvalidPan`, the same body for all; the value is not sent to the tokeniser or anywhere else, and is in neither the response nor the log | Unit, Fakes |
| JWE-04 | 4111111111111112 (fails the tokeniser's Luhn check), lock or unlock | 400 `InvalidPan`, the same body as JWE-03 apart from `traceId`; nothing reaches the card platform. A tokeniser error whose body echoes the PAN doesn't reach the response or the log; a tokeniser error with any other code, status or an unreadable body is 502 `DownstreamError` | Stubs, Fakes, Unit |
| OPS-01 | Lock 4111111111111111 as `CORP-1001` | 200 with `status` `Locked`, `maskedPan` and `updatedAt`; no `cardToken` or `cardholderName` in the body | Stubs, Unit |
| OPS-02 | Unlock 4242424242424242 as `CORP-1001` | 200 with `status` `Active` | Stubs, Unit |
| OPS-03 | Lock 4242424242424242 (already locked) | 409 `CardAlreadyLocked` with this API's own title and no detail; the attempt is in the card platform's audit trail and the card is unchanged | Stubs, Fakes, Unit |
| OPS-04 | Unlock 4111111111111111 (not locked) | 409 `CardNotLocked`; the attempt is in the audit trail | Stubs, Fakes, Unit |
| OPS-05 | Lock or unlock 4000056655665556 (cancelled) as `CORP-2002` | 422 `CardCancelled`; the attempt is in the audit trail | Stubs, Fakes, Unit |
| AUD-01 | Any lock or unlock, with spaces around the `X-Initiating-User` value | The audit entry has `initiatingUser` set to the trimmed value and `channel` set to the token's `azp` | Stubs, Unit |
| AUD-02 | A request the API rejects (validation, decryption, the card number checks, the allow-list or the ownership check) | No lock/unlock call; one security-event log entry with the partner, the reason and the same trace ID as the error response; no PAN, JWE or rejected value in any log entry. A success, or a failure that came from a downstream service (other than the tokeniser's `InvalidPan`), isn't logged as a rejection | Fakes, Unit |
| AUD-03 | A lock or unlock that reaches the card platform: a success, or its 404, 409 or 422 | The initiating user is in no log entry (message, structured values or exception); the card platform's audit trail holds it. A success is one Information entry with the action, the partner, the corporate and the card token. `CardActionInput.ToString()` leaves the user out | Fakes, Unit |
| DS-01 | The card platform returns 503 to every call (`PUT /admin/faults` with `errorRate` 1) | 503 `DownstreamUnavailable`; the body doesn't include the card platform's error text; nothing is changed or recorded | Stubs |
| DS-02 | A lock or unlock call gets a 503 | 503 `DownstreamUnavailable`; the call was sent exactly once | Fakes, Unit |
| DS-03 | Tokenisation or card lookup returns 503 once, then succeeds | The request succeeds after one retry. A second 503 or a lost connection is 503 after that one retry. Not retried: lock and unlock, and any answer that isn't a 503 | Fakes, Unit |
| DS-04 | A downstream call doesn't respond within its timeout (the body counts as part of the answer) | 504 `DownstreamTimeout`, after one retry for tokenisation and the card lookup. For lock and unlock the call is sent once and the error says that the outcome is unknown. One test uses the real card platform stub, slowed with `latencyMs` beyond a short timeout | Stubs, Fakes, Unit |
| DS-05 | A downstream service returns an unexpected status or an unreadable, incomplete or oversized body, or the card platform refuses a change with a status and code that don't belong together (a 409 `CardCancelled`, a 404 with no code) | 502 `DownstreamError`; not retried. An error code the API doesn't know is treated as no code | Fakes, Unit |
| DS-06 | The card platform returns 400 `InvalidRequest` to a lock or unlock | 500 `InternalError` with no detail, logged as an Error with the status and code; not retried | Fakes, Unit |
| DS-07 | The tokeniser returns an error whose body contains the PAN | The PAN appears in neither the response nor the logs | Fakes |
| DS-08 | The budget for the request runs out (the tokenisation and the card lookup together take longer than it), or the partner disconnects | The budget running out is 504 `DownstreamTimeout` and the next call, the change included, is never sent. A partner who disconnects ends the calls and isn't logged as a timeout | Fakes, Unit |
| DS-09 | A downstream call fails, or is refused with an error the API knows | One log entry for each attempt with the service, the call, the attempt, the outcome, the status and the recognised code, at the level in §5. An unrecognised code is logged as `Unrecognised`; no body text, no exception message and no address | Fakes, Unit |
| DS-10 | A downstream service answers with a redirect (307 or 308, with a `Location`) | 502 `DownstreamError`, not retried, and nothing is sent to the `Location`. The handler the clients use in production has `AllowAutoRedirect` off; the test hosts replace that handler with their fakes, so a unit test checks it | Fakes, Unit |
| PAN-01 | Every scenario in this table | No log entry (message, structured values or exception, at any level) and no response body or header contains the PAN or its JWE, or a number that looks like a card number. The Fakes and Stubs tests are checked by the test host for every request they send (§7.2) | Stubs, Fakes, Unit |
| PAN-02 | `Pan.ToString()`, string interpolation, and a record containing a `Pan` | Only the last four digits are visible | Unit |
| ERR-01 | Any error response, including 401 and 403 | `application/problem+json` with `status`, `code` and `traceId` | Fakes |
| DOC-01 | Development: `GET /openapi/v1.json` and `GET /swagger/index.html`, no token | 200. The document describes `lock` and `unlock` with the `X-Initiating-User` header, the request body, the success and error responses and a bearer scheme, and leaves out `/healthz` | Fakes |
| DOC-02 | Any other environment: the same requests | 404 with a valid token and 401 without one (the fallback policy answers every unmapped route the same way); `POST /v1/cards/lock` without a token is still 401 | Fakes |
| CFG-01 | The committed Development settings, with the private key supplied by the test (D14) | The app starts | Stubs |
| CFG-02 | A downstream base URL that's missing or doesn't end with `/` | The app fails at startup | Fakes, Unit |
| CFG-03 | The private key file is missing, isn't a usable private key (a public key included), or the key is under 2048 bits | The app fails at startup with a message that names the setting and holds nothing from the file | Fakes, Unit |
| CFG-04 | No partner is configured, or a client ID is blank or repeated, or a partner has no corporates, or a corporate is blank, too long, has a control character or is repeated | The app fails at startup with a message that names the setting | Fakes, Unit |
| CFG-05 | The token validation settings are wrong: the authority isn't an absolute http(s) URL, the audience is blank, or the clock skew is below zero or above 5 minutes | The app fails at startup with a message that names the setting | Unit |
| CFG-06 | The downstream settings are wrong: a timeout or the budget is zero, negative or above 2 minutes, or the retry delay is negative or above 10 seconds | The app fails at startup with a message that names the setting | Fakes, Unit |

### 7.2 Writing the tests

- Tag each test with the criteria it covers, for example `[Trait("AC", "ENT-03")]`, and name it as follows. A unit test is `Method_Scenario_Expected`, in PascalCase joined by underscores, for example `Validate_BlankOrControlCharClientId_ReturnsFailure`: it names the member under test, which is what a unit test is about. An integration test is named after the behaviour, for example `Lock_returns_404_when_card_belongs_to_another_corporate`, because what it exercises is an endpoint and not one method.
- Tokens are signed with a test RSA key and carry the same claims as the mock identity provider: `iss` `http://localhost:5090`, `aud` `api://card-control`, `azp` `partner-app`, `roles` `["CardControl.Write"]`, `iat`, `nbf` and `exp`. Expired tokens are signed with past times; tests never wait.
- JWEs are built with a test key pair, the same way jwe-tool builds them. Using jose-jwt in tests gives an independent implementation (D2). The wrong JWEs of JWE-02 are built by hand instead (`BadJwe` in `tests/Shared/`, one list for both test projects), with a correct tag for the header they carry, so that only the rule under test can refuse them (D21). The key pair is generated for each test run. Its private half is written to a temporary folder outside the repository and deleted afterwards, and the API's `Jwe:Keys:0` settings are overridden to point at it (D14). The dev key in `starter/.dev-keys/` is never used, and everything else in the committed Development settings is used as is.
- The partner is `partner-app`, enabled for `CORP-1001` and `CORP-2002`. The seed cards are in §7.3.
- "No downstream call" is asserted from the fake handler's recorded requests, or from the card platform's audit trail when using the real stubs.
- The test host also captures what the API logs (Information and above), so tests can check that a failure is logged and that a PAN is not. The console of a test host stays empty, because many tests expect an error or a warning (bad settings that stop the app, a 500, every rejected request) and printed they look like a broken run. `TEST_LOG_LEVEL=Warning dotnet test` brings the output back for debugging.
- PAN-01 is checked by the test host, for every request a Fakes or Stubs test sends with `ApiFactory.SendAsync`, so a new test is covered without its author remembering to ask (D26). After each request it reads everything the API logged since the last check, at every level down to Trace (a second capture; the Information capture that tests count entries in is unchanged), and the response body and headers. For a log entry that is the message, each structured value, and the whole exception with its inner exceptions and stack. It looks for the JWE of each request and the number inside it (decrypted with the host's own decryptor, so a number a test built by hand is known too), and, as a backstop for numbers nobody registered, for a 12–19 digit number standing alone and a five-part dotted JWE. A failure names the place and never prints the number. `LeakScanTests` and `PanScanTests` plant a number in each place and check that it is found, so the scan can't pass by reading nothing. It can't see a number that was changed on the way (reversed, split, encoded), process memory, or the logs of the stub services, which receive the PAN by design.
- The starter card platform trims `initiatingUser` itself, so a Stubs test can't show that this API trims it. AUD-01 is also checked in the Fakes layer, on the request the API sends.
- Timeouts are tested with short configured timeouts and a fake that never responds.
- Coverage is measured and not a target of 100%. Measured on 2026-12-04 (coverlet, lines of the API assembly): the unit tests alone 71.2%, the integration tests alone 95.8%, both 99.0% lines and 98.6% branches. The unit figure is low by design (D18): what it leaves out is host wiring (`Program`, the `*Setup` classes, authentication, the exception handler registration, the OpenAPI document code), which the integration tests cover; every class with logic is at or near 100% from the unit tests alone. What neither covers is a record definition and a converter method that only throws. A gate of 100% would reward tests that run a line without checking anything, so the checks that count are the acceptance criteria, the mutation checks made for each step (a change to the code must fail a named test) and, later, a floor on the combined figure in the pipeline (§9).
- Unit tests double the API's own interfaces with NSubstitute, and use `Received.InOrder` where the order of calls is the rule (§3). To see the request a client builds, they run its `Send` delegate against a hand-written `RecordingHandler` under an `HttpClient`: no socket is opened. The integration tests fake the HTTP handler instead and never substitute the API's own classes (D24).
- `dotnet test` must pass on a fresh clone: no running services, no `.dev-keys/`, no network access and no sleeps.

### 7.3 Smoke test

`scripts/smoke.cs` runs these checks against the real services, prints a pass or fail line for each, and exits non-zero if any fail. It's a .NET file-based app like jwe-tool, so it needs only the .NET 10 SDK, on Windows, macOS or Linux, with no bash or jq.

It expects the identity provider and both stubs to be running from `starter/` as its README describes, the API to be running, and the dev key pair to be in `starter/.dev-keys/`. `scripts/demo.cs` (§7.4) starts all four and creates the key. It then:

1. Resets both stubs with `POST /admin/reset`.
2. Gets tokens from the identity provider.
3. Encrypts each PAN by running jwe-tool with `starter/.dev-keys/bank-dev-1.public.pem`, as the partner would.
4. Calls the API, and checks the card platform's audit trail where a row expects an audit entry.

Set `SMOKE_API_URL` if the API isn't on port 5100. The exit code is 0 when every check passes, 1 when a check fails, and 2 when it can't run (a service is down, the dev key is missing, or setup failed); in that case it says what to start. The script resets both stubs first, so it can be run repeatedly.

The script grows with the delivery plan (§10): it's created in step 4, and each later step adds its rows. Rows run in the order shown. While it runs, watch the API's console output: none of these PANs should appear.

| PAN | Card's corporate | Seed status | Request | Expected | From step |
|---|---|---|---|---|---|
| 4111111111111111 | CORP-1001 | Active | Lock as `CORP-1001` | 200, and an audit entry with the initiating user | 4 |
| 4242424242424242 | CORP-1001 | Locked | Lock as `CORP-1001` | 409 `CardAlreadyLocked`, and an audit entry | 7 |
| 4242424242424242 | CORP-1001 | Locked | Unlock as `CORP-1001` | 200 | 4 |
| 4012888888881881 | CORP-2002 | Active | Lock as `CORP-1001` | 404 `CardNotFound` | 5 |
| 4000000000003220 | None | Active | Lock as `CORP-1001` | 404 `CardNotFound` | 5 |
| 4000000000000002 | – | Not a seed card | Lock as `CORP-1001` | 404 `CardNotFound` | 5 |
| 4000002500003155 | CORP-3003 | Active | Lock as `CORP-3003` | 403 `CorporateNotEnabled` | 5 |
| 4111111111111112 | – | Fails the Luhn check | Lock as `CORP-1001` | 400 `InvalidPan`, the answer repeats neither the number nor the JWE, and no audit entry | 6 |
| 4000056655665556 | CORP-2002 | Cancelled | Lock as `CORP-2002` | 422 `CardCancelled`, and an audit entry | 7 |
| 4012888888881881 | CORP-2002 | Active | Lock as `CORP-2002` while the card platform returns 503 to every call (`PUT /admin/faults`), then clear the faults | 503 `DownstreamUnavailable`, the answer doesn't repeat the card platform's text, and no audit entry | 7 |

From step 5 it also checks that the card platform's audit trail doesn't grow for any request this API refuses (the 409 row is before that check, and the 422 and 503 rows after it, so they take their own measure), and that the three `CardNotFound` responses are identical apart from `traceId` (ENT-06). From step 4a the script also checks that the OpenAPI document and Swagger UI answer. From step 4 it uses the identity provider's test options: a `partner-readonly` token gets 403, and tokens requested with `lifetime_seconds=-60` or `scope=api://other-api/.default` get 401.

For trying single requests by hand, `src/CardControl.Api/CardControl.Api.http` holds the main calls (the lock, unlock, entitlement, input and token rows, without the faults and the other cards); paste in a JWE from jwe-tool, for card 4111111111111111, as its first lines say. It was replayed with curl against the demo, not in a `.http` editor.

### 7.4 Running everything, and trying it by hand

`dotnet test` in the repository root builds the solution and runs both test projects (§7). It needs no running services, no `.dev-keys/` and no network access, so it is also the command for a pipeline. Plain `dotnet build` and `dotnet test` work in the root because the root holds one solution file and nothing else they could pick (D19).

`scripts/demo.cs` is for trying the API by hand, for example in an interview. It is a .NET file-based app like `smoke.cs`, so it needs only the .NET 10 SDK. `dotnet run scripts/demo.cs`:

1. Builds the solution and the mock identity provider (the one starter project the solution doesn't include), and creates the bank's dev key pair in `starter/.dev-keys/` if it is missing.
2. Stops with exit code 2, naming the port, if 5090, 5070, 5080 or 5100 is already in use. It never stops a process it didn't start.
3. Starts the identity provider, both stubs and the API, with their output in files in a temporary folder, and waits for each `/healthz`.
4. Gets a token for `partner-app` and one for `partner-readonly` (valid for an hour) and prints them, with the URLs: Swagger UI, the OpenAPI document, the card platform's audit trail and card state, the identity provider's pages and the health checks.
5. Prints the command that makes an encrypted PAN with jwe-tool, the six seed cards (public test numbers), what to try in Swagger UI with what answer to expect, and the command that makes the card platform stub fail. It makes no JWE itself (D20).
6. Waits for Ctrl+C, then stops everything it started, checks that the four ports are free, and scans the API's log for the seed PANs and for text shaped like a token or a JWE. It reports the lines, never the text.

Exit code: 0 after a normal stop; 1 if a service stopped by itself or the API log had something in it that must never be logged; 2 if it could not start. Swagger UI keeps the pasted token across a page reload.

The smoke test is a separate command, `dotnet run scripts/smoke.cs`, run against the services that demo.cs started (or any other running copy). It resets both stubs first, so it also resets what someone was trying in the demo. Both scripts were tested on macOS only; process clean-up on Windows is untested.

## 8. Assumptions and open questions

**Assumptions**

1. There is one partner today (`partner-app`), enabled for `CORP-1001` and `CORP-2002`. Configuration is keyed by client ID, so more partners can be added.
2. `X-Initiating-User` is an opaque ID asserted by the authenticated partner. The API checks its shape but can't verify it.
3. `corporateId` is an opaque, case-sensitive identifier.
4. The card platform is the source of truth for card state and the audit trail.
5. TLS for partner traffic ends at the ingress; service-to-service traffic is protected by the mesh's mTLS.
6. The partner can handle Problem Details, and the `code` values are part of the contract.
7. Each request is independent; the API has no storage.
8. The card token is an internal surrogate, not card data, so it's safe to log. It still isn't returned to the partner.
9. The initiating user is personal data (§4.5). The security events that hold it are kept and read under the bank's rules for security logs (how long, and who has access). Those rules are set where the logs are stored, not by this API.
10. In production the identity provider is Entra ID, and the API's app registration asks for v2.0 access tokens (`api.requestedAccessTokenVersion: 2` in the app manifest, `accessTokenAcceptedVersion` in its older format; the default is v1.0). A v2.0 token carries `azp`, an issuer ending in `/v2.0` and the API's client ID as `aud` (§6). A v1.0 token, with `appid` and the `sts.windows.net` issuer, is refused with 401.
11. The partner puts the bank key's `kid` in every JWE header, as jwe-tool does. A JWE without a configured `kid` is refused (§4.2); the `kid` is what lets a new key be added before the old one is retired.

**Open questions**

- Should unlock need stronger controls than lock (a separate role, step-up, approval)? Locking protects the customer; unlocking re-enables a card that may be compromised.
- Should a repeated lock or unlock return 200 instead of 409?
- Is the initiating user always an email address? Should it be validated or normalised? Could partners send an opaque staff ID instead, so that the audit trail and the security events hold less personal data?
- Should requests the API rejects (entitlement, invalid PAN) also go to the card platform's audit trail?
- Are per-partner rate limits needed?

## 9. Future work

- Key Vault for the JWE key (unwrapping in Key Vault) and AKS Workload Identity.
- A certificate credential for each partner instead of a client secret, enforced by requiring `azpacr` `2` (client certificate) in the token, and the partner's IP ranges allowed at the gateway. Sender-constrained tokens (certificate-bound, RFC 8705, or DPoP) would also stop a stolen token being used from elsewhere, if the identity provider supports them.
- Per-partner rate limiting.
- OpenTelemetry traces and metrics; alerts on entitlement denials.
- Log a keyed hash (HMAC, with the key in Key Vault) of the initiating user in the security events instead of the ID itself, so that one user's repeated refusals can still be linked. Naming the person would then take the key and the partner's list of IDs, so it is worth it only if the logs are read more widely than by the security team (D30).
- A circuit breaker for the card platform, preferably in the mesh (outlier detection) and not in code (D28).
- A limit on concurrent calls to each downstream service (a bulkhead), in the mesh's connection pool or in `DownstreamCaller`, and a retry budget (a ratio of retries to calls, not a fixed count) so that the one retry can't double the load while a service is struggling. Honouring a 429 from a downstream service: today it is an unknown answer, so a 502 that isn't retried.
- A pipeline run on a test cluster: build the image, deploy it with the stubs, the mock identity provider and the mesh, and run `scripts/smoke.cs` against it (its base URLs become settings), then the contract tests below. In the pipeline, a floor on the combined coverage (95% of lines, never lower than before) and a mutation test (Stryker.NET) as the measure of how good the tests are.
- Contract-first API description: commit the generated `openapi.json` as a snapshot and compare it in the pipeline (for example with `oasdiff`) to catch breaking changes. Writing the document by hand first, with the code checked against it, is the next step if the API grows; generating server code from it isn't, because the request is read by hand (D27).
- Container image, Helm chart, readiness probe.
- Replay protection for JWEs.
- Keep the PAN as bytes and zero it after use, never as a `string`, together with Key Vault unwrapping and disabling crash dumps. This reduces the time the PAN is readable in process memory but can't eliminate it, because the HTTP stack keeps its own copies (see §4.2).
- Contract tests against the real tokenisation API and card platform.
- More card operations (status, cancel).
- Further hardening: a 16 KiB request body limit, `Retry-After` on 503, stricter `corporateId` characters, an allow-list of JWE header fields, and checking the format of the platform's `maskedPan`.

## 10. Delivery plan

Each step lands as one to four commits with the tests for its acceptance criteria (§7.1), and every commit builds and passes. From step 4 on, each step also adds its rows to the smoke script (§7.3) and is checked against the running services before it's committed.

- [x] 1. Setup: starter kit in `starter/`; ignore `.dev-keys/`; solution, API and test projects; `/healthz` (CFG-01)
- [x] 2. This design doc
- [x] 3. Authentication and authorisation, with the fallback policy (AUTH, ERR-01)
- [x] 4. Thin slice: both endpoints decrypt, tokenise and lock/unlock with the initiating user, plus the first version of the smoke script (IN, JWE-01, OPS-01, OPS-02, AUD-01, CFG-02, CFG-03)
- [x] 4a. OpenAPI document and Swagger UI, Development only (DOC-01, DOC-02). Added after step 3 was done, so it is numbered 4a and the later steps keep their numbers
- [x] 5. Entitlement: allow-list and ownership check (ENT, AUD-02)
- [x] 5a. Separate unit and integration test projects, more unit tests, quiet test output, and `scripts/demo.cs` to try the API by hand (§7.4). Added before step 6 so the PAN rules and the error mapping of steps 6 and 7 are written as unit tests
- [x] 6. JWE hardening (JWE-02 to JWE-04)
- [x] 7. Downstream error mapping, timeouts, retries for idempotent calls (OPS-03 to OPS-05, DS)
- [x] 7a. Depend on abstractions (D24), and unit-test the orchestration, the clients and the endpoint handler. Added after step 7 and before step 8, so the later steps keep their numbers
- [x] 8. PAN safety: `Pan` type and log-scan test (PAN-01, PAN-02)
- [x] 9. README (how to run and how to try it in Swagger UI, a sample call in curl and PowerShell, assumptions, shortcuts, time spent, AI use) and a `.http` file for manual calls

## 11. Decision log

| # | Date | Decision | Why |
|---|---|---|---|
| D1 | 2026-12-03 | Two endpoints (`/lock`, `/unlock`) rather than one with an `action` field | A clear contract that mirrors the card platform; lock and unlock can get different policies later |
| D2 | 2026-12-03 | Decrypt the JWE with .NET's `RSA` and `AesGcm` | Microsoft.IdentityModel 8.25 doesn't support `RSA-OAEP-256`, and its AES-GCM relies on Windows' `BCrypt.dll` (tested: fails on macOS). jose-jwt works but would put third-party code on the PAN path. The format is small and fully specified; tests encrypt with jose-jwt (test-only) as an independent implementation |
| D3 | 2026-12-03 | Same 404 for unknown, not-yours and no-corporate cards | Stops the API being used to find out which card numbers belong to the bank |
| D4 | 2026-12-03 | Leave card state checks to the card platform | Rejected attempts still reach its audit trail |
| D5 | 2026-12-03 | Check the allow-list before decrypting | Cheap, needs no card data, and limits the cost of abusive requests |
| D6 | 2026-12-03 | Clock skew of 30 seconds | The 5-minute default accepts tokens up to 5 minutes after they expire |
| D7 | 2026-12-03 | `channel` is the token's `azp` | It comes from the authenticated identity, not from caller input |
| D8 | 2026-12-03 | No automatic retries for lock and unlock | The API can't tell whether a timed-out attempt was applied, and each attempt is audited |
| D9 | 2026-12-03 | Keep the starter kit unchanged in `starter/` | Its README asks for `starter/` to be copied into the repo, and its quick start runs from that folder. Keeping it separate and untouched makes our own changes easy to review |
| D10 | 2026-12-03 | Integration tests host the real stubs in the test process; fakes only for edge cases | Real seed data, audit trail and fault injection with no manual setup; fakes cover what the stubs can't produce precisely (timeouts, malformed responses). Confirmed in step 1: the stubs' `Program` is internal (top-level statements), so `WebApplicationFactory` uses their public `CardStore` and `TokenVault` classes as entry-point types, through aliased project references |
| D11 | 2026-12-03 | Smoke test as a .NET file-based app (`scripts/smoke.cs`), started at step 4 | Runs anywhere the .NET 10 SDK does, Windows included, like jwe-tool, and checks each later step against the real services with one command. Not Postman: reviewers may not have it, it syncs to the cloud, and it can't create the JWE |
| D12 | 2026-12-03 | `global.json` selects SDK 10 (floor `10.0.100`, `rollForward: latestFeature`) | The machine also has SDK 11 installed, which `dotnet` would pick by default, and its templates target `net11.0`. The loose floor keeps any 10.0.x SDK working for reviewers. A reviewer with only SDK 11 gets a clear "compatible SDK not found" error |
| D13 | 2026-12-03 | xUnit v2, with `Microsoft.AspNetCore.Mvc.Testing` pinned to 10.0.15 | The SDK has no `xunit3` template. `dotnet add package` takes 11.0.0 by default, which doesn't support `net10.0`, so every package is pinned to a 10.0.x version |
| D14 | 2026-12-04 | CFG-01 runs on the committed Development settings with only the JWE key replaced: the test generates a key and writes it to a temporary file outside the repository | The committed settings point at `starter/.dev-keys/`, which `keygen` creates and which isn't committed, so on a fresh clone the app correctly refuses to start with them (CFG-03). A temporary file keeps the real startup path (settings, validation, PEM loading) under test. Replacing the key store in memory was rejected: it would bypass that path and need test-only wiring around the validator |
| D15 | 2026-12-04 | The API logs unexpected exceptions itself, in the exception handler that returns the 500 | .NET 10 doesn't log an exception that an `IExceptionHandler` has handled (confirmed: with the log call removed, nothing is logged), so without this a 500 would leave no trace. The response stays generic; the cause goes to the log only |
| D16 | 2026-12-04 | The OpenAPI document comes from `Microsoft.AspNetCore.OpenApi` and the page from `Swashbuckle.AspNetCore.SwaggerUI`; both are mapped only in Development | .NET generates the document but ships no UI. The SwaggerUI package only serves the static page, so it stays a small dependency and Swashbuckle's generator isn't used. Development only keeps "`/healthz` is the only anonymous route" true everywhere else, and nothing in production describes or offers to call the API. The handlers read the header and body themselves (to return this API's own errors), so the document gets the header, body and responses from explicit metadata, and DOC-01 checks it so it can't drift from the code. Swagger UI keeps the pasted token across a page reload (`persistAuthorization`), because someone trying the API by hand would otherwise paste it again after every reload |
| D17 | 2026-12-04 | A request the API refuses itself is logged as a security event where the request is handled, and an exception says explicitly that it is such a refusal (`ApiException.IsRejection`), instead of the status code deciding | A 409 or 422 from the card platform is also a 4xx, but the platform records that attempt in its own audit trail, so it must not be logged here as well. Only the four places where this API refuses a request (validation, decryption, the allow-list, ownership) set the flag. The log entry uses the same trace ID as the error response (`ProblemResults.TraceId`), so an operator can go from a partner's report to the entry |
| D18 | 2026-12-04 | The tests are two projects, `CardControl.Api.UnitTests` and `CardControl.Api.IntegrationTests`. The three helpers both need (five by step 8, §7) are shared as source files (`tests/Shared/`, linked into both), not as a third project | A unit test project that references only the API can't start a host or reach the stubs, so the unit layer in §7 is kept by the project's references and not by habit, and it runs in about a second. Of 146 tests, 13 were unit tests; hosting the API for the rest is right for wiring but slow for checking every edge of a rule. Steps 6 to 8 add rule matrices (PAN format, JWE headers, downstream error mapping, `Pan` masking) that belong in the unit project. A third project for three small files would cost more than linking them. Line coverage was already 96% of the hand-written code before the split, because the integration tests run every path, so the gain is speed, isolation and clarity, not a higher number |
| D19 | 2026-12-04 | No script, project file or build hook to run "everything": `dotnet test` in the root builds the solution and runs both test projects, and that is the command for developers and for a pipeline | Three alternatives were considered and rejected. Hooking tests and servers into `dotnet build` would run them on every IDE build and could recurse, because `dotnet test` also builds the solution. A `default.proj` next to `CardControl.sln` worked as a prototype (build, then 299 tests in about 9 seconds), but with it in the root plain `dotnet build` and `dotnet test` both fail with `MSB1011` (more than one project or solution file), which is a reviewer's first command on a fresh clone. A `verify.cs` script would only repeat what `dotnet test` prints. A pipeline needs no new file either: `dotnet build` and `dotnet test` on the solution already work and report per step |
| D20 | 2026-12-04 | `scripts/demo.cs` is a separate script from `smoke.cs`. It prints the public seed test PANs and two tokens on its own console but makes no JWE; it prints the jwe-tool command instead. On exit it scans the API's log for PANs and token-shaped text | The two have different jobs: smoke checks the system and exits, the demo keeps the system up for someone to use. Starting four services and stopping them reliably is the hard part, so only the demo does it and smoke runs against whatever is up. Printing the test PANs and the tokens bends the spirit of "never echo a PAN", a rule about the API; here they are the starter's public test numbers and throwaway development tokens, on the script's own console and never in a service log. The JWE is left to the person trying it, so the script makes no encrypted card number at all. The log scan replaces smoke's "watch the API's console" for this flow, and reports line numbers, not the text it found |
| D21 | 2026-12-04 | JWE parts are decoded strictly, and the wrong JWEs in the tests are built by hand with a valid tag | The matrix of JWE-02 found that .NET's `Base64Url` decoder accepts `=` padding and skips white space, so a JWE with either in its encrypted key, IV, ciphertext or tag was accepted in a form RFC 7515 doesn't allow. The API now refuses any character outside the base64url alphabet before decoding. A test that edits a library-made JWE can't show that a header rule works, because the edit breaks the tag check (the header is the additional authenticated data) and the JWE is refused either way. So each wrong JWE is built with a tag that is correct for the header it carries; only the rule under test can refuse it, and removing the rule makes it decrypt. One check is left that no test can tell apart: the explicit IV and tag length check, which `AesGcm` repeats by throwing |
| D22 | 2026-12-04 | What decrypts is judged as a card number, not as a JWE: anything that isn't 12–19 ASCII digits, including bytes that aren't valid UTF-8, is 400 `InvalidPan`. Nothing is trimmed. The Luhn check stays with the tokenisation API, and its refusal is the same 400 `InvalidPan`. Both are security events | (1) Invalid UTF-8 used to be `InvalidEncryptedPan`, which sends a partner who encoded the number as UTF-16 off to check their key. The tag has already authenticated the bytes by then, so refusing them as a bad JWE protects nothing. The decryptor decodes without throwing: bad bytes become U+FFFD, which is never a digit, so the format check refuses them. (2) The tokeniser trims, but this API doesn't, so what the partner meant to send is what the tokeniser gets, and "4111 1111 1111 1111" is refused. (3) The bank's card number rules stay in one place, and the same fixed text answers both checks, so the partner can't tell them apart. (4) Neither refusal reaches the card platform's audit trail, so both are logged like the other refusals; D17's four places are five. (5) A small `PanFormat` class does the format check. The `Pan` type with masking is step 8 and will use it. The tokeniser's error is read only for its `code`, which is compared and dropped, never kept, logged or returned: that is the first row of §5, done early because JWE-04 needs it. Any other tokeniser error is still the 502 stopgap until step 7 |
| D23 | 2026-12-04 | Timeouts, retries and the request budget are a small `DownstreamCaller` of our own, not Polly (`Microsoft.Extensions.Http.Resilience`). "Downstream" keeps its name, defined in §1 | (1) The rules are about the call, not the client: the card platform client makes a GET that is retried and a lock that never is, so a pipeline per client would need a rule for each request, and one budget shared by all the calls of a request isn't a Polly idea. (2) A package would sit on the PAN path, as D2 decided for the JWE. (3) It is about 150 lines, tested without a host (`DownstreamCallerTests`). Polly is the better route if more policies come, such as the circuit breaker in §9. (4) Each attempt has its own timeout, a linked cancellation token, and `HttpClient.Timeout` is infinite. The budget is a small object that tells a partner who went away (the cancellation goes on, it is never a 504) from a budget that ran out (504), because both arrive as a cancellation. (5) The retry waits `Downstream:RetryDelay` so a service that just failed isn't asked again at once; it is a setting so the tests set it to zero. (6) Only a status the API knows, with a code it knows, is mapped. Anything else is 502, and the code is logged as `Unrecognised`, because a code from a service that echoes its input could carry the PAN. The error body is read only if it is JSON and at most 64 KiB, and only for its `code`. (7) The word "downstream" can be read two ways, the direction of the request or the direction of dependence, and the brief already uses it for these two services. It was kept, with its meaning stated once in §1, and the public codes `DownstreamError`, `DownstreamUnavailable` and `DownstreamTimeout` are unchanged. A timed-out lock or unlock says that the outcome is unknown, because the API can't tell whether the card platform applied it |
| D24 | 2026-12-04 | Every injected class has an interface, consumers depend on it, and the unit tests double the interfaces with NSubstitute | (1) The order of §3 (allow-list, decrypt, format, tokenise, read, ownership, change) is where this API's security rules live, and it could only be tested through a full host: `CardActionService` took four concrete sealed classes and had no unit test, and neither had the clients or the endpoint handler. With interfaces, the unit project checks each ordering rule without a host, for example that a card of another corporate never reaches the change call. (2) I chose NSubstitute and an interface for every injected class. A narrower rule (interfaces only for I/O and crypto, hand-written fakes) would have been enough; the broader one is more uniform and easy to state in CLAUDE.md. Three interfaces have one implementation and one consumer test, and exist because of the rule: `IEntitlementPolicy`, `IJweKeyStore` with `IJweKey`, and `IDownstreamCaller`. (3) Stays concrete: static helpers (`PanFormat`, `CardErrors`, `CardActionInputReader`), records and settings, `DownstreamBudget` and `DownstreamCall` (made per request, not injected), and the framework's own abstractions (`ILogger`, `IOptions`, `HttpClient` with its handler). (4) A typed client is registered as `AddHttpClient<IFoo, Foo>()`, and the test hosts must use the same overload, because the named client is the interface's: otherwise the fake handler isn't used and a test calls localhost. The key store is registered as its interface only, so the container disposes it once, and `IJweKeyStore` doesn't extend `IDisposable`, so a consumer can't dispose keys it doesn't own. (5) NSubstitute, and Castle.Core which it needs, are referenced by the unit test project only and never by `src/`, the same reasoning as jose-jwt in D2. The integration tests don't use it: they fake the HTTP handler and never substitute the API's own classes. (6) `CardEndpoints.HandleAsync` is `internal`, with `InternalsVisibleTo` for the unit tests, so recording a rejection can be tested without a host |
| D25 | 2026-12-04 | The decrypted PAN is a `Pan` object that masks itself, and nothing in the API turns it into a `string` except one call to `Reveal()` in the tokenisation client | (1) A plain `string` prints in full wherever it is logged, interpolated into an exception or held by a record's generated `ToString()`, and PAN-01 was only checked by tests whose authors thought of it. (2) `Pan` wraps what the JWE decrypted without requiring a card number, so the decryptor still doesn't judge it (D22) and `PanFormat` stays the one owner of the rule; a value that isn't a number is masked entirely, so a rejected value never shows even its last four characters. (3) `Reveal()` is a method and `IsValid()` is a method, so a reflection-based serialiser has nothing to pick up (a first draft had an `IsValid` property, and serialising a record that held the `Pan` wrote `{"IsValid":true}`; a test now pins the surface). The tokenisation client's request holds the `Pan` and writes the number through a converter that only that client knows, so even the request object prints masked. (4) A sealed class, not a struct or a record: no `default` value and no generated `PrintMembers`. Equality is by value, because NSubstitute argument matching and `Assert.Equal` need it, and xUnit prints a failure through the masked `ToString()`. (5) Costs: the string inside can't be wiped (§4.2, §9), and "`Reveal()` has one caller" is a rule in CLAUDE.md and a review point, not something the compiler enforces |
| D26 | 2026-12-04 | PAN-01 is enforced for every Fakes and Stubs test by the test host (`ApiFactory.SendAsync`) and not by each test, and the HTTP client factory's own request logging is switched off for the two downstream clients (`RemoveAllLoggers`) | (1) By hand, PAN-01 was about twenty `DoesNotContain(pan, entry.Message)` lines that read the message and not the structured values or the exception, in the tests whose authors thought of it. A scan in the funnel that every request carrying a PAN goes through covers all of them and every later test, and has tests of its own so that it can't pass by reading nothing. (2) Its first run found a real gap. The factory's logging handlers (categories `System.Net.Http.HttpClient.*`, Information) log the address and the whole exception of a failed downstream call, message and stack included. `DownstreamCaller` logs only the exception's type (§5, DS-09), so for those lines "no exception message in the log" was false, and the tests that said otherwise only looked at the message of our own category. A real connection failure doesn't carry the request body, so it wasn't exploitable, but the tests' hostile fake (an exception that echoes the PAN) showed that the rule held only where the code was ours. The fix leaves one writer for what a failed call puts in the log, and a test that no entry comes from the factory's categories. The cost is the factory's per-request timing lines; a failed attempt is still logged by the caller. (3) Each log entry is scanned once, so a leak fails the test that caused it and not every test after it on a shared host. (4) The scan reads at Trace through a provider of its own type (a log filter is chosen by provider type), so no test that counts the entries of `Logs` sees a different count. (5) Limits: it finds what it is told about and what has the shape of a card number, not a number that was changed on the way, and it can't see memory (§9) |
| D27 | 2026-12-04 | The request is read by hand (`ReadFromJsonAsync` and explicit rules in `CardActionInputReader`) and not bound by the framework (`[FromBody]`, `[FromHeader]`, automatic validation) | (1) Binding fails before the handler runs, in the framework's shape: a body that isn't JSON would be a 415 and a validation failure another Problem Details, where IN-05 asks for 400 `InvalidRequest` with `code` and `traceId`. (2) A refusal inside the handler is recorded as a security event with the partner and the trace ID of the response (D17); a binding failure never reaches that code. (3) A `JsonException` message can quote part of the body, and the body holds the JWE, so the reader drops it. (4) A header sent twice is joined by ASP.NET into one value (`alice,bob`) that would reach the audit trail, so exactly one value is required. (5) The rules (no control characters, so that a rejected value can't forge a log line, §4.7; an ordinal comparison; no trimming of `corporateId`) don't map onto attributes, so the attributes on `CardActionRequest` only feed the OpenAPI document. System.Text.Json is still the parser. The cost is about 70 lines that are fully unit-tested. If more endpoints arrive, a `BindAsync` on `CardActionInput` would keep these rules and bring back the framework's parameter model |
| D28 | 2026-12-04 | Retries, timeouts and the request budget stay in the application, and the service mesh is asked for connection-level protection only | (1) Only the app knows which calls are idempotent: tokenisation and the card read may be repeated, lock and unlock never (§5). A mesh retries per route, and one that retried a lock would break "the change was sent exactly once" (DS-02) and write two audit entries. (2) The budget is shared by three calls, which a timeout on one route can't express, and the errors must be this API's own (503, 504 with its outcome-unknown wording, 502). (3) Everything has to work without a sidecar: local runs and the tests have none. (4) The mesh is the right place for what is about connections: mTLS (§4.6), connection pool limits (the bulkhead in §9) and circuit breaking by outlier detection. (5) Retries must not multiply: the app's one retry is the only one, so the mesh's retries for the two services are off or limited to connection failures that never reached the service. That is deployment configuration, so no test here can check it, and what Istio does by default has to be checked for the version in use |
| D29 | 2026-12-04 | A configured key has to prove that it can unwrap a content key before the app starts | A unit test for the key store found that `RSA.ImportFromPem` accepts a public key: it loaded, passed the size check, and every JWE would then have failed at request time as an undecryptable one (400 `InvalidEncryptedPan`), a misconfiguration that looks like an attack. The key now encrypts and decrypts a random value at load, which only a private key can do, and the same check shows that OAEP with SHA-256 works with it. The message names the setting and holds nothing from the file (CFG-03) |
| D30 | 2026-12-05 | The initiating user is personal data. It is logged only in the security event of a request the API refuses itself; the success log and `CardActionInput.ToString()` leave it out | (1) An email address names a person, and an opaque staff ID still identifies one to the partner, so either is personal data. Unlike the PAN, which PCI DSS keeps out of logs altogether, personal data may be logged where there is a purpose for it, and only as much as that purpose needs. (2) A refused request never reaches the card platform, so the security event is the only record of who tried. Without the user, a run of refusals (for example 404s while someone looks for card numbers) points to the partner but not to the person. GDPR Recital 49 names network and information security as a legitimate interest for this kind of processing. (3) A request that reaches the card platform is in its audit trail, the system of record, with the user, the time and the channel. The success log held a second copy, in logs that more people can usually read and that are kept on different terms, and nothing used it: the card token, the action and the time find the audit entry. (4) `CardActionInput.ToString()` already left out the JWE, and now leaves out the user too, so logging the input by mistake can't add a copy. (5) Not done: logging a keyed hash of the user instead (§9); retention and access for the logs belong to where they are stored (§8, assumption 9). I raised this after the delivery plan was finished, so it has no plan step; AUD-03 covers it |
| D31 | 2026-12-06 | The downstream clients don't follow redirects | (1) The handler the HTTP client factory gives a client follows a 307 or 308 by sending the same method and body to whatever `Location` names, and the body of the tokenisation request is the PAN. A misconfigured tokeniser, ingress or proxy would be enough to send the number to an address nobody configured, and a redirected lock or unlock would take the initiating user with it. A 301, 302 or 303 turns a POST into a GET without the body, and .NET doesn't follow HTTPS to HTTP, but 307 and 308 are enough. (2) No downstream service of this API is expected to redirect, so a 3xx is an answer the API doesn't know: 502, not retried, like any other (§5). (3) `UseSocketsHttpHandler` turns `AllowAutoRedirect` off on both clients' handler. The test hosts replace that handler with their fakes, which never redirect, so no integration test can see the setting: `CardActionSetupTests` checks the handler production builds (both cases fail without the fix), and a Fakes test checks the 502. The smoke test passes against the real services with it. (4) Found in a code review after the delivery plan was finished, so it has no plan step; DS-10 covers it |
