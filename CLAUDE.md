# Card Control API (take-home exercise)

Brief: starter/candidate-brief.md. Stub APIs and seed data: starter/README.md.
Design (source of truth): docs/design.md. It defines the API contract, error codes, security rules, acceptance criteria (IDs like ENT-03) and the delivery plan (§10).

## Stack
- C# / .NET 10, ASP.NET Core. Local ports: IdP 5090, tokenisation 5070, card platform 5080, this API 5100.

## Rules
- Never log, echo or return a PAN or the PAN JWE, including in exceptions and error bodies.
- Hold the card number only as a `Pan` (its `ToString()` is masked). `Pan.Reveal()` has one caller in `src/`, the tokenisation client's request body. Don't add a property or conversion that returns the digits, and don't turn a `Pan` into a `string` to log or format it.
- Send a request that carries a PAN through `ApiFactory.SendAsync` in tests: it scans everything the API logged (any level, message, structured values and exception) and the response for the PAN and its JWE (PAN-01). If a test must use its own client, call `WatchFor` before and `AssertNothingLeaked` after.
- Don't modify starter/. If unavoidable, record why in the README.
- Validate JWTs fully: signature, issuer, audience (api://card-control), lifetime, role CardControl.Write.
- Entitlement (CORP-1001, CORP-2002) is enforced in this API. A null corporateId is denied.
- Every lock/unlock passes X-Initiating-User to the card platform. Reject the request if it's missing.

## Design principles (SOLID, design D24)
- Constructor injection only. No service locator, no static state, and no `new` of a collaborator.
- **Every injected class has an interface** (`I` plus the class name, in its own file), and consumers take the interface (dependency inversion). Implementations are `sealed`. Register them in the feature's `*Setup` class, as `AddSingleton<IFoo, Foo>()`, or `AddHttpClient<IFoo, Foo>()` for a typed client.
- No interface for: static helpers and pure functions (`PanFormat`, `CardErrors`), records, settings, exceptions, per-request values built with `new` (`Pan`, `DownstreamBudget`, `DownstreamCall`), and framework abstractions already in use (`ILogger<T>`, `IOptions<T>`, `IValidateOptions<T>`, `HttpClient` with its `HttpMessageHandler`).
- Keep an interface small (interface segregation): only what its consumers use. Put the contract's XML comment on the interface and the "how it works" remarks on the class.
- One reason to change per class (single responsibility). Extend by adding an implementation or passing a delegate, not by editing the caller (open/closed), as `DownstreamCall.Recognise` does. No inheritance for reuse; `sealed` by default (Liskov).
- An interface that no test substitutes is a smell: give each a unit test whose subject takes it.

## Tests
- Unit tests double the project's interfaces with **NSubstitute**, in the unit project only. Sealed classes can't be substituted, which is why they have interfaces. Use `Received.InOrder` when the order of calls is the rule. Integration tests keep their fakes at the `HttpMessageHandler` (`FakeDownstream`) and never substitute the API's own classes.
- Unit tests (tests/CardControl.Api.UnitTests) are named `Method_Scenario_Expected`: the member under test, the condition and the outcome, in PascalCase joined by underscores. Example: `Validate_BlankOrControlCharClientId_ReturnsFailure`. The cases of a theory share one name, so put the data in the cases, not in the name.
- Integration tests (tests/CardControl.Api.IntegrationTests) are named after the behaviour, e.g. `Lock_returns_404_when_card_belongs_to_another_corporate`.
- Anything that needs `WebApplicationFactory` or the starter stubs goes in the integration project. The unit project has no host (design §7, D18).

## Workflow
- Small, meaningful commits. Never squash or rewrite history. Only commit when asked.
- Follow the delivery plan in docs/design.md §10 one step at a time. Tick its checkbox in the same commit that finishes the step.
- Each step's tests carry the acceptance criteria IDs they cover, e.g. `[Trait("AC", "ENT-03")]`.
- If the design and the code disagree, or a decision changes, update docs/design.md (§8 assumptions, §11 decision log) rather than diverging silently.
- Keep assumptions and shortcuts in docs/design.md §8 and §9. The README is written in step 9 and pulls them in, along with time spent and AI usage.
- Run `dotnet test` before calling anything done.
- `dotnet run scripts/demo.cs` starts every service for trying the API by hand and prints a token and the URLs. `dotnet run scripts/smoke.cs` runs the end-to-end checks against services that are already running (it resets the stubs' data). Run both from the repository root; stop the demo with Ctrl+C.
