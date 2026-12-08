# Sim, an API Simulator 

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

Setup all the calls in the shop.http file.

## Security configuration (Sim.Api)

All settings are optional and live in the `Simulator` section of `appsettings.json` (or environment variables, e.g. `Simulator__ApiKey`):

| Setting | Default | Description |
|---|---|---|
| `ApiKey` | empty | When set, POST and DELETE on `/api/simulations` need the `X-Simulator-Key` header. |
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
