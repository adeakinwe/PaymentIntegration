
using PaymentLite.Api.Models;

namespace PaymentLite.Api.Interface
{
    public interface IOutboxRepository
    {
        Task AddAsync(OutboxMessage message);

        Task<List<OutboxMessage>> GetPendingMessagesAsync(
            int batchSize,
            CancellationToken cancellationToken = default);

        Task<OutboxMessage?> GetByIdAsync(
            long id,
            CancellationToken cancellationToken = default);
        Task MarkAsPublishedAsync(
            long messageId, string claimId, CancellationToken cancellationToken = default);

        Task SaveChangesAsync(
            CancellationToken cancellationToken = default);
        Task<List<OutboxMessage>> ClaimPendingMessagesAsync(
            int batchSize,
            CancellationToken cancellationToken = default);
    }
}
