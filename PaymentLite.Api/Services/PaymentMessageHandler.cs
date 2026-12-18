
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Utils;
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

            //6. Attempt to claim the payment for processing.
            var claimId = Guid.NewGuid().ToString("N");

            var claimed = await _paymentRepository.TryClaimPaymentAsync(
                payment.Id,
                claimId,
                cancellationToken);

            if (!claimed)
            {
                _logger.LogWarning(
                    "Unable to claim payment {PaymentId}. " +
                    "It may already be processing or have an active claim.",
                    payment.Id);

                throw new InvalidOperationException(
                    $"Payment {payment.Id} could not be claimed for processing.");
            }            
            
            // 7. Call the external payment gateway.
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
                claimId,
                cancellationToken);
        }


        private async Task ProcessGatewayResultAsync(
            PaymentGatewayResponse gatewayResult,
            Payment payment,
            OutboxMessage outboxMessage,
            string claimId,
            CancellationToken cancellationToken)
        {
            switch (gatewayResult.Status?.Trim())
            {
                case "Successful":

                    if (string.IsNullOrWhiteSpace(gatewayResult.Reference))
                        throw new InvalidOperationException(
                            "Gateway reported success without a reference.");

                    var initialized = await _context.Payments
                        .Where(p =>
                            p.Id == payment.Id &&
                            p.Status == PaymentStatus.Processing &&
                            p.ProcessingClaimId == claimId)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(p => p.Status, PaymentStatus.Initialized)
                            .SetProperty(p => p.GatewayReference, gatewayResult.Reference)
                            .SetProperty(p => p.ProcessingClaimId, (string?)null)
                            .SetProperty(p => p.ProcessingLockedUntil, (DateTime?)null),
                            cancellationToken);

                    if (initialized != 1)
                        throw new InvalidOperationException(
                            $"Payment {payment.Id} processing claim was lost.");

                    CompleteOutboxMessage(outboxMessage);
                    break;
                case "Pending":

                    var released = await _context.Payments
                        .Where(p =>
                            p.Id == payment.Id &&
                            p.Status == PaymentStatus.Processing &&
                            p.ProcessingClaimId == claimId)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(p => p.Status, PaymentStatus.Pending)
                            .SetProperty(p => p.ProcessingClaimId, (string?)null)
                            .SetProperty(p => p.ProcessingLockedUntil, (DateTime?)null),
                            cancellationToken);

                    if (released != 1)
                        throw new InvalidOperationException(
                            $"Payment {payment.Id} processing claim was lost.");

                    CompleteOutboxMessage(outboxMessage);
                    break;
                case "Failed":

                    var failed = await _context.Payments
                        .Where(p =>
                            p.Id == payment.Id &&
                            p.Status == PaymentStatus.Processing &&
                            p.ProcessingClaimId == claimId)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(
                                p => p.Status,
                                PaymentStatus.InitializationFailed)
                            .SetProperty(p => p.ProcessingClaimId, (string?)null)
                            .SetProperty(p => p.ProcessingLockedUntil, (DateTime?)null),
                            cancellationToken);

                    if (failed != 1)
                        throw new InvalidOperationException(
                            $"Payment {payment.Id} processing claim was lost.");

                    await _paymentService.CompensatePaymentAsync(
                        payment.Id,
                        cancellationToken);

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
