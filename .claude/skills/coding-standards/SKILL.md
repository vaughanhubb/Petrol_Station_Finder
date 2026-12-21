---
name: coding-standards
description: Coding standards for this repo (C#, .NET Aspire, Razor, app.js, MSTest). Use before you write, change, test or review code here.
---

# Coding Standards

Each rule has an ID. When you review, cite the ID.
Formatters and compilers find layout errors, so these rules cover only what those tools cannot find.

## Boundaries

- **CS-01** Each project has one responsibility. `ApiService` calls gov.uk, caches and searches. `Web` serves the
  page and forwards searches. `ServiceDefaults` holds the setup that both services share. `AppHost` starts them.
- **CS-02** Before you add a helper, search `ServiceDefaults`, `FuelFinderClient.cs` and the helpers in `app.js`.
  Put code that both services need in `ServiceDefaults`. Keep other code next to its only caller.
- **CS-03** Keep the gov.uk wire format private to `FuelFinderClient`. Other code uses the types in `Models`.
- **CS-04** The JSON names of `FuelStationResult` are a contract with `app.js`. If you change a property, change
  the field accessors, the details window, the CSV export and the README in the same commit.

## C#

- **CS-10** Handle null where the data enters. All gov.uk fields are optional. Do not use `!` to hide a warning
  unless the line above proves that the value exists.
- **CS-11** Pass the `CancellationToken` through each async call. Work that many requests share must not use the
  token of one request, because one disconnected browser then cancels the work for all of them.
- **CS-12** Cached objects are shared and read-only. Copy an object before you add data for one request.
- **CS-13** Do not publish cache data and its expiry time as separate fields if code reads them without a lock.
- **CS-14** Catch the exceptions that a call can really throw. For an `HttpClient` with a resilience handler,
  these include `HttpRequestException`, `TaskCanceledException`, `JsonException`, and the Polly types
  `TimeoutRejectedException` and `BrokenCircuitException`.
- **CS-15** An incomplete or empty upstream response is a failure. Do not cache it as a success.
- **CS-16** Only `ApiService` retries gov.uk failures. `Web` must not retry them, because the attempts then multiply.
  `ServiceDefaults` adds retries to each `HttpClient` by default.
- **CS-17** Send every gov.uk call through `SendRateLimitedAsync`, which permits one call at a time.
  `RequestSpacingHandler` spaces the calls. Keep it inside the resilience handler so that it also spaces retries.
- **CS-18** Use structured log templates, not interpolated strings.

## JavaScript (`app.js`)

- **CS-20** Use plain JavaScript in the existing IIFE. Do not add a framework or a build step.
- **CS-21** Attach events with `addEventListener`. Do not use `onclick` attributes or new `window` functions.
- **CS-22** Put a fact that the details window and the CSV export both show in one shared function.
- **CS-23** When a new search starts, ignore the response of the previous search.
- **CS-24** Keep controls usable by keyboard. Keep `aria-sort`, `aria-expanded` and the focus position correct
  after each render.

## Tests

- **CS-30** Each behaviour change has a test that fails without the change.
- **CS-31** Tests do not call gov.uk or Nominatim. In a unit test, use a stub `HttpMessageHandler`.
  In the Aspire test, set `FuelFinderApi__BaseUrl` to a local URL.
- **CS-32** Cover boundary values, missing fields and upstream failure, not only the successful path.

## Comments and documentation

- **CS-40** Comments give the reason: a limit, a workaround or an external rule. Do not repeat the code.
- **CS-41** A number has one source. If the README or a comment repeats a limit, it must agree with the constant.

## Completion check

1. `dotnet build` gives no new warnings.
2. `dotnet format --verify-no-changes` exits with code 0.
3. `dotnet test` passes.
4. You compared the diff with each rule above that applies to the changed files.
