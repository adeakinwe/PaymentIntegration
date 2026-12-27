
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace PaymentLite.Api.Utils
{
    public class RedisHealthCheck : IHealthCheck
    {
        private readonly IConnectionMultiplexer _redis;

        public RedisHealthCheck(IConnectionMultiplexer redis)
        {
            _redis = redis;
        }

        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var database = _redis.GetDatabase();

                await database.PingAsync();

                return HealthCheckResult.Healthy(
                    "Redis is responding.");
            }
            catch (RedisException ex)
            {
                return HealthCheckResult.Unhealthy(
                    "Redis is unavailable.",
                    ex);
            }
        }
    }
}
