namespace PaymentLite.Api.RateLimiting
{
    [AttributeUsage(
        AttributeTargets.Class | AttributeTargets.Method,
        AllowMultiple = false)]
    public class RedisRateLimitAttribute : Attribute
    {
        public string Policy { get; }

        public RedisRateLimitAttribute(string policy)
        {
            Policy = policy;
        }
    }
}