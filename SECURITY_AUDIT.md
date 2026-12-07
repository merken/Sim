# Security Audit Report — Sim (API Simulator) and MyShop

**Date:** 2026-05-22
**Scope:** All source code in this repository, with these exclusions: `bin/`, `obj/`, and third-party libraries.
**Method:** Manual code review of `src/Sim.Api`, `src/MyShop`, the Dockerfile, and configuration files.

## System Summary

The repository contains two .NET 10 applications:

| Project | Purpose |
|---|---|
| `Sim.Api` | An API simulator. It stores simulation entries in memory and returns stored answers for matching requests. | |
| `MyShop` | A Blazor shop that calls three simulator instances as backend APIs. |

## Findings by Severity

| ID | Severity | Title | Location | Status |
|---|---|---|---|---|
| SEC-01 | High | Unauthenticated purge and data modification | `Sim.Api/Controllers/SimulationsController.cs` | Fixed |
| SEC-02 | High | Denial of service through user-supplied regular expressions | `Sim.Api/SimulationsDataStore.cs` | Fixed |
| SEC-03 | High | Stack traces and internal error details are sent to the client | `Sim.Api/ExceptionHandlingMiddleware.cs` | Fixed |
| SEC-04 | Medium | No limit on request body or file upload size | `Sim.Api/Controllers/SimulationsController.cs` | Fixed |
| SEC-05 | Medium | Unlimited simulated response delay | `Sim.Api/Controllers/DynamicController.cs` | Fixed |
| SEC-06 | Medium | Shared cart state between all users | `MyShop/Business/ConfigureDI.cs` | Not fixed (demo app, out of scope) |
| SEC-07 | Medium | Card data is sent over plain HTTP with no validation | `MyShop/Business/IPaymentService.cs`, `MyShop/Components/Pages/Cart.razor` | Not fixed (demo app, out of scope) |
| SEC-08 | Medium | Client-controlled response content type and file name | `Sim.Api/Controllers/DynamicController.cs` | Fixed (file name sanitizing, nosniff header) |
| SEC-09 | Medium | Swagger UI is enabled in all environments | `Sim.Api/Program.cs` | Fixed |
| SEC-10 | Low | Incomplete route block list (validator bypass) | `Sim.Api/Validators/SimulationsDataEntryModelValidator.cs` | Fixed |
| SEC-11 | Low | Log injection through user-supplied values | Multiple files | Fixed |
| SEC-12 | Low | Docker image runs as root and copies build artifacts | `Sim.Api/Dockerfile` | Fixed |
| SEC-13 | Low | Chunked requests bypass body matching (silent failure) | `Sim.Api/DynamicControllerRouteTransformer.cs` | Fixed |
| SEC-14 | Informational | No rate limiting and no security headers | Both projects | Fixed for Sim.Api |
| SEC-15 | Informational | Test libraries are referenced by the web project | `MyShop/MyShop.csproj` | Not fixed (MyShop, out of scope) |
| SEC-16 | Informational | Culture-dependent string comparison | `Sim.Api/SimulationsDataStore.cs` | Fixed |

All Sim.Api fixes are verified with the test suite (18 tests pass) and live smoke tests.
See the "Remediation Details" section at the end of this report.

---

## SEC-01 — Unauthenticated purge and data modification (High)

**Location:** `src/Sim.Api/Controllers/SimulationsController.cs`

All endpoints are open. There is no authentication and no authorization. Any client that can reach the service can:

- Add simulation entries (`POST /api/simulations`)
- Delete a single entry (`DELETE /api/simulations`)
- Delete **all** entries (`DELETE /api/simulations/purge`)

An attacker can also register entries that return false data on routes that the real API serves. This can mislead other consumers of the simulator.

**Recommendation:**
- Add authentication (for example, an API key in a header, checked by a middleware).
- At minimum, protect `purge` and `delete`, because they destroy data.
- If the simulator only runs on a private network, document this requirement clearly.

---

## SEC-02 — Denial of service through user-supplied regular expressions (High)

**Location:** `src/Sim.Api/SimulationsDataStore.cs` (`FindByBodyRegex`, `FindEntry`)

1. Users can register a `BodyRegex`. The application runs this regex on every incoming request body and route. A crafted regex can cause catastrophic backtracking. This will block a thread and stop the service from answering other requests (ReDoS, CWE-1333).
2. The code does not validate the regex at registration time. An invalid regex will throw an exception at match time. This produces a 500 error on every request.

```csharp
var regex = new Regex(entry.Value.BodyRegex);
if (regex.IsMatch(body)) ...
```

**Recommendation:**
- Validate the regex at registration time with `Regex.TryGetMatchTimeout` or a compile test.
- Always set a match timeout: `new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1))`.
- Reject simple nested-quantifier patterns, or accept this risk and document it.

---

## SEC-03 — Stack traces and internal error details are sent to the client (High)

**Location:** `src/Sim.Api/ExceptionHandlingMiddleware.cs`

For unknown exceptions, the middleware puts the exception message and the full stack trace into the response:

```csharp
var message = exception.Message;
message += System.Environment.NewLine + exception.StackTrace;
```

Stack traces can show internal file paths, class names, library versions, and code structure. This helps an attacker (CWE-209).

**Recommendation:** Return a generic error message and a correlation ID. Write the full exception only to the server log.

---

## SEC-04 — No limit on request body or file upload size (Medium)

**Location:** `src/Sim.Api/Controllers/SimulationsController.cs` (`AddSimulationFile`)

- The application copies the whole uploaded file into memory: `await file.CopyToAsync(stream)`. There is no size check.
- `Kestrel` request body limits and `[RequestSizeLimit]` are not configured.
- The check `if (file.Length < 0)` can never be true. So an empty file will be accepted. This is also a logic bug.
- Entries with `Persistence = Always` never expire. Memory use will grow without a limit.

**Recommendation:**
- Set `MaxRequestBodySize` in Kestrel options.
- Add a maximum file size check before copying.
- Fix the empty-file check (`file.Length == 0` or `file == null`).
- Add a maximum entry count or an expiry policy for stored entries.

---

## SEC-05 — Unlimited simulated response delay (Medium)

**Location:** `src/Sim.Api/Controllers/DynamicController.cs` (`GetEntry`) and the validator

`TimeoutInMs` is an arbitrary integer. The validator does not check it. A registered delay can be very large (for example, more than 24 days in milliseconds). Each delayed request holds a connection and a task. An attacker can exhaust server resources.

**Recommendation:** Validate a maximum value (for example, 30000 ms) in `SimulationsDataEntryModelValidator`.

---

## SEC-06 — Shared cart state between all users (Medium)

**Location:** `src/MyShop/Business/ConfigureDI.cs`

```csharp
services.AddSingleton<Cart>();
```

`Cart` is a singleton. All users share one cart object and one `WasCartFetched` flag. One user can see, change, or empty the cart of another user. This is a data isolation failure (CWE-641 style design flaw). It also corrupts test results, because the simulator tests will see mixed data.

**Recommendation:** Store the cart per user. Use `AddScoped<Cart>` with a per-session identifier, or `CircuitHandler` state in Blazor.

---

## SEC-07 — Card data is sent over plain HTTP with no validation (Medium)

**Location:** `src/MyShop/Business/IPaymentService.cs`, `src/MyShop/Components/Pages/Cart.razor`

- The payment API address in `appsettings.json` is `http://localhost:5012`. Card numbers travel in plain-text JSON. Any network observer can read the card data.
- The application does not validate the card number format.
- The full card number stays in a component property and is sent to the backend. There is no masking, no truncation, and no tokenization. If the payment service logs requests, the card number will end up in logs (PCI DSS risk).

**Recommendation:**
- Use HTTPS between MyShop and the payment service.
- Validate the card number (Luhn check, length).
- Send only the last 4 digits for display, and use a tokenized payload for payment.

---

## SEC-08 — Client-controlled response content type and file name (Medium)

**Location:** `src/Sim.Api/Controllers/DynamicController.cs`

```csharp
if (entry.File != null)
    return File(entry.File, entry.ResponseContentType, entry.FileName);
```

Anyone can register an entry that returns an arbitrary content type (for example `text/html`) and file name. The simulator will then serve attacker-controlled HTML or a script from the API origin. If a browser opens this response, this becomes stored cross-site scripting (XSS) in the simulator origin.

The validator also allows an arbitrary `ResponseContentType`.

**Recommendation:**
- Restrict content types to a safe list, or force `Content-Disposition: attachment`.
- Add `X-Content-Type-Options: nosniff` to all responses.
- Reject content types that contain `html`, `svg`, or `script`.

---

## SEC-09 — Swagger UI is enabled in all environments (Medium)

**Location:** `src/Sim.Api/Program.cs`

`app.UseSwagger()` and `app.UseSwaggerUI()` run outside the environment check. The full API surface stays documented in production deployments. The `OutOfTape` and `GetEntry` endpoints are also reachable without any access control.

**Recommendation:** Enable Swagger only when `!app.Environment.IsProduction()`, or protect it with authentication.

---

## SEC-10 — Incomplete route block list (Low)

**Location:** `src/Sim.Api/Validators/SimulationsDataEntryModelValidator.cs`

The block list checks exact strings only:

```csharp
DisallowedRoutes.Contains(model.Route.ToLower())
```

Variants can bypass this list:

- Trailing slash: `/api/simulations/`
- Sub-paths: `/api/simulations/file/upload`
- Different casing combined with extra characters, such as double slashes: `//api/simulations`

ASP.NET routing is tolerant of trailing slashes and case, so a registered entry can shadow a real controller route in some path variants.

**Recommendation:** Normalize the route first (trim, lowercase, remove trailing slash and duplicate slashes). Then check with `StartsWith` for the protected prefixes.

---

## SEC-11 — Log injection through user-supplied values (Low)

**Location:** `DynamicControllerRouteTransformer.cs`, `SimulationsController.cs`, `SimulationsDataStore.cs`

Routes, tapes, query strings, and header values go directly into log messages. A value that contains newlines can forge log entries (CWE-117). Structured logging reduces this risk, but header values like `X-Simulator-Tape` are logged as-is.

**Recommendation:** Strip or replace control characters (`\r`, `\n`) before logging. Limit the logged length.

---

## SEC-12 — Docker image runs as root and copies build artifacts (Low)

**Location:** `src/Sim.Api/Dockerfile`

- `COPY . .` copies `bin/`, `obj/`, and local configuration into the build context and build image. There is no `.dockerignore` in the repository.
- The final image has no `USER` instruction, so the application runs as root.
- `ARG auth=pat` is not used. It suggests that a build argument for credentials existed at some time. Please remove it to avoid future misuse.
- There is no `HEALTHCHECK`.

**Recommendation:**
- Add a `.dockerignore` with `bin/`, `obj/`, `.git/`.
- Add `USER $APP` in the final stage.
- Remove the unused `ARG`.

---

## SEC-13 — Chunked requests bypass body matching (Low)

**Location:** `src/Sim.Api/DynamicControllerRouteTransformer.cs` (`PeekBody`)

```csharp
var buffer = new byte[Convert.ToInt32(request.ContentLength)];
```

- If `Content-Length` is null (chunked transfer), the buffer size is 0 and body matching silently fails.
- A very large `Content-Length` causes a large single allocation. A negative value throws `OverflowException`.

**Recommendation:** Use `request.BodyReader` with a bounded buffer (for example, 64 KB). Reject or ignore bodies that are larger than the limit.

---

## SEC-14 — No rate limiting and no security headers (Informational)

Neither project uses rate limiting middleware, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, or CSP. `AllowedHosts` is `*`, so host header spoofing is possible. Sim.Api uses HTTPS redirection only outside production and has no HSTS.

**Recommendation:** Add `AddRateLimiter()` and a security-headers middleware. Set `AllowedHosts` to known hosts in production.

---

## SEC-15 — Test libraries are referenced by the web project (Informational)

**Location:** `src/MyShop/MyShop.csproj`

`Moq` (4.21.0) and `NSubstitute` (6.2.0) are referenced by the web project, not by the test project. This increases the package surface and the attack surface unnecessarily.

**Recommendation:** Remove these references, or move them to `Sim.Api.Tests`.

---

## SEC-16 — Culture-dependent string comparison (Informational)

**Location:** `src/Sim.Api/SimulationsDataStore.cs`

```csharp
String.Equals(parameter, entry, StringComparison.CurrentCultureIgnoreCase)
```

Query matching depends on the server culture. Different servers can select different entries for the same request (for example, the Turkish dotless-i problem). Use `StringComparison.OrdinalIgnoreCase`.

---

## Positive Observations

- Input validation exists for methods and status codes (`AllowedMethods`, status code range check).
- `ConcurrentDictionary` is used for the in-memory cache, so basic thread safety is present.
- MyShop uses antiforgery middleware and HTTPS redirection.
- Razor components use default output encoding. No `MarkupString` or `@Raw` usage was found.
- No hardcoded secrets, passwords, or connection strings were found in the repository.
- Package versions are recent (`.NET 10`, Swashbuckle 10.x).

## Suggested Priority Order

1. SEC-02 (ReDoS) and SEC-03 (stack trace leak) — small code changes, big impact.
2. SEC-01 (authentication for destructive endpoints).
3. SEC-04, SEC-05 (resource limits).
4. SEC-08 and SEC-09 (response handling and Swagger exposure).
5. SEC-06 and SEC-07 (MyShop data isolation and card data).
6. All remaining low and informational items.

---

## Remediation Details (Sim.Api)

All items below are implemented and verified. MyShop items (SEC-06, SEC-07, SEC-15) are not changed, because MyShop is a demo app.

### New configuration (appsettings.json, section `Simulator`)

| Setting | Default | Purpose |
|---|---|---|
| `ApiKey` | empty | Protects POST/DELETE on `/api/simulations`. Clients send the key in the `X-Simulator-Key` header. Empty = protection is off and a startup warning is logged. |
| `MaxRequestBodyBytes` | 10485760 (10 MB) | Kestrel request body limit. |
| `MaxFileBytes` | 10485760 (10 MB) | Maximum uploaded file size per simulation entry. |
| `MaxEntries` | 10000 | Maximum number of stored entries. |
| `RateLimitPerMinute` | 1000 | Fixed-window rate limit per client IP, applied to the dynamic simulator endpoints. Returns 429 when the limit is exceeded. |

### SEC-01 — API key authentication
- New middleware: `src/Sim.Api/Security/ApiKeyMiddleware.cs`.
- It protects all POST and DELETE requests on `/api/simulations` when `Simulator:ApiKey` is set.
- The key comparison uses a fixed-time compare to prevent timing attacks.
- GET (read) requests stay open, so existing read workflows do not break.
- When no key is configured, the application logs a warning at startup.

### SEC-02 — Regex safety
- `BodyRegex` is validated at registration time. An invalid regex returns 400.
- All matching uses a precompiled `Regex` with a 1 second match timeout (`SimulatorDataEntry.CompiledBodyRegex`). This stops catastrophic backtracking.

### SEC-03 — Error handling
- `ExceptionHandlingMiddleware` now logs the full exception on the server with a logger.
- The client only gets: "An internal error occurred. Check the server logs for details." No stack trace, no internal message.

### SEC-04 — Resource limits
- Kestrel `MaxRequestBodySize` is set from configuration.
- File upload: the empty-file check is fixed (`file is null || file.Length == 0`), and the file size is checked against `MaxFileBytes` before the copy into memory.
- Entry count is limited by `MaxEntries`; adding beyond the limit returns 400.

### SEC-05 — Timeout limit
- `TimeoutInMs` must be between 0 and 30000 ms. Values outside this range return 400.

### SEC-08 — Response safety
- File names are sanitized: path segments are removed and control characters are replaced (`DynamicController.SanitizeFileName`).
- All responses now carry `X-Content-Type-Options: nosniff` and `X-Frame-Options: DENY` (`SecurityHeadersMiddleware`).
- Content types with control characters are rejected at registration.
- Residual risk (accepted): the simulator can still return `text/html` content by design. Do not expose the simulator on a public address.

### SEC-09 — Swagger
- `UseSwagger` and `UseSwaggerUI` now run only outside production.

### SEC-10 — Route block list
- The validator normalizes the route (lowercase, collapse duplicate slashes, remove trailing slash) and checks protected prefixes (`/swagger`, `/api/simulations`).
- The data store applies the same trailing-slash normalization when matching routes.

### SEC-11 — Log sanitizing
- New helper: `src/Sim.Api/Security/LogSanitizer.cs`. It replaces control characters with `?` and caps the length at 200 characters.
- It is used for routes, tapes, and query strings in all log statements.

### SEC-12 — Docker hardening
- New `src/.dockerignore` excludes `bin/`, `obj/`, IDE folders, and test files from the build context.
- The final image runs as the non-root user (`USER $APP`).
- The unused `ARG auth=pat` is removed.

### SEC-13 — Body peeking
- `PeekBody` now uses a bounded streaming read (max 1 MB) instead of one allocation based on `Content-Length`. Chunked requests (no `Content-Length`) are now matched correctly.

### SEC-14 — Rate limiting and headers (Sim.Api)
- Fixed-window rate limiter: 1000 requests per minute per client IP (configurable). Applied to the dynamic simulator endpoints.
- Security headers middleware adds `X-Content-Type-Options` and `X-Frame-Options` to all responses.
- Not changed: `AllowedHosts: *` (containers usually need this). Set specific hosts when you deploy the simulator on a shared network.

### SEC-16 — String comparison
- Query parameter matching now uses `StringComparison.OrdinalIgnoreCase` instead of `CurrentCultureIgnoreCase`.

### Verification
- Test suite: 48 of 48 tests pass (`dotnet test`), including 30 new security tests in `src/Sim.Api.Tests/SecurityTests.cs`:
  - SEC-01: 401 without key, 401 with wrong key, 401 for purge without key, 200 with correct key, read access stays open, open mode when no key is configured.
  - SEC-02: invalid regex rejected (400); ReDoS pattern `(a+)+$` completes quickly and is treated as "no match" (404, no hang).
  - SEC-03: middleware unit test confirms no exception message or stack trace in the response, and that the full exception is logged on the server.
  - SEC-04: entry limit rejects extra entries (400); empty file rejected (400); oversized file rejected (400).
  - SEC-05: oversized and negative timeouts rejected (400).
  - SEC-08: path traversal in file name is sanitized to the base name; control characters in file names rejected (400).
  - SEC-09: Swagger returns 404 in Production and 200 in Development.
  - SEC-10: block list variants rejected (`//api//simulations//`, `/API/SIMULATIONS/`, `/api/simulations/`, `/swagger/anything`).
  - SEC-11: LogSanitizer unit tests (control characters replaced, length capped, null safe).
  - SEC-13: chunked request (no Content-Length) matches the body regex correctly.
  - SEC-16: query matching works under the Turkish culture (tr-TR), proving ordinal ignore-case comparison.
- During testing, one more bug was found and fixed: `ExceptionHandlingMiddleware` did not set the HTTP status code for unexpected exceptions, so clients received HTTP 200 with error JSON. The middleware now always sets the status code.
- Earlier smoke tests also confirmed: `nosniff` header present, invalid persistence returns 400 (was 500), and the startup warning is logged when no API key is set.