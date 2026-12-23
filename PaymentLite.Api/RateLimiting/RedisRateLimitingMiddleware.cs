using System.Security.Claims;
using PaymentLite.Api.Interface;

namespace PaymentLite.Api.RateLimiting
{
    public class RedisRateLimitingMiddleware
    {
        private readonly RequestDelegate _next;

        public RedisRateLimitingMiddleware(RequestDelegate next)
        {
            _next = next;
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

            await _next(context);
        }

        private static (string? Policy, int PermitLimit, TimeSpan Window)GetPolicy(HttpContext context)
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