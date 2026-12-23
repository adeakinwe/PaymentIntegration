using PaymentLite.Api.Interface;
using StackExchange.Redis;

namespace PaymentLite.Api.Services.RateLimiting
{
    public class RedisRateLimiter : IRedisRateLimiter
    {
        private readonly IDatabase _database;

        private const string RateLimitScript = """
            local count = redis.call('INCR', KEYS[1])

            if count == 1 then
                redis.call('PEXPIRE', KEYS[1], ARGV[1])
            end

            local ttl = redis.call('PTTL', KEYS[1])

            return {count, ttl}
            """;

        public RedisRateLimiter(IConnectionMultiplexer redis)
        {
            _database = redis.GetDatabase();
        }

        public async Task<DistributedRateLimitResult> CheckLimitAsync(
            string policy,
            string clientKey,
            int permitLimit,
            TimeSpan window)
        {
            var redisKey = $"paymentlite:ratelimit:{policy}:{clientKey}";

            var result = await _database.ScriptEvaluateAsync(
                RateLimitScript,
                new RedisKey[] { redisKey },
                new RedisValue[] { (long)window.TotalMilliseconds });

#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
            var values = (RedisResult[])result;
#pragma warning restore CS8600 // Converting null literal or possible null value to non-nullable type.

#pragma warning disable CS8602 // Dereference of a possibly null reference.
            var requestCount = (long)values[0];
#pragma warning restore CS8602 // Dereference of a possibly null reference.
            var remainingMilliseconds = (long)values[1];

            var retryAfter = TimeSpan.FromMilliseconds(
                Math.Max(0, remainingMilliseconds));

            return new DistributedRateLimitResult(
                requestCount <= permitLimit,
                retryAfter);
        }
    }
}