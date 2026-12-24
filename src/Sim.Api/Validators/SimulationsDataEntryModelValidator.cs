using System.Text.RegularExpressions;
using Sim.Api.Controllers;

namespace Sim.Api.Validators;

public static class RouteValidations
{
    public static List<string> AllowedMethods = new()
    {
        "GET",
        "POST",
        "PUT",
        "DELETE",
        "PATCH",
        "OPTIONS"
    };

    public static List<string> DisallowedMethods = new() { "CONNECT", "TRACE" };

    public static List<string> DisallowedRoutePrefixes =
        new()
        {
            "/swagger",
            "/api/simulations",
            // Reserved for the fake auth provider setup and runtime routes.
            "/api/auth",
            "/auth"
        };

    /// <summary>
    /// Normalizes a route for safe comparison: lowercase, single leading slash,
    /// no duplicate slashes, no trailing slash.
    /// </summary>
    public static string NormalizeRoute(string route)
    {
        var normalized = route.Trim().ToLowerInvariant();
        while (normalized.Contains("//"))
            normalized = normalized.Replace("//", "/");
        if (normalized.Length > 1)
            normalized = normalized.TrimEnd('/');
        if (!normalized.StartsWith('/'))
            normalized = $"/{normalized}";
        return normalized;
    }
}

public class SimulationsDataEntryModelValidator : IValidator<SimulationsDataEntryModel>
{
    public const int MaxTimeoutInMs = 30_000;
    public static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromSeconds(1);

    public async Task Validate(SimulationsDataEntryModel model, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(model.Route))
            throw new ValidationException($"Route cannot be null or empty");

        if (model.Route.Trim() == "/")
            throw new ValidationException($"Route cannot be '/'");

        if (model.ResponseStatusCode < 100 || model.ResponseStatusCode > 599)
            throw new ValidationException($"ResponseStatusCode is not valid: {model.ResponseStatusCode}");

        var method = model.Method?.ToUpperInvariant();

        if (method is null || RouteValidations.DisallowedMethods.Contains(method))
            throw new ValidationException($"Method '{model.Method}' is not allowed");

        if (!RouteValidations.AllowedMethods.Contains(method))
            throw new ValidationException($"Method '{model.Method}' is not part of the allowed methods");

        var normalizedRoute = RouteValidations.NormalizeRoute(model.Route);
        if (RouteValidations.DisallowedRoutePrefixes.Any(prefix => normalizedRoute.StartsWith(prefix)))
            throw new ValidationException($"Route '{model.Route}' is not allowed");

        if (model.TimeoutInMs < 0 || model.TimeoutInMs > MaxTimeoutInMs)
            throw new ValidationException(
                $"TimeoutInMs is not valid: {model.TimeoutInMs}. Allowed range: 0 to {MaxTimeoutInMs}");

        if (!Enum.TryParse<SimulatorDataEntryPersistence>(model.Persistence, out _))
            throw new ValidationException($"Persistence '{model.Persistence}' is not valid");

        if (!string.IsNullOrEmpty(model.BodyRegex))
        {
            try
            {
                _ = new Regex(model.BodyRegex, RegexOptions.None, RegexMatchTimeout);
            }
            catch (ArgumentException)
            {
                throw new ValidationException("BodyRegex is not a valid regular expression");
            }
        }

        if (!string.IsNullOrEmpty(model.ResponseContentType) && model.ResponseContentType.Any(char.IsControl))
            throw new ValidationException("ResponseContentType contains invalid characters");

        if (!string.IsNullOrEmpty(model.FileName) && model.FileName.Any(char.IsControl))
            throw new ValidationException("FileName contains invalid characters");
    }
}
