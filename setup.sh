#!/usr/bin/env bash
#
# Sets up the Sim.Api simulator environment with httprunner.
#
# Runs the setup requests from:
#   auth.http  - fake MSAL/OAuth auth providers on the cart simulator (5010)
#   shop1.http - basic shop simulations (cart 5010, products 5011, payment 5012)
#
# Requirements:
#   - httprunner: https://github.com/christianhelle/httprunner
#   - three Sim.Api instances on ports 5010, 5011 and 5012 (see README.md)
#
# Usage:
#   ./setup.sh              run the setup
#   ./setup.sh --verbose    extra flags are passed through to httprunner

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# --- Check that httprunner is installed ------------------------------------
if ! command -v httprunner >/dev/null 2>&1; then
    echo "ERROR: httprunner is not installed." >&2
    echo "Install it with:" >&2
    echo "  curl -fsSL https://christianhelle.com/httprunner/install | bash" >&2
    echo "Or see https://github.com/christianhelle/httprunner" >&2
    exit 1
fi

# --- Check that the simulator instances are running -------------------------
# A connection failure produces HTTP code 000; any other code means the
# instance is up (even when it answers with 401 because an API key is set).
for port in 5010 5011 5012; do
    code=$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 "http://localhost:$port/api/simulations" || true)
    if [ "$code" = "000" ]; then
        echo "ERROR: no Sim.Api instance is answering on http://localhost:$port" >&2
        echo "Start the three simulator containers first (see README.md):" >&2
        echo "  docker run -d -p 5010:8080 --name cartapi sim" >&2
        echo "  docker run -d -p 5011:8080 --name productsapi sim" >&2
        echo "  docker run -d -p 5012:8080 --name payment sim" >&2
        exit 1
    fi
    echo "Simulator on port $port is up."
done

# --- Run the setup files ----------------------------------------------------
echo
if ! httprunner "$SCRIPT_DIR/auth.http" "$SCRIPT_DIR/shop1.http" --no-banner --no-telemetry "$@"; then
    echo
    echo "ERROR: setup failed - see the httprunner output above." >&2
    exit 1
fi

echo
echo "Setup complete. Start MyShop (dotnet run --project src/MyShop) and sign in"
echo "to try the fake sign-in flow against the registered providers."
