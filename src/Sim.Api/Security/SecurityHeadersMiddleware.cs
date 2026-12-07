namespace Sim.Api.Security;

/// <summary>
/// Adds basic security headers to all responses.
/// </summary>
public class SecurityHeadersMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext httpContext)
    {
        httpContext.Response.OnStarting(() =>
        {
            if (!httpContext.Response.HasStarted)
            {
                httpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
                httpContext.Response.Headers["X-Frame-Options"] = "DENY";
            }

            return Task.CompletedTask;
        });

        await next(httpContext);
    }
}
