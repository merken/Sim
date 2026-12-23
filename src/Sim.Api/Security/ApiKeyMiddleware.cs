using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace Sim.Api.Security;

/// <summary>
/// Protects the management endpoints (POST/DELETE on /api/simulations and /api/auth) with an API key.
/// The key is read from configuration: "Simulator:ApiKey".
/// If no key is configured, the check is disabled (development mode) and a warning is logged.
/// </summary>
public class ApiKeyMiddleware(RequestDelegate next, IConfiguration configuration)
{
    public const string ApiKeyHeaderName = "X-Simulator-Key";

    private static readonly string[] ManagementPathPrefixes =
    [
        "/api/simulations",
        "/api/auth"
    ];

    public async Task InvokeAsync(HttpContext httpContext)
    {
        var configuredKey = configuration["Simulator:ApiKey"];

        if (string.IsNullOrEmpty(configuredKey))
        {
            await next(httpContext);
            return;
        }

        var path = httpContext.Request.Path.Value ?? string.Empty;
        var isManagementEndpoint = ManagementPathPrefixes.Any(prefix =>
            path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var isWriteOperation =
            HttpMethods.IsPost(httpContext.Request.Method) || HttpMethods.IsDelete(httpContext.Request.Method);

        if (isManagementEndpoint && isWriteOperation)
        {
            var providedKey = httpContext.Request.Headers[ApiKeyHeaderName].ToString();

            if (!KeysEqual(configuredKey, providedKey))
            {
                httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await httpContext.Response.WriteAsJsonAsync(new ProblemDetails
                {
                    Status = StatusCodes.Status401Unauthorized,
                    Title = "Unauthorized",
                    Detail = $"Missing or invalid '{ApiKeyHeaderName}' header"
                });
                return;
            }
        }

        await next(httpContext);
    }

    private static bool KeysEqual(string configuredKey, string providedKey)
    {
        if (string.IsNullOrEmpty(providedKey))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(configuredKey),
            Encoding.UTF8.GetBytes(providedKey));
    }
}
