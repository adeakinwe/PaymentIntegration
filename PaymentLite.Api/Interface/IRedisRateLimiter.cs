namespace PaymentLite.Api.Interface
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