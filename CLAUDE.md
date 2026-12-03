# Card Control API (take-home exercise)

Brief: starter/candidate-brief.md. Stub APIs and seed data: starter/README.md.
Design (source of truth): docs/design.md. It defines the API contract, error codes, security rules, acceptance criteria (IDs like ENT-03) and the delivery plan (§10).

## Stack
- C# / .NET 10, ASP.NET Core. Local ports: IdP 5090, tokenisation 5070, card platform 5080, this API 5100.

## Rules
- Never log, echo or return a PAN or the PAN JWE, including in exceptions and error bodies.
- Don't modify starter/. If unavoidable, record why in the README.
- Validate JWTs fully: signature, issuer, audience (api://card-control), lifetime, role CardControl.Write.
- Entitlement (CORP-1001, CORP-2002) is enforced in this API. A null corporateId is denied.
- Every lock/unlock passes X-Initiating-User to the card platform. Reject the request if it's missing.

## Workflow
- Small, meaningful commits. Never squash or rewrite history. Only commit when asked.
- Follow the delivery plan in docs/design.md §10 one step at a time. Tick its checkbox in the same commit that finishes the step.
- Each step's tests carry the acceptance criteria IDs they cover, e.g. `[Trait("AC", "ENT-03")]`.
- If the design and the code disagree, or a decision changes, update docs/design.md (§8 assumptions, §11 decision log) rather than diverging silently.
- Keep assumptions and shortcuts in docs/design.md §8 and §9. The README is written in step 9 and pulls them in, along with time spent and AI usage.
- Run `dotnet test` before calling anything done.
