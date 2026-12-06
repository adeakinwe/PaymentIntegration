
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
        Task<bool> MarkAsPublishedAsync(
            long messageId, string claimId, CancellationToken cancellationToken = default);

        Task SaveChangesAsync(
            CancellationToken cancellationToken = default);
        Task<List<OutboxMessage>> ClaimPendingMessagesAsync(
            int batchSize,
            CancellationToken cancellationToken = default);

        Task<bool> RecordPublishFailureAsync(long messageId, string claimId, int attemptCount, string error,
            DateTime? nextAttemptAt, CancellationToken cancellationToken = default);
        Task<List<OutboxMessage>> GetPublishFailedMessagesAsync(int batchSize,CancellationToken cancellationToken = default);
        Task<List<OutboxMessage>> GetConsumerFailedMessagesAsync(int batchSize, CancellationToken cancellationToken = default);
    }
}
