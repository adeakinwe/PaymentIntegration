namespace PaymentLite.Api.Services.RateLimiting
{
    public interface IRedisRateLimiter
    {
        Task<DistributedRateLimitResult> CheckLimitAsync(
            string policy,
            string clientKey,
            int permitLimit,
            TimeSpan window);
    }

    public record DistributedRateLimitResult(
        bool IsAllowed,
        TimeSpan RetryAfter);
}