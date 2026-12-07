using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Sim.Api.Tests;

internal class ApiSimulatorWebApplicationFactory<TProgram>
    : WebApplicationFactory<TProgram> where TProgram : class
{
    private readonly IConfiguration _config;
    private readonly string? _environment;

    internal ApiSimulatorWebApplicationFactory(IConfiguration config, string? environment = null)
    {
        _config = config;
        _environment = environment;
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(config => { config.AddConfiguration(_config); });

        if (!string.IsNullOrEmpty(_environment))
            builder.UseEnvironment(_environment);

        return base.CreateHost(builder);
    }
}
