using Microsoft.AspNetCore.Mvc;
using Sim.Api.Validators;

namespace Sim.Api;

internal class OutOfTapeException(string tape) : Exception(tape);

public class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext httpContext)
    {
        try
        {
            await next(httpContext);
        }
        catch (Exception exception)
        {
            CancellationToken cancellationToken = httpContext.RequestAborted;
            ProblemDetails problemDetails;
            var extensions =
                new Dictionary<string, object> { };
            switch (exception)
            {
                case OutOfTapeException:
                    problemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status400BadRequest,
                        Title = "Out of tape",
                        Detail = exception.Message,
                        Extensions = extensions
                    };
                    httpContext.Response.StatusCode = problemDetails.Status.Value;
                    break;
                case ValidationException:
                    problemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status400BadRequest,
                        Title = "Bad request",
                        Detail = exception.Message,
                        Extensions = extensions
                    };
                    httpContext.Response.StatusCode = problemDetails.Status.Value;
                    break;

                default:
                    // Log the full exception details on the server only.
                    // The client gets a generic message (no stack trace, no internal paths).
                    logger.LogError(exception, "Unhandled exception for {method} {path}",
                        httpContext.Request.Method, httpContext.Request.Path);
                    problemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status500InternalServerError,
                        Title = "Server error",
                        Detail = "An internal error occurred. Check the server logs for details.",
                        Extensions = extensions
                    };
                    break;
            }

            if (httpContext.Response.HasStarted)
                return;

            httpContext.Response.StatusCode = problemDetails.Status.Value;

            await httpContext.Response
                .WriteAsJsonAsync(problemDetails, cancellationToken);
        }
    }
}
