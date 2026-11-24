using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using WebAPI.Options;

namespace WebAPI.Demo;

/// <summary>
/// Blocks an endpoint when demo mode is on. Applied to every endpoint that uploads, changes or deletes data,
/// so the public demo is read-only no matter how the API is called (not just hidden in the UI).
/// </summary>
public sealed class DemoReadOnlyFilter(IOptions<DemoOptions> demo) : IEndpointFilter
{
    public const string Message =
        "This is a read-only demo: uploading, changing and deleting documents is turned off. " +
        "You can ask questions about the sample documents.";

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        demo.Value.Enabled
            ? ValueTask.FromResult<object?>(Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Read-only demo", detail: Message))
            : next(context);
}

/// <summary>
/// Rate limits for questions in demo mode: per visitor per minute, per visitor per day, and a global daily cap.
/// Only POST /api/query is limited; everything else (and everything when demo mode is off) is unlimited.
/// </summary>
public static class DemoRateLimits
{
    public static bool IsQuery(HttpContext context) =>
        HttpMethods.IsPost(context.Request.Method)
        && context.Request.Path.Equals("/api/query", StringComparison.OrdinalIgnoreCase);

    public static PartitionedRateLimiter<HttpContext> Create(DemoOptions demo)
    {
        if (!demo.Enabled) return NoLimit();

        var limiters = new List<PartitionedRateLimiter<HttpContext>>();
        if (demo.QueriesPerMinutePerVisitor > 0)
            limiters.Add(Window(c => "minute:" + VisitorKey(c), demo.QueriesPerMinutePerVisitor, TimeSpan.FromMinutes(1)));
        if (demo.QueriesPerDayPerVisitor > 0)
            limiters.Add(Window(c => "day:" + VisitorKey(c), demo.QueriesPerDayPerVisitor, TimeSpan.FromDays(1)));
        if (demo.QueriesPerDayTotal > 0)
            limiters.Add(Window(_ => "total", demo.QueriesPerDayTotal, TimeSpan.FromDays(1)));

        return limiters.Count == 0 ? NoLimit() : PartitionedRateLimiter.CreateChained([.. limiters]);
    }

    private static PartitionedRateLimiter<HttpContext> NoLimit() =>
        PartitionedRateLimiter.Create<HttpContext, string>(_ => RateLimitPartition.GetNoLimiter("unlimited"));

    private static PartitionedRateLimiter<HttpContext> Window(Func<HttpContext, string> key, int permits, TimeSpan window) =>
        PartitionedRateLimiter.Create<HttpContext, string>(c => IsQuery(c)
            ? RateLimitPartition.GetFixedWindowLimiter(key(c), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = window,
                QueueLimit = 0
            })
            : RateLimitPartition.GetNoLimiter("unlimited"));

    /// <summary>
    /// One "visitor" per IPv4 address, or per IPv6 /64 network (one home or device usually owns a whole /64,
    /// so rotating addresses inside it doesn't get around the limit).
    /// Behind a reverse proxy, enable forwarded headers so this sees the real client address.
    /// </summary>
    public static string VisitorKey(HttpContext context)
    {
        var ip = context.Connection.RemoteIpAddress;
        if (ip is null) return "unknown";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return ip.ToString();

        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    /// <summary>Friendly 429 ProblemDetails with Retry-After.</summary>
    public static async ValueTask OnRejectedAsync(OnRejectedContext context, CancellationToken ct)
    {
        var http = context.HttpContext;
        var detail = "The demo is busy. Please try again in a moment.";

        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
            detail = retryAfter > TimeSpan.FromMinutes(5)
                ? "The demo's question limit has been reached. Please try again later (limits reset daily)."
                : $"Too many questions in a short time. Please wait about {Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))} seconds and try again.";
        }

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new ProblemDetails { Status = 429, Title = "Demo limit reached", Detail = detail }
        });
    }
}
