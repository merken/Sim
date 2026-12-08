using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Sim.Api.Tests;

internal class ApiSimulatorWebApplicationFactory<TProgram>
    : WebApplicationFactory<TProgram> where TProgram : class
{
    private readonly IConfiguration _config;
    private readonly string? _environment;
    private readonly Action<IServiceCollection>? _extraServices;

    internal ApiSimulatorWebApplicationFactory(IConfiguration config, string? environment = null,
        Action<IServiceCollection>? extraServices = null)
    {
        _config = config;
        _environment = environment;
        _extraServices = extraServices;
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(config => { config.AddConfiguration(_config); });

        if (_extraServices != null)
            builder.ConfigureServices(_extraServices);

        if (!string.IsNullOrEmpty(_environment))
            builder.UseEnvironment(_environment);

        return base.CreateHost(builder);
    }
}
