using PaymentLite.Api.Models;

namespace PaymentLite.Api.Interface
{
    public interface IPaymentRepository
    {
        Task<Payment?> GetByIdAsync(long id);

        Task AddAsync(Payment payment);
        Task<bool> TryClaimPaymentAsync(long paymentId, string claimId,
         CancellationToken cancellationToken = default);

        Task<bool> UpdateClaimedPaymentAsync(long paymentId, string claimId, string newStatus, 
        string? gatewayReference, CancellationToken cancellationToken = default);
        Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default);
    }
}