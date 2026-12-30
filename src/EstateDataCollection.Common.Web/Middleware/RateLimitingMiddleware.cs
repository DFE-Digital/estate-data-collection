using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.RateLimiting;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Web.Models.Options;
using EstateDataCollection.Common.Web.Models.Results;
using EstateDataCollection.Common.Web.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Common.Web.Middleware;

/// <summary>
/// Application-layer per-actor/per-IP fixed-window rate limiter with bounded partition memory.
/// Protects submission creation, file SAS minting, and anonymous OpenAPI/health routes from burst abuse.
/// </summary>
public sealed class RateLimitingMiddleware(
    IOptions<RateLimitingOptions> options,
    ILogger<RateLimitingMiddleware> logger
) : IFunctionsWorkerMiddleware, IDisposable
{
    private sealed class PartitionState(FixedWindowRateLimiter limiter, long lastUsedTicks)
    {
        public FixedWindowRateLimiter Limiter { get; } = limiter;
        public long LastUsedTicks = lastUsedTicks;
    }

    private readonly ConcurrentDictionary<string, PartitionState> _partitions = new(StringComparer.Ordinal);
    private int _disposed;

    public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
    {
        var httpContext = context.GetHttpContext();
        if (httpContext is null)
        {
            await next(context);
            return;
        }

        await InvokeHttpAsync(httpContext, () => next(context));
    }

    public async Task InvokeHttpAsync(HttpContext httpContext, Func<Task> next)
    {
        var opts = options.Value;
        if (!opts.Enabled)
        {
            await next();
            return;
        }

        var path = httpContext.Request.Path.Value ?? string.Empty;
        var method = httpContext.Request.Method;
        var (bucket, permitLimit) = ResolveBucket(method, path, opts);
        if (permitLimit <= 0)
        {
            await next();
            return;
        }

        var windowSeconds = Math.Clamp(opts.WindowSeconds, 1, 3600);
        var callerKey = ResolveCallerPartitionKey(httpContext, opts);
        var partitionKey = $"{bucket}:{callerKey}";
        var limiter = GetOrCreateLimiter(partitionKey, permitLimit, windowSeconds, opts.MaxTrackedPartitions);

        using var lease = limiter.AttemptAcquire(1);
        if (!lease.IsAcquired)
        {
            var retryAfterSeconds = lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                : windowSeconds;

            logger.LogWarning(
                "Rate limit exceeded for bucket '{Bucket}' on {Method} {Path}. Retry-After: {RetryAfter}s.",
                bucket,
                method,
                path,
                retryAfterSeconds);

            httpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            httpContext.Response.Headers["Retry-After"] = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = ErrorCodes.RateLimitExceeded.GetName(),
                Detail = $"Too many requests. Please retry after {retryAfterSeconds} second(s).",
                Instance = httpContext.Request.Path
            };

            await httpContext.Response.WriteAsJsonAsync(
                ApiResponse<object>.Failure(problem),
                options: null,
                contentType: "application/problem+json",
                cancellationToken: httpContext.RequestAborted);
            return;
        }

        await next();
    }

    private FixedWindowRateLimiter GetOrCreateLimiter(
        string partitionKey,
        int permitLimit,
        int windowSeconds,
        int maxPartitions)
    {
        var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
        if (_partitions.TryGetValue(partitionKey, out var existing))
        {
            Interlocked.Exchange(ref existing.LastUsedTicks, nowTicks);
            return existing.Limiter;
        }

        var cap = Math.Clamp(maxPartitions, 64, 100_000);
        if (_partitions.Count >= cap)
        {
            EvictStalePartitions(cap, windowSeconds);
        }

        var created = new PartitionState(
            new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromSeconds(windowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true
            }),
            nowTicks);

        var actual = _partitions.GetOrAdd(partitionKey, created);
        if (!ReferenceEquals(actual, created))
        {
            created.Limiter.Dispose();
            Interlocked.Exchange(ref actual.LastUsedTicks, nowTicks);
        }

        return actual.Limiter;
    }

    private void EvictStalePartitions(int cap, int windowSeconds)
    {
        var cutoffTicks = DateTimeOffset.UtcNow.AddSeconds(-Math.Max(windowSeconds * 2, 120)).UtcTicks;
        var evicted = 0;

        foreach (var kvp in _partitions)
        {
            if (Interlocked.Read(ref kvp.Value.LastUsedTicks) < cutoffTicks &&
                _partitions.TryRemove(kvp.Key, out var removed))
            {
                removed.Limiter.Dispose();
                evicted++;
            }
        }

        if (evicted == 0 && _partitions.Count >= cap)
        {
            // Evict oldest 10% under flood conditions to keep memory strictly bounded.
            var targetRemovals = Math.Max(1, cap / 10);
            var oldestKeys = _partitions
                .OrderBy(kvp => Interlocked.Read(ref kvp.Value.LastUsedTicks))
                .Take(targetRemovals)
                .Select(kvp => kvp.Key)
                .ToArray();

            foreach (var key in oldestKeys)
            {
                if (_partitions.TryRemove(key, out var removed))
                {
                    removed.Limiter.Dispose();
                }
            }
        }
    }

    private static (string Bucket, int PermitLimit) ResolveBucket(
        string method,
        string path,
        RateLimitingOptions opts)
    {
        if (path.StartsWith("/api/openapi", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/scalar", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "/api/about", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "/api/health", StringComparison.OrdinalIgnoreCase))
        {
            return ("anonymous-docs", opts.AnonymousPermitLimit);
        }

        if (HttpMethods.IsPost(method) &&
            path.StartsWith("/api/submissions/", StringComparison.OrdinalIgnoreCase) &&
            !path.EndsWith("/check", StringComparison.OrdinalIgnoreCase))
        {
            return ("write-init", opts.WriteInitPermitLimit);
        }

        return ("general", opts.GeneralPermitLimit);
    }

    private static string ResolveCallerPartitionKey(HttpContext httpContext, RateLimitingOptions opts)
    {
        var headers = httpContext.Request.Headers;

        var subId = headers["X-FaUAPI-Subscription-Id"].ToString().Trim();
        if (!string.IsNullOrWhiteSpace(subId))
        {
            return $"sub:{subId}";
        }

        var clientId = headers["X-FaUAPI-Client-Id"].ToString().Trim();
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            return $"client:{clientId}";
        }

        var principalId = headers["X-MS-CLIENT-PRINCIPAL-ID"].ToString().Trim();
        if (!string.IsNullOrWhiteSpace(principalId))
        {
            return $"admin:{principalId}";
        }

        if (httpContext.User?.Identity?.IsAuthenticated == true)
        {
            var identity = httpContext.User.FindFirst("oid")?.Value
                           ?? httpContext.User.FindFirst("azp")?.Value
                           ?? httpContext.User.FindFirst("sub")?.Value
                           ?? httpContext.User.Identity.Name;
            if (!string.IsNullOrWhiteSpace(identity))
            {
                return $"user:{identity}";
            }
        }

        return $"ip:{ForwardedProtoResolver.ResolveClientIp(httpContext, opts.TrustedProxyAddresses)}";
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var kvp in _partitions)
        {
            kvp.Value.Limiter.Dispose();
        }

        _partitions.Clear();
    }
}
