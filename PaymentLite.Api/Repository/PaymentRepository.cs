using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Common;
using PaymentLite.Api.Data;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;

namespace PaymentLite.Api.Repository
{
    public class PaymentRepository : IPaymentRepository
    {
        private readonly PaymentLiteDbContext _context;
        public PaymentRepository(PaymentLiteDbContext context)
        {
            _context = context;
        }

        public async Task AddAsync(Payment payment)
        {
            await _context.Payments.AddAsync(payment);
        }

        public async Task<Payment?> GetByIdAsync(long id)
        {
            var payment = await _context.Payments.Where(p => p.Id == id).FirstOrDefaultAsync();

            return payment;
        }

        public async Task<bool> TryClaimPaymentAsync(long paymentId, string claimId, CancellationToken cancellationToken = default)
        {
            var now = DateTime.UtcNow;
            var lockedUntil = now.AddMinutes(2);

            var affectedRows = await _context.Payments
                .Where(p =>
                    p.Id == paymentId &&
                    (
                        p.Status == PaymentStatus.Pending ||
                        (
                            p.Status == PaymentStatus.Processing &&
                            (
                                p.ProcessingLockedUntil == null ||
                                p.ProcessingLockedUntil <= now
                            )
                        )
                    ))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(
                        p => p.Status,
                        PaymentStatus.Processing)
                    .SetProperty(
                        p => p.ProcessingClaimId,
                        claimId)
                    .SetProperty(
                        p => p.ProcessingLockedUntil,
                        lockedUntil),
                    cancellationToken);

            return affectedRows == 1;
        }

        public async Task<bool> UpdateClaimedPaymentAsync(long paymentId, string claimId, string newStatus, 
        string? gatewayReference, CancellationToken cancellationToken = default)
        {
            var affectedRows = await _context.Payments
                .Where(p =>
                    p.Id == paymentId &&
                    p.Status == PaymentStatus.Processing &&
                    p.ProcessingClaimId == claimId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(p => p.Status, newStatus)
                    .SetProperty(p => p.GatewayReference, gatewayReference)
                    .SetProperty(p => p.ProcessingClaimId, (string?)null)
                    .SetProperty(p => p.ProcessingLockedUntil, (DateTime?)null),
                    cancellationToken);

            return affectedRows == 1;
        }
        public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            return await _context.SaveChangesAsync(cancellationToken) >= 0;
        }
    }
}