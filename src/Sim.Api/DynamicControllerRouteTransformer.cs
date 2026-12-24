using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Sim.Api.Security;

namespace Sim.Api;

public class DynamicControllerRouteTransformer(
    ISimulationsDataStore simulationsDataStore,
    ILogger<DynamicControllerRouteTransformer> logger)
    : DynamicRouteValueTransformer
{
    private static readonly string[] KnownControllerRoutes =
        typeof(DynamicControllerRouteTransformer).Assembly
            .GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Controller)))
            .Select(t =>
                (
                    t.GetCustomAttributes(typeof(RouteAttribute), false).FirstOrDefault()
                        as RouteAttribute
                )?.Template
            )
            .Where(template => template is not null)
            .Select(template => template!)
            .ToArray()
            .Concat(["api/simulations/purge"])
            .ToArray();

    private bool IsSwaggerRoute(string route)
    {
        return route.StartsWith("swagger", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsReservedAuthRoute(string route)
    {
        return route.StartsWith("auth/", StringComparison.OrdinalIgnoreCase) ||
               route.StartsWith("api/auth", StringComparison.OrdinalIgnoreCase) ||
               route.Equals("auth", StringComparison.OrdinalIgnoreCase) ||
               route.Equals("api/auth", StringComparison.OrdinalIgnoreCase);
    }

    public override async ValueTask<RouteValueDictionary> TransformAsync(
        HttpContext httpContext,
        RouteValueDictionary values
    )
    {
        if (values["route"] == null)
            throw new NotSupportedException($"No route found");
        var route = values["route"].ToString();
        if (KnownControllerRoutes.Any(r => r == route))
            return values;

        if (IsSwaggerRoute(route))
        {
            logger.LogInformation("Swagger route detected: {route}", LogSanitizer.Sanitize(route));
            return values;
        }

        // Reserved for the fake auth provider controllers. Literal controller routes
        // win over the catch-all, so the dynamic endpoint only sees these during matching.
        if (IsReservedAuthRoute(route))
            return values;

        var tape = httpContext.Request.Headers["X-Simulator-Tape"];
        if (!String.IsNullOrEmpty(tape))
            logger.LogInformation("Tape detected: {tape}", LogSanitizer.Sanitize(tape));

        var body = await PeekBody(httpContext.Request);
        var entryResult = await simulationsDataStore.FindEntry(
            route,
            httpContext.Request.Method,
            body,
            httpContext.Request.Query,
            tape,
            httpContext.RequestAborted
        );

        if (entryResult.OutOfTape)
        {
            values = new RouteValueDictionary
            {
                ["controller"] = "Dynamic",
                ["action"] = "OutOfTape",
                ["tape"] = entryResult.Tape
            };
            return values;
        }

        if (!entryResult.HasResult)
        {
            logger.LogInformation("No entry found for {route} {method} {tape} {query}",
                LogSanitizer.Sanitize(route), httpContext.Request.Method,
                LogSanitizer.Sanitize(tape), LogSanitizer.Sanitize(httpContext.Request.Query.ToString()));
            return values;
        }

        values = new RouteValueDictionary
        {
            ["controller"] = "Dynamic",
            ["action"] = "GetEntry",
            ["id"] = entryResult.Id
        };

        logger.LogInformation("Matching entry found for {route} {method} {tape} {query} {id}",
            LogSanitizer.Sanitize(route), httpContext.Request.Method,
            LogSanitizer.Sanitize(tape), LogSanitizer.Sanitize(httpContext.Request.Query.ToString()),
            entryResult.Id);

        return values;
    }

    // Maximum number of body bytes that are read for regex matching.
    private const int MaxPeekBytes = 1024 * 1024; // 1 MB

    private static async Task<string> PeekBody(HttpRequest request)
    {
        try
        {
            request.EnableBuffering();
            using var bufferStream = new MemoryStream();
            var buffer = new byte[81920];
            int bytesRead;
            while (
                bufferStream.Length < MaxPeekBytes &&
                (bytesRead = await request.Body.ReadAsync(buffer)) > 0
            )
            {
                bufferStream.Write(buffer, 0, bytesRead);
            }

            return Encoding.UTF8.GetString(bufferStream.GetBuffer(), 0, (int)bufferStream.Length);
        }
        finally
        {
            request.Body.Position = 0;
        }
    }
}
