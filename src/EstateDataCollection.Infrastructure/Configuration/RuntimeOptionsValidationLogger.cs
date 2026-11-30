using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Configuration;

/// <summary>
/// Logs runtime options validation errors once at host startup without crashing the worker,
/// ensuring Azure Functions hosts remain deployable and observable while protected routes fail closed at runtime.
/// </summary>
internal sealed class RuntimeOptionsValidationLogger<TOptions>(
    IOptions<TOptions> options,
    IRuntimeOptionsValidator<TOptions> validator,
    ILogger<RuntimeOptionsValidationLogger<TOptions>> logger
) : IHostedService
    where TOptions : class
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!validator.TryValidate(options.Value, out var failures))
        {
            logger.LogError(
                "Runtime configuration validation failed for {OptionsType}. The host will continue running and sync triggers, but protected endpoints will fail closed with HTTP 503 until resolved: {Failures}",
                typeof(TOptions).Name,
                string.Join("; ", failures));
        }
        else
        {
            logger.LogInformation(
                "Runtime configuration validation passed for {OptionsType}.",
                typeof(TOptions).Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
