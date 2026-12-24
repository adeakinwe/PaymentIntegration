using System.Security.Claims;
using PaymentLite.Api.Interface;
using StackExchange.Redis;

namespace PaymentLite.Api.RateLimiting
{
    public class RedisRateLimitingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<RedisRateLimitingMiddleware> _logger;

        public RedisRateLimitingMiddleware(RequestDelegate next, ILogger<RedisRateLimitingMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context, IRedisRateLimiter rateLimiter)
        {
            var path = context.Request.Path.Value?.ToLowerInvariant() ?? "";

            var clientKey = context.User.Identity?.IsAuthenticated == true
                ? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? context.User.Identity.Name!
                : context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

            var (policy, permitLimit, window) = GetPolicy(context);

            // Apply global limit and the endpoint-specific policy.
            try
            {
                var globalResult = await rateLimiter.CheckLimitAsync(
                    "Global", clientKey, 200, TimeSpan.FromMinutes(5));

                if (!globalResult.IsAllowed)
                {
                    await RejectRequest(context, globalResult.RetryAfter);
                    return;
                }

                if (policy != null)
                {
                    var policyResult = await rateLimiter.CheckLimitAsync(
                        policy, clientKey, permitLimit, window);

                    if (!policyResult.IsAllowed)
                    {
                        await RejectRequest(context, policyResult.RetryAfter);
                        return;
                    }
                }
            }
            catch (RedisException ex)
            {
                _logger.LogError(ex,
                    "Redis rate-limiting service is unavailable.");

                context.Response.StatusCode =
                    StatusCodes.Status503ServiceUnavailable;

                context.Response.Headers["Retry-After"] = "5";

                await context.Response.WriteAsJsonAsync(new
                {
                    status = 503,
                    message = "Rate-limiting service is temporarily unavailable."
                });

                return;
            }

            await _next(context);
        }

        private static (string? Policy, int PermitLimit, TimeSpan Window) GetPolicy(HttpContext context)
        {
            var endpoint = context.GetEndpoint();

            var policy = endpoint?
                .Metadata
                .GetMetadata<RedisRateLimitAttribute>()?
                .Policy;

            return policy switch
            {
                RateLimitPolicies.WriteHeavy =>
                    (policy, 2, TimeSpan.FromMinutes(1)),

                RateLimitPolicies.Sensitive =>
                    (policy, 1, TimeSpan.FromMinutes(1)),

                RateLimitPolicies.PublicRead =>
                    (policy, 100, TimeSpan.FromMinutes(5)),

                _ => (null, 0, TimeSpan.Zero)
            };
        }
        private static async Task RejectRequest(HttpContext context, TimeSpan retryAfter)
        {
            var retrySeconds = Math.Max(
                1, (int)Math.Ceiling(retryAfter.TotalSeconds));

            context.Response.StatusCode =
                StatusCodes.Status429TooManyRequests;

            context.Response.Headers["Retry-After"] =
                retrySeconds.ToString();

            await context.Response.WriteAsync(
                "Too many requests. Please try again later.");
        }
    }
}