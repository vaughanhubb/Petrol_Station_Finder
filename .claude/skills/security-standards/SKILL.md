---
name: security-standards
description: Security standards for this repo. Use before you change or review an endpoint, credentials, HTML rendering, CSV export, logging, outbound calls, hosting configuration or dependencies.
---

# Security Standards

Each rule has an ID. When you review, cite the ID.

## Trust boundaries

| Source | Trust | Enters at |
| :- | :- | :- |
| Browser query string | Untrusted | `Web/Program.cs`, `FuelFinderController` |
| gov.uk response | Untrusted content: forecourt operators supply the names and the hours | `FuelFinderClient`, `app.js` |
| Nominatim response | Untrusted | `app.js` |
| User secrets and environment | Trusted, confidential | `AppHost`, `FuelFinderClient` |

`Web` is public. `ApiService` is internal and holds the gov.uk credentials.

## Secrets

- **SEC-01** Keep real credentials in user secrets or environment variables. Do not put them in `appsettings*.json`,
  `launchSettings.json`, tests, logs, exceptions or URLs.
- **SEC-02** The browser never receives a credential, a token or a direct route to `ApiService`.
- **SEC-03** If a secret enters a commit, revoke it first. Then remove it from the history with approval.

## Input

- **SEC-10** Validate each query parameter on the server: type, finite value and range. If a parameter has no
  default, also validate its presence.
  `double` accepts `NaN` and `Infinity`, and a comparison with `NaN` is always false.
- **SEC-11** Return `400` for invalid input. Without `[ApiController]`, MVC does not reject invalid model state,
  so the action receives default values.
- **SEC-12** Limit the cost of each public request: a maximum radius of 100 miles (the largest
  value that the page offers) and a rate limit.

## Output

- **SEC-20** In `app.js`, pass every string that comes from a user or a response through `escapeHtml` before `innerHTML`, or use
  `textContent`. This includes values from helpers such as `formatHours`.
- **SEC-21** Encode values in URLs with `encodeURIComponent`. For external links, allow only `https:` and `tel:`.
- **SEC-22** Write each CSV cell through `csvCell`, which prevents formula injection.
- **SEC-23** Error responses contain a fixed message. Log the exception and the upstream body on the server only.

## Privacy

- **SEC-30** A search location is personal data. Do not log exact coordinates, postcodes or addresses, on the
  server or in the browser console.
- **SEC-31** Tell the user on the page when their input goes to a third party.

## Hosting

- **SEC-40** Outside Development, `Web` sends HSTS, `Content-Security-Policy`, `X-Content-Type-Options: nosniff`,
  `Referrer-Policy` and `frame-ancestors 'none'`.
- **SEC-41** Set `AllowedHosts` to the real host names for each deployment.
- **SEC-42** Keep health and diagnostic endpoints private outside Development.
- **SEC-43** Use HTTPS for each outbound call to the internet. Do not disable certificate validation.

## Dependencies

- **SEC-50** `dotnet list package --vulnerable --include-transitive` reports no known vulnerability. If you must
  accept one, record the advisory, the reason and the review date.
- **SEC-51** The files in `wwwroot/lib` are not covered by the NuGet audit. Check their versions by hand.

## Review method

1. Follow each untrusted source in the table to each place that uses it.
2. For each finding, give the attacker, the input and the result. If you cannot, report it as hardening.
3. Run the SEC-50 command. Search the git history for secrets.
4. Report which rules pass, which fail and which you could not check.
