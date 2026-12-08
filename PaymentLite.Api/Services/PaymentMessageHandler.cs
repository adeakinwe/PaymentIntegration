
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Common;
using PaymentLite.Api.Data;
using PaymentLite.Api.DTOs;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace PaymentLite.Api.Services
{
    public class PaymentMessageHandler
    {
        private readonly PaymentLiteDbContext _context;
        private readonly IOutboxRepository _outboxRepository;
        private readonly IPaymentRepository _paymentRepository;
        private readonly IPaymentGateway _paymentGateway;
        private readonly IPaymentService _paymentService;
        private readonly ILogger<PaymentMessageHandler> _logger;

        public PaymentMessageHandler(
            PaymentLiteDbContext context,
            IOutboxRepository outboxRepository,
            IPaymentRepository paymentRepository,
            IPaymentGateway paymentGateway,
            IPaymentService paymentService,
            ILogger<PaymentMessageHandler> logger)
        {
            _context = context;
            _outboxRepository = outboxRepository;
            _paymentRepository = paymentRepository;
            _paymentGateway = paymentGateway;
            _paymentService = paymentService;
            _logger = logger;
        }

        public async Task HandleAsync(string messageId, CancellationToken cancellationToken = default)
        {
            // 1. Validate RabbitMQ MessageId.
            if (!long.TryParse(messageId, out var outboxId) ||
                outboxId <= 0)
            {
                throw new InvalidOperationException(
                    $"Invalid RabbitMQ MessageId: {messageId}");
            }

            // 2. Retrieve the original outbox record.
            var outboxMessage = await _outboxRepository.GetByIdAsync(
                outboxId,
                cancellationToken);

            if (outboxMessage == null)
            {
                throw new InvalidOperationException(
                    $"Outbox message {outboxId} was not found.");
            }

            // 3. Protect against duplicate deliveries.
            if (outboxMessage.Status is "Processed" or "Failed" or "ConsumerFailed")
            {
                _logger.LogInformation(
                    "Outbox message {MessageId} has already reached " +
                    "a terminal state. Skipping duplicate delivery.",
                    outboxId);

                return;
            }

            if (outboxMessage.Status != "Published")
            {
                throw new InvalidOperationException(
                    $"Outbox message {outboxId} has unexpected status " +
                    $"{outboxMessage.Status}.");
            }

            // 4. Deserialize the payment event.
            var paymentEvent =
                JsonSerializer.Deserialize<PaymentInitRequestDTO>(
                    outboxMessage.Payload)
                ?? throw new InvalidOperationException(
                    "Invalid payment event payload.");

            if (paymentEvent.PaymentId <= 0 ||
                paymentEvent.Amount <= 0 ||
                string.IsNullOrWhiteSpace(paymentEvent.Email) ||
                string.IsNullOrWhiteSpace(paymentEvent.IdempotencyKey))
            {
                throw new InvalidOperationException(
                    "Payment event contains invalid data.");
            }

            // 5. Retrieve the payment.
            var payment = await _paymentRepository.GetByIdAsync(
                paymentEvent.PaymentId);

            if (payment == null)
            {
                throw new InvalidOperationException(
                    $"Payment {paymentEvent.PaymentId} was not found.");
            }

            if (payment.Amount != paymentEvent.Amount)
            {
                throw new InvalidOperationException(
                    "Payment amount does not match the outbox payload.");
            }

            // A previously initialized or compensated or failed payment must not be initialized again.
            if (payment.Status is "Initialized" or "Compensated" or "InitializationFailed")
            {
                _logger.LogInformation(
                    "Payment {PaymentId} is already in terminal state {Status}. " +
                    "Skipping gateway initialization.",
                    payment.Id, payment.Status);

                CompleteOutboxMessage(outboxMessage);
                await _outboxRepository.SaveChangesAsync(
                    cancellationToken);

                return;
            }

            // 6. Call the external payment gateway.
            PaymentGatewayResponse gatewayResult;

            try
            {
                gatewayResult =
                    await _paymentGateway.ProcessPaymentAsync(
                        paymentEvent.Amount,
                        paymentEvent.Email,
                        paymentEvent.IdempotencyKey,
                        cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsAmbiguousGatewayOutcome(ex))
            {
                _logger.LogWarning(
                    ex,
                    "Ambiguous gateway outcome for payment {PaymentId}. " +
                    "Attempting status reconciliation.",
                    payment.Id);

                var reconciledResult =
                    await _paymentGateway.GetPaymentStatusAsync(
                        paymentEvent.IdempotencyKey,
                        cancellationToken);

                if (reconciledResult == null)
                {
                    throw new InvalidOperationException(
                        $"Unable to determine gateway status for " +
                        $"payment {payment.Id}.",
                        ex);
                }

                gatewayResult = reconciledResult;
            }

            // 7. Process the gateway response.
            await ProcessGatewayResultAsync(
                gatewayResult,
                payment,
                outboxMessage,
                cancellationToken);
        }


        private async Task ProcessGatewayResultAsync(
            PaymentGatewayResponse gatewayResult,
            Payment payment,
            OutboxMessage outboxMessage,
            CancellationToken cancellationToken)
        {
            switch (gatewayResult.Status?.Trim())
            {
                case "Successful":

                    if (string.IsNullOrWhiteSpace(gatewayResult.Reference))
                    {
                        throw new InvalidOperationException(
                            "Gateway reported success without a reference.");
                    }

                    var initialized = await _context.Payments
                        .Where(p =>
                            p.Id == payment.Id &&
                            p.Status == PaymentStatus.Pending)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(
                                p => p.Status,
                                PaymentStatus.Initialized)
                            .SetProperty(
                                p => p.GatewayReference,
                                gatewayResult.Reference),
                            cancellationToken);

                    if (initialized == 0)
                    {
                        await _context.Entry(payment)
                            .ReloadAsync(cancellationToken);

                        if (payment.Status != PaymentStatus.Initialized)
                        {
                            throw new InvalidOperationException(
                                $"Cannot initialize payment {payment.Id}. " +
                                $"Current status: {payment.Status}.");
                        }

                        _logger.LogInformation(
                            "Payment {PaymentId} was already initialized.",
                            payment.Id);
                    }
                    else
                    {
                        await _context.Entry(payment)
                            .ReloadAsync(cancellationToken);

                        _logger.LogInformation(
                            "Payment {PaymentId} successfully initialized.",
                            payment.Id);
                    }

                    CompleteOutboxMessage(outboxMessage);
                    break;

                case "Pending":

                    // Keep the payment Pending.
                    // The reconciliation worker handles subsequent checks.

                    CompleteOutboxMessage(outboxMessage);

                    _logger.LogInformation(
                        "Payment {PaymentId} is pending at the gateway.",
                        payment.Id);

                    break;

                case "Failed":
                    var failed = await _context.Payments
                        .Where(p =>
                            p.Id == payment.Id &&
                            p.Status == PaymentStatus.Pending)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(
                                p => p.Status,
                                PaymentStatus.InitializationFailed),
                            cancellationToken);

                    // Refresh the tracked entity because ExecuteUpdate
                    // bypasses EF Core's change tracker.
                    await _context.Entry(payment)
                        .ReloadAsync(cancellationToken);

                    if (failed == 1 ||
                        payment.Status == PaymentStatus.InitializationFailed)
                    {
                        // Compensation must complete before this message is marked as successfully handled.
                        await _paymentService.CompensatePaymentAsync(
                            payment.Id,
                            cancellationToken);

                        _logger.LogWarning(
                            "Payment {PaymentId} failed at the gateway. " +
                            "Compensation completed.",
                            payment.Id);
                    }
                    else if (payment.Status == PaymentStatus.Compensated)
                    {
                        _logger.LogInformation(
                            "Payment {PaymentId} was already compensated.",
                            payment.Id);
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Cannot apply gateway failure to payment " +
                            $"{payment.Id}. Current status: {payment.Status}.");
                    }

                    outboxMessage.Status = "Failed";
                    outboxMessage.ProcessedAt = DateTime.UtcNow;
                    break;

                default:

                    throw new InvalidOperationException(
                        $"Unknown gateway response status: " +
                        $"{gatewayResult.Status ?? "null"}");
            }

            await _outboxRepository.SaveChangesAsync(cancellationToken);
        }

        private static void CompleteOutboxMessage(
            OutboxMessage message)
        {
            message.Status = "Processed";
            message.ProcessedAt = DateTime.UtcNow;
            message.NextAttemptAt = null;
            message.LastError = null;
        }

        private static bool IsAmbiguousGatewayOutcome(Exception ex)
        {
            if (ex is BrokenCircuitException ||
                ex is TimeoutRejectedException ||
                ex is HttpRequestException)
            {
                return true;
            }

            return ex is TaskCanceledException;
        }
    }
}
