#!/bin/sh
#
# Seeds the Sim.Api instances with the fake auth providers and the shop simulations.
# This is the containerized equivalent of running ./setup.sh (auth.http + shop1.http)
# on the host. It runs once when the stack starts (docker compose up), then exits.
#
# All URLs point at 127.0.0.1 because every service uses host networking, so the
# simulator instances are reachable on the host's loopback interface.

set -e

CART=http://127.0.0.1:5010
PRODUCTS=http://127.0.0.1:5011
PAYMENT=http://127.0.0.1:5012

# --- Wait for the simulator instances to accept requests ---------------------
for base in "$CART" "$PRODUCTS" "$PAYMENT"; do
    echo "Waiting for $base ..."
    until curl -sf -o /dev/null "$base/api/simulations"; do
        sleep 1
    done
done

# --- Fake auth providers (mirrors auth.http) ---------------------------------
curl -sf -X DELETE "$CART/api/auth" > /dev/null

# Demo MSAL provider
curl -sf -X POST "$CART/api/auth" -H 'Content-Type: application/json' -d '{
  "provider": "msal",
  "tenant": "contoso.onmicrosoft.com",
  "clientId": "11111111-2222-3333-4444-555555555555",
  "callback": "http://localhost:3000/auth/callback",
  "scopes": ["openid", "profile", "offline_access", "api://contoso-api/.default"],
  "mockUser": {
    "objectId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
    "upn": "test.user@contoso.com",
    "name": "Test User",
    "roles": ["reader"]
  }
}' > /dev/null

# Generic OAuth provider
curl -sf -X POST "$CART/api/auth" -H 'Content-Type: application/json' -d '{
  "provider": "oauth",
  "clientId": "22222222-3333-4444-5555-666666666666",
  "callback": "http://localhost:3000/oauth/callback",
  "scopes": ["openid", "profile"]
}' > /dev/null

# MyShop demo provider - the callback must match the address MyShop is served on
curl -sf -X POST "$CART/api/auth" -H 'Content-Type: application/json' -d '{
  "provider": "msal",
  "tenant": "contoso.onmicrosoft.com",
  "clientId": "myshop-client",
  "callback": "http://localhost:5260/signin-oidc",
  "additionalCallbacks": ["https://localhost:7015/signin-oidc"],
  "scopes": ["openid", "profile"],
  "mockUser": {
    "upn": "shopper@contoso.com",
    "name": "Shopping User",
    "roles": ["reader", "buyer"]
  }
}' > /dev/null

# Failure demo: invalid_grant on the token endpoint
curl -sf -X POST "$CART/api/auth" -H 'Content-Type: application/json' -d '{
  "provider": "oauth",
  "clientId": "33333333-4444-5555-777777777777",
  "callback": "http://localhost:3000/oauth/callback",
  "failure": "invalid_grant"
}' > /dev/null

# Failure demo: consent_required on the authorize endpoint
curl -sf -X POST "$CART/api/auth" -H 'Content-Type: application/json' -d '{
  "provider": "oauth",
  "clientId": "44444444-5555-6666-888888888888",
  "callback": "http://localhost:3000/oauth/callback",
  "failure": "consent_required",
  "failureStage": "authorize"
}' > /dev/null

# --- Shop simulations (mirrors shop1.http) -----------------------------------
curl -sf -X DELETE "$CART/api/simulations/purge" > /dev/null
curl -sf -X DELETE "$PRODUCTS/api/simulations/purge" > /dev/null
curl -sf -X DELETE "$PAYMENT/api/simulations/purge" > /dev/null

curl -sf -X POST "$CART/api/simulations" -H 'Content-Type: application/json' -d '{
  "route" : "/api/cart",
  "method" : "GET",
  "persistence" : "Always",
  "responseStatusCode" : 200,
  "responseBody": "[\r\n    {\r\n        \"name\": \"Book about Python\",\r\n        \"price\": 55.55\r\n    }\r\n]"
}' > /dev/null

curl -sf -X POST "$PRODUCTS/api/simulations" -H 'Content-Type: application/json' -d '{
  "route" : "/api/products",
  "method" : "GET",
  "persistence" : "Always",
  "responseStatusCode" : 200,
  "responseBody": "[\r\n    {\r\n        \"name\": \"Book about JavaScript\",\r\n        \"price\": 44.44\r\n    },\r\n    {\r\n        \"name\": \"Book about Python\",\r\n        \"price\": 55.55\r\n    },\r\n    {\r\n        \"name\": \"Book about Java\",\r\n        \"price\": 66.66\r\n    },\r\n    {\r\n        \"name\": \"Book about C++\",\r\n        \"price\": 77.77\r\n    },\r\n    {\r\n        \"name\": \"Book about C#\",\r\n        \"price\": 88.88\r\n    }\r\n]"
}' > /dev/null

curl -sf -X POST "$PAYMENT/api/simulations" -H 'Content-Type: application/json' -d '{
  "route" : "/api/payment",
  "method" : "POST",
  "persistence" : "Always",
  "responseStatusCode" : 200,
  "responseBody": "{\"success\": true }"
}' > /dev/null

echo "Seed complete: fake auth providers and shop simulations are registered."
