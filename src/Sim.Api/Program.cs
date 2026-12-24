using System.Threading.RateLimiting;
using Asp.Versioning;
using Asp.Versioning.ApiExplorer;
using Asp.Versioning.Builder;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Sim.Api;
using Sim.Api.Auth;
using Sim.Api.Auth.Controllers;
using Sim.Api.Auth.Models;
using Sim.Api.Auth.Validators;
using Sim.Api.Controllers;
using Sim.Api.Security;
using Sim.Api.Validators;
using Swashbuckle.AspNetCore.SwaggerGen;

var builder = WebApplication.CreateBuilder(args);

// Limit the request body size to prevent memory exhaustion (default: 10 MB).
builder.Services.Configure<KestrelServerOptions>(options =>
{
    options.Limits.MaxRequestBodySize =
        builder.Configuration.GetValue<long?>("Simulator:MaxRequestBodyBytes") ?? 10 * 1024 * 1024;
});

// Rate limiting: fixed window of 1000 requests per minute per client IP (default).
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    var permitLimit = builder.Configuration.GetValue<int?>("Simulator:RateLimitPerMinute") ?? 1000;
    options.AddPolicy("sim", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.ConfigureApiVersioning();
builder.Services.AddSwaggerGen(options => { options.CustomSchemaIds(type => type.FullName); });

builder.Services.AddTransient<IConfigureOptions<SwaggerGenOptions>, ConfigureSwaggerOptions>();
builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
});
builder.Services.AddSingleton<ISimulationsDataStore, SimulationsDataStore>();
builder.Services.AddSingleton<IValidator<SimulationsDataEntryModel>, SimulationsDataEntryModelValidator>();

// Fake auth providers (MSAL / OAuth).
builder.Services.AddSingleton<IFakeAuthProvidersStore, FakeAuthProvidersStore>();
builder.Services.AddSingleton<AuthorizationCodeStore>();
builder.Services.AddSingleton<TokenSigner>();
builder.Services.AddSingleton<AuthFlowHandler>();
builder.Services.AddSingleton<IValidator<FakeAuthProviderModel>, FakeAuthProviderModelValidator>();

builder.Services.AddScoped<DynamicControllerRouteTransformer>();

builder.Services.AddControllers();

var app = builder.Build();
var versionSet = app.SetupApiVersionSet();
var apiVersionDescriptionProvider = app.Services.GetRequiredService<IApiVersionDescriptionProvider>();

if (string.IsNullOrEmpty(builder.Configuration["Simulator:ApiKey"]))
{
    app.Logger.LogWarning(
        "No API key is configured (Simulator:ApiKey). The management endpoints are open. " +
        "Set Simulator:ApiKey to protect add, delete, and purge operations.");
}

app.UseRouting();

app.UseRateLimiter();

app.UseMiddleware<SecurityHeadersMiddleware>();

app.UseMiddleware<ExceptionHandlingMiddleware>();

app.UseMiddleware<ApiKeyMiddleware>();

#pragma warning disable ASP0014
app.UseEndpoints(a =>
{
    a
        .MapControllers()
        .WithOpenApi();
    a.MapDynamicControllerRoute<DynamicControllerRouteTransformer>("{**route}");
});
#pragma warning restore ASP0014

// Configure the HTTP request pipeline.
if (!app.Environment.IsProduction())
{
    app.UseSwagger();
    app.UseSwaggerUI((options) =>
    {
        var descriptions = apiVersionDescriptionProvider.ApiVersionDescriptions;
        foreach (var description in descriptions)
        {
            var url = $"/swagger/{description.GroupName}/swagger.json";
            var name = description.GroupName.ToUpperInvariant();
            options.SwaggerEndpoint(url, name);
        }
    });
}
else
    app.UseHttpsRedirection();

app.Run();

public partial class Program
{
}

internal static class OpenApiSetup
{
    internal static void ConfigureApiVersioning(this IServiceCollection services) => _ = services
        .AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1.0);
            options.ReportApiVersions = true;
            options.AssumeDefaultVersionWhenUnspecified = true;
        }).AddApiExplorer(options => { options.GroupNameFormat = "'v'V"; });

    internal static ApiVersionSet SetupApiVersionSet(this WebApplication app)
    {
        ApiVersionSet versionSet = app.NewApiVersionSet()
            .HasApiVersion(new ApiVersion(1.0))
            .ReportApiVersions()
            .Build();
        return versionSet;
    }
}

internal class ConfigureSwaggerOptions(IApiVersionDescriptionProvider provider) : IConfigureOptions<SwaggerGenOptions>
{
    public void Configure(SwaggerGenOptions options)
    {
        foreach (ApiVersionDescription description in provider.ApiVersionDescriptions)
        {
            options.SwaggerDoc(description.GroupName, CreateInfoForApiVersion(description));
        }
    }

    private static OpenApiInfo CreateInfoForApiVersion(ApiVersionDescription description)
    {
        var info = new OpenApiInfo()
        {
            Title = "ApiSimulator API",
            Version = description.ApiVersion.ToString(),
            Description = "Stop faking, start simulating",
        };

        if (description.IsDeprecated)
        {
            info.Description += " This API version has been deprecated.";
        }

        return info;
    }
}
