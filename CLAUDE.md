# Card Control API (take-home exercise)

Brief: starter/candidate-brief.md. Stub APIs and seed data: starter/README.md.

## Stack
- C# / .NET 10, ASP.NET Core. Local ports: IdP 5090, tokenisation 5070, card platform 5080.

## Rules
- Never log, echo or return a PAN or the PAN JWE, including in exceptions and error bodies.
- Don't modify starter/. If unavoidable, record why in the README.
- Validate JWTs fully: signature, issuer, audience (api://card-control), lifetime, role CardControl.Write.
- Entitlement (CORP-1001, CORP-2002) is enforced in this API. A null corporateId is denied.
- Every lock/unlock passes X-Initiating-User to the card platform. Reject the request if it's missing.

## Workflow
- Small, meaningful commits. Never squash or rewrite history. Only commit when asked.
- Append assumptions, shortcuts and AI usage to README.md as we go.
- Run `dotnet test` before calling anything done.
