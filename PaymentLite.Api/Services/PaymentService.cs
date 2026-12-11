using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Common;
using PaymentLite.Api.Data;
using PaymentLite.Api.DTOs;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;

namespace PaymentLite.Api.Services
{
    public class PaymentService : IPaymentService
    {
        private readonly PaymentLiteDbContext _context;
        private readonly IAccountRepository _accountRepo;
        private readonly IPaymentRepository _paymentRepo;
        private readonly ILedgerService _ledgerService;
        private readonly IIdempotencyRepository _idempotencyRepo;
        private readonly IOutboxRepository _outboxRepo;

        public PaymentService(PaymentLiteDbContext context, IAccountRepository accountRepo,
        IPaymentRepository paymentRepo, ILedgerService ledgerService,
        IIdempotencyRepository idempotencyRepo, IOutboxRepository outboxRepo)
        {
            _context = context;
            _accountRepo = accountRepo;
            _paymentRepo = paymentRepo;
            _ledgerService = ledgerService;
            _idempotencyRepo = idempotencyRepo;
            _outboxRepo = outboxRepo;
        }
        public async Task<Payment> ProcessPaymentAsync(PaymentRequest paymentRequest, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            // Validate the idempotency key.
            if (string.IsNullOrWhiteSpace(idempotencyKey) ||
                idempotencyKey.Length > 100)
            {
                throw new ArgumentException(
                    "A valid idempotency key is required.",
                    nameof(idempotencyKey));
            }

            idempotencyKey = idempotencyKey.Trim();

            // check if Idempotency record exist.
            var existingIdempotencyRecord =
                await _idempotencyRepo.GetByKeyAsync(
                    idempotencyKey,
                    cancellationToken);

            if (existingIdempotencyRecord is not null)
            {
                throw new InvalidOperationException(
                         "Payment record already exist.");
            }

            if (paymentRequest.amount <= 0)
                throw new InvalidOperationException("Amount must be greater than zero");
            if (string.IsNullOrEmpty(paymentRequest.email) || !paymentRequest.email.Contains("@"))
                throw new InvalidOperationException("Invalid email address");

            var sender = await _accountRepo.GetByIdAsync(paymentRequest.senderId);
            var receiver = await _accountRepo.GetByIdAsync(paymentRequest.receiverId);

            if (sender == null)
                throw new InvalidOperationException("Sender Account not found");
            if (receiver == null)
                throw new InvalidOperationException("Receiver Account not found");
            if (sender.Balance < paymentRequest.amount)
                throw new InvalidOperationException("Insufficient balance");

            await Task.Delay(3000); //to test concurrency exception, simulate a delay in processing;

            await using (var tran = await _context.Database.BeginTransactionAsync())
            {
                sender.Balance -= paymentRequest.amount;
                receiver.Balance += paymentRequest.amount;

                var payment = new Payment
                {
                    SenderAccountId = paymentRequest.senderId,
                    ReceiverAccountId = paymentRequest.receiverId,
                    Amount = paymentRequest.amount,
                    Status = "Pending",
                    CreatedAt = DateTime.UtcNow
                };
                await _paymentRepo.AddAsync(payment);
                //save payment to DB, update account balances, and retrieve payment Id 
                await _context.SaveChangesAsync(cancellationToken);

                var idempotencyRecord = new IdempotencyRecord
                {
                    Key = idempotencyKey,
                    PaymentId = payment.Id,
                    Response = JsonSerializer.Serialize(payment),
                    CreatedAt = DateTime.UtcNow,
                    Payment = payment
                };

                // Create outbox event
                var outboxEvent = new PaymentInitRequestDTO
                {
                    PaymentId = payment.Id,
                    Amount = paymentRequest.amount,
                    Email = paymentRequest.email,
                    IdempotencyKey = idempotencyKey
                };

                var outboxMessage = new OutboxMessage
                {
                    Type = nameof(PaymentInitRequestDTO),
                    Payload = JsonSerializer.Serialize(outboxEvent),
                    Status = "Pending",
                    CreatedAt = DateTime.UtcNow
                };

                try
                {
                    await _ledgerService.PostPaymentEntriesToLedgerAsync(payment.Id, paymentRequest.senderId, 
                    paymentRequest.receiverId, paymentRequest.amount, cancellationToken);
                    await _idempotencyRepo.AddAsync(idempotencyRecord, cancellationToken);
                    await _outboxRepo.AddAsync(outboxMessage);

                    await _context.SaveChangesAsync(cancellationToken);

                    await tran.CommitAsync(cancellationToken);
                    return payment;
                }
                catch (DbUpdateConcurrencyException)
                {
                    throw new InvalidOperationException("Account modified by another transaction");
                }
                catch (DbUpdateException ex)
                {
                    await tran.RollbackAsync(cancellationToken);

                    throw new DbUpdateException(ex.Message);
                }
            }
        }

        public async Task CompensatePaymentAsync(long paymentId, CancellationToken cancellationToken)
        {
            await using var transaction =
                await _context.Database.BeginTransactionAsync(
                    cancellationToken);

            try
            {
                var payment = await _paymentRepo.GetByIdAsync(paymentId);

                if (payment == null)
                    throw new InvalidOperationException("Payment not found.");

                if (payment.Status == PaymentStatus.Compensated)
                    return;

                await _context.Entry(payment).ReloadAsync(cancellationToken);
                PaymentStatus.EnsureTransition(payment.Status, PaymentStatus.Compensated);

                // Handle concurrent worker compensation
                // Atomically claim the compensation transition.
                var claimed = await _context.Payments
                    .Where(p =>
                        p.Id == paymentId &&
                        p.Status == PaymentStatus.InitializationFailed)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(
                            p => p.Status,
                            PaymentStatus.Compensated),
                        cancellationToken);

                if (claimed == 0)
                {
                    // Another worker may already have compensated it.
                    var currentStatus = await _context.Payments
                        .Where(p => p.Id == paymentId)
                        .Select(p => p.Status)
                        .SingleOrDefaultAsync(cancellationToken);

                    if (currentStatus == PaymentStatus.Compensated)
                        return;

                    throw new InvalidOperationException(
                        $"Payment cannot be compensated. Current status: {currentStatus}");
                }
                var sender = await _accountRepo.GetByIdAsync(
                    payment.SenderAccountId);

                var receiver = await _accountRepo.GetByIdAsync(
                    payment.ReceiverAccountId);

                if (sender == null || receiver == null)
                    throw new InvalidOperationException(
                        "Payment accounts could not be found.");

                sender.Balance += payment.Amount;
                receiver.Balance -= payment.Amount;

                await _ledgerService.ReversePaymentLedgerEntriesAsync(paymentId, cancellationToken);
                payment.Status = PaymentStatus.Compensated;

                await _context.SaveChangesAsync(cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
    }
}