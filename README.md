# Sim, an API Simulator 

## Run the demo stack with Docker Compose

`compose.yaml` runs the whole demo in one command: three Sim.Api instances
(CartApi, ProductsApi, PaymentApi), the MyShop Blazor app, and a one-shot seeder
that registers the fake auth providers and the shop1 simulations.

```
docker compose up -d --build
```

Open http://localhost:5260 and click **Sign in**. The services:

| Service | Address |
|---|---|
| CartApi simulator | http://localhost:5010 |
| ProductsApi simulator | http://localhost:5011 |
| PaymentApi simulator | http://localhost:5012 |
| MyShop | http://localhost:5260 |

Every service uses host networking, so the browser and the MyShop container reach the
same `localhost` auth URLs. The simulator builds its OIDC discovery document from the
request host, so MyShop's `appsettings.json` works as-is. Host networking requires
OrbStack, Docker Desktop 4.29+, or Linux.

The `seed` service runs `docker/seed.sh` once at startup and then exits. It is the
containerized equivalent of `./setup.sh`, so you do not need to seed by hand. All
simulator data is in memory and is recreated on each `docker compose up`.

MyShop encrypts the sign-in cookie and the antiforgery token with an ASP.NET Core
Data Protection key ring. The stack stores that key ring in the named volume
`myshop-dataprotection`. A container restart or rebuild keeps you signed in and
avoids "key ... was not found in the key ring" errors. The volume survives
`docker compose down` and `up`. Only `docker compose down -v` deletes it and signs
you out.

Stop the stack with `docker compose down`.

## Run the simulator and MyShop manually

Build the sim docker image from the ./src/Sim.Api directory:

```
docker build -f Dockerfile -t sim .
```

Run 3 containers for the CartApi, ProductsApi and PaymentApi:
```
docker run -d -p 5010:8080 --name cartapi sim
```

```
docker run -d -p 5011:8080 --name productsapi sim
```

```
docker run -d -p 5012:8080 --name payment sim
```

After that you can run the MyShop project:
```
dotnet run --project ./src/MyShop
```

There are 2 scenarios for the shop:
- shop1.http (default scenario)
- shop2.http (pricey cart, 3x payment failure)

Setup all the calls shop scenario you prefer.

Or set up the default scenario together with the fake auth providers in one go,
using [httprunner](https://github.com/christianhelle/httprunner):

```
./setup.sh
```

The script checks that the three simulator containers are running and then executes
`auth.http` (fake auth providers) and `shop1.http` (shop simulations). The
interactive sign-in flow lives in `auth-flow.http` - run those requests manually
once the providers are registered.

For the sign-in demo against a fake auth provider, see "Fake auth providers" → "MyShop demo".

## Security configuration (Sim.Api)

All settings are optional and live in the `Simulator` section of `appsettings.json` (or environment variables, e.g. `Simulator__ApiKey`):

| Setting | Default | Description |
|---|---|---|
| `ApiKey` | empty | When set, POST and DELETE on `/api/simulations` and `/api/auth` need the `X-Simulator-Key` header. |
| `MaxRequestBodyBytes` | 10 MB | Request body limit. |
| `MaxFileBytes` | 10 MB | Maximum uploaded file size. |
| `MaxEntries` | 10000 | Maximum number of stored simulation entries. |
| `RateLimitPerMinute` | 1000 | Rate limit per client IP for simulated routes. |

Example with protection enabled:

```bash
docker run -d -p 5010:8080 -e Simulator__ApiKey=my-secret --name cartapi sim

curl -X POST http://localhost:5010/api/simulations \
  -H "X-Simulator-Key: my-secret" \
  -H "Content-Type: application/json" \
  -d '{"route":"/example","method":"GET","persistence":"Once","responseStatusCode":200,"responseBody":"ok"}'
```

Swagger UI is only available outside the Production environment.

## Fake auth providers (MSAL / OAuth)

Sim.Api can fake Microsoft (MSAL) and generic OAuth 2.0 providers. Apps under test authenticate
against the simulator instead of a real provider such as `login.microsoftonline.com`.
See `auth.http` for the setup requests and `auth-flow.http` for the interactive sign-in flow.

### Setup

Register a provider on the separate `/api/auth` route. The `callback` field is the redirect URI
of the app under test. The authorize endpoint only redirects to this address. Write operations
follow the same `Simulator:ApiKey` protection as `/api/simulations`.

| Method | Route | Description |
|---|---|---|
| `POST` | `/api/auth` | Register a fake provider (returns the provider id). |
| `GET` | `/api/auth` | List registered providers. |
| `DELETE` | `/api/auth/{id}` | Remove one provider and its codes/tokens. |
| `DELETE` | `/api/auth` | Remove all providers (purge). |

Key setup fields:

| Field | Default | Description |
|---|---|---|
| `provider` | required | `msal` or `oauth`. |
| `tenant` | required for `msal` | Tenant segment of the MSAL authority URL. |
| `clientId` | required | Client id validated on authorize and token. |
| `callback` | required | Redirect URI of the app under test. Absolute http/https URL. |
| `additionalCallbacks` | empty | Extra allowed redirect URIs. |
| `scopes` | empty | Allowed scopes. Empty accepts any scope. |
| `mockUser` | generated | Identity claims (`objectId`, `upn`, `name`, `roles`, `extraClaims`). |
| `accessTokenLifetimeSeconds` | 3600 | Access token lifetime (1 to 86400). |
| `codeLifetimeSeconds` | 300 | Authorization code lifetime (1 to 3600). |
| `signTokens` | `true` for msal, `false` for oauth | Access token format: signed JWT or opaque. |
| `pkceRequired` | `true` for msal, `false` for oauth | Require PKCE (S256) on authorize. |
| `failure` | empty | Force an OAuth error, e.g. `invalid_grant`, `server_error`. |
| `failureStage` | `token` | Apply `failure` to `authorize` or `token`. |
| `forceExpiredTokens` | false | Issue already-expired access tokens. |
| `timeoutInMs` | 0 | Artificial delay (0 to 30000). |

### Runtime endpoints

MSAL provider (per tenant). Point the MSAL authority at `{sim}/auth/msal/{tenant}`:

| Method | Route | Purpose |
|---|---|---|
| `GET` | `/auth/msal/{tenant}/v2.0/.well-known/openid-configuration` | OIDC discovery. |
| `GET` | `/auth/msal/{tenant}/oauth2/v2.0/authorize` | Redirect to the callback with a code. |
| `POST` | `/auth/msal/{tenant}/oauth2/v2.0/token` | Code, refresh, and client_credentials grants. |
| `GET` | `/auth/msal/{tenant}/discovery/v2.0/keys` | JWKS public keys. |
| `GET` | `/auth/msal/{tenant}/oidc/userinfo` | Mock user claims. |

Generic OAuth provider:

| Method | Route | Purpose |
|---|---|---|
| `GET` | `/auth/oauth/authorize` | Redirect to the callback with a code. |
| `POST` | `/auth/oauth/token` | Code, refresh, and client_credentials grants. |
| `GET` | `/auth/oauth/userinfo` | Mock user claims. |

Plain OIDC aliases also work: `/auth/msal/{tenant}/.well-known/openid-configuration`,
`/authorize`, and `/token`.

### Tokens and grants

The token endpoint accepts form-encoded bodies (RFC 6749) and JSON. It supports three grants:

| Grant | Needs callback | Returns |
|---|---|---|
| `authorization_code` | yes | Access token, id token (MSAL, or OAuth with the `openid` scope), refresh token. |
| `refresh_token` | no | New access token and a rotated refresh token. No id token. |
| `client_credentials` | no | Access token only. Covers service-to-service auth tests. |

Token formats:

- `signTokens: true` (default for `msal`): the access token is an RS256-signed JWT.
  MSAL access tokens carry AAD-style claims (`oid`, `upn`, `tid`, `scp`, `appid`, `azp`, `ver`).
  The audience is the resource of the first `api://` scope, otherwise the client id.
- `signTokens: false` (default for `oauth`): the access token is an opaque random value.
  The userinfo endpoint resolves it from the store.
- Id tokens are always signed JWTs when issued. They echo `nonce` and carry `iss`, `aud`, `exp`.
  The `iss` matches the discovery issuer, so MSAL validation passes.
- The simulator publishes one RSA key per provider at the JWKS endpoint (`kid` in the token header).

### Failure simulation

`failure` forces a fixed OAuth error on one stage (`failureStage`: `authorize` or `token`, default `token`):

| Failure | HTTP status |
|---|---|
| `invalid_request`, `invalid_client`, `invalid_scope`, `unauthorized_client`, `unsupported_grant_type`, `invalid_grant`, `consent_required` | 400 |
| `server_error` | 500 |
| `temporarily_unavailable` | 503 |

Use `forceExpiredTokens` to issue access tokens whose `exp` is already in the past, to test refresh
logic. Use `timeoutInMs` to add an artificial delay (max 30 s, same limit as simulation entries).

### Flow

1. `POST /api/auth` registers the provider with the app's redirect URI in `callback`.
2. The app calls `authorize` with `client_id`, `redirect_uri`, `state`, `nonce`, and PKCE.
3. The simulator validates the request and redirects to `callback?code=...&state=...`.
4. The app (or a headless test harness reading the `Location` header) calls `token` with the code.
5. The simulator returns signed or opaque access tokens, plus id and refresh tokens.
6. The app calls the simulated API with the Bearer token. Simulation entries serve those responses.

### MyShop demo

MyShop signs in against a fake provider. It uses the standard OpenIdConnect handler, so the
simulator serves standard OIDC: discovery, authorize with PKCE, token, and JWKS. The handler
validates the id_token signature against the simulator's JWKS keys.

1. Start a Sim.Api instance and register the demo provider (see `auth.http`,
   "Register the MyShop demo provider"). The `callback` must match the address you open
   MyShop with. The http profile uses `http://localhost:5260/signin-oidc`.
2. Run MyShop: `dotnet run --project ./src/MyShop` (http profile, port 5260).
3. Open `/cart`. The shop challenges the request and redirects to the fake provider.
   After the code exchange, MyShop signs you in with a cookie and returns to `/cart`.
4. The navigation menu shows the signed-in user's name and roles from the fake tokens (`mockUser` claims).

Configuration lives in the `Auth` section of `src/MyShop/appsettings.json`:

| Setting | Description |
|---|---|
| `Authority` | The fake provider authority, e.g. `http://localhost:5010/auth/msal/contoso.onmicrosoft.com`. |
| `ClientId` | The `clientId` of the registered provider. |

### Notes

- Everything is in memory. Restarting the simulator clears providers, codes, and tokens.
- Codes and refresh tokens are single use. Refresh tokens rotate on exchange.
- A `redirect_uri` mismatch returns an error and never redirects (no open redirect).
  Register extra addresses in `additionalCallbacks`.
- Errors follow the RFC 6749 shape: `{"error": "...", "error_description": "..."}`.
- The simulator does not enforce client secrets. Any secret is accepted, or none at all.
- `client_id` is required on authorize and token requests.
- MSAL expects an HTTPS authority, with common exceptions for localhost.
- Routes under `/auth` and `/api/auth` are reserved. Simulation entries cannot use them.
- Headless tests need no browser: call `authorize` directly and read the `code` from the
  `Location` header.
