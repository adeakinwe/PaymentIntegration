using Microsoft.Extensions.Diagnostics.HealthChecks;
using PaymentLite.Api.Services;

namespace PaymentLite.Api.Utils
{
    public class RabbitMqHealthCheck : IHealthCheck
    {
        private readonly RabbitMqConnectionService _connectionService;

        public RabbitMqHealthCheck(
            RabbitMqConnectionService connectionService)
        {
            _connectionService = connectionService;
        }

        public Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (_connectionService.Connection.IsOpen)
                {
                    return Task.FromResult(
                        HealthCheckResult.Healthy(
                            "RabbitMQ connection is available."));
                }

                return Task.FromResult(
                    HealthCheckResult.Unhealthy(
                        "RabbitMQ connection is closed."));
            }
            catch (Exception ex)
            {
                return Task.FromResult(
                    HealthCheckResult.Unhealthy(
                        "RabbitMQ connection is unavailable.",
                        ex));
            }
        }
    }
}