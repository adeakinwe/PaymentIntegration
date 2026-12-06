using System.Data;
using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Data;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;

namespace PaymentLite.Api.Repository
{
    public class OutboxRepository : IOutboxRepository
    {
        private PaymentLiteDbContext _context;

        public OutboxRepository(PaymentLiteDbContext context)
        {
            _context = context;
        }

        public async Task AddAsync(OutboxMessage message)
        {
            await _context.OutboxMessages.AddAsync(message);
        }

        public Task<OutboxMessage?> GetByIdAsync(long id, CancellationToken cancellationToken = default)
        {
            return _context.OutboxMessages.Where(m => m.Id == id).FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<List<OutboxMessage>> GetPendingMessagesAsync(int batchSize, CancellationToken cancellationToken = default)
        {
            DateTime now = DateTime.UtcNow;
            
            return await _context.OutboxMessages
            .Where(m => m.Status == "Pending" &&
            (m.NextAttemptAt == null ||
             m.NextAttemptAt <= now))
            .OrderBy(m => m.CreatedAt).Take(batchSize).ToListAsync(cancellationToken);
        }

        public async Task<bool> MarkAsPublishedAsync(long messageId, string claimId, CancellationToken cancellationToken = default)
        {
            var publishedAt = DateTime.UtcNow;

            var affectedRows = await _context.OutboxMessages
                .Where(x =>
                    x.Id == messageId &&
                    x.Status == "Processing" &&
                    x.ClaimId == claimId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, "Published")
                    .SetProperty(x => x.PublishedAt, publishedAt)
                    .SetProperty(x => x.ClaimId, (string?)null)
                    .SetProperty(x => x.LockedUntil, (DateTime?)null),
                    cancellationToken);

            return affectedRows == 1;
        }
        public async Task<List<OutboxMessage>> ClaimPendingMessagesAsync(int batchSize, CancellationToken cancellationToken = default)
        {
            if (batchSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(batchSize));

            await using var transaction =
                await _context.Database.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted,
                    cancellationToken);

            var messages = await _context.OutboxMessages
                .FromSqlInterpolated($"""
            SELECT *
            FROM `OutboxMessages`
            WHERE
            (
                `Status` = 'Pending'
                AND (
                    `NextAttemptAt` IS NULL
                    OR `NextAttemptAt` <= UTC_TIMESTAMP(6)
                )
            )
            OR
            (
                `Status` = 'Processing'
                AND (
                    `LockedUntil` IS NULL
                    OR `LockedUntil` <= UTC_TIMESTAMP(6)
                )
            )            
            ORDER BY `CreatedAt`
            LIMIT {batchSize}
            FOR UPDATE SKIP LOCKED
            """) /* THESE ROWS ARE BEING PROCESSED AND ARE TO BE UPDATED, OTHER PUBLISHERS SHOULD SKIP BECAUSE IT IS CURRENTLY LOCKED */
                .ToListAsync(cancellationToken);

            if (messages.Count == 0)
            {
                await transaction.CommitAsync(cancellationToken);
                return messages;
            }

            var claimId = Guid.NewGuid().ToString("N");
            var lockedUntil = DateTime.UtcNow.AddMinutes(2);

            foreach (var message in messages)
            {
                message.Status = "Processing";
                message.ClaimId = claimId;
                message.LockedUntil = lockedUntil;
            }

            await _context.SaveChangesAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            return messages;
        }

        public async Task<bool> RecordPublishFailureAsync(long messageId, string claimId, int attemptCount,string error,
            DateTime? nextAttemptAt, CancellationToken cancellationToken = default)
        {
            var status = nextAttemptAt.HasValue
                ? "Pending"
                : "PublishFailed";

            var affectedRows = await _context.OutboxMessages
                .Where(x =>
                    x.Id == messageId &&
                    x.Status == "Processing" &&
                    x.ClaimId == claimId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, status)
                    .SetProperty(x => x.AttemptCount, attemptCount)
                    .SetProperty(x => x.LastError, error)
                    .SetProperty(x => x.NextAttemptAt, nextAttemptAt)
                    .SetProperty(x => x.ClaimId, (string?)null)
                    .SetProperty(x => x.LockedUntil, (DateTime?)null),
                    cancellationToken);

            return affectedRows == 1;
        }

        public async Task<List<OutboxMessage>> GetPublishFailedMessagesAsync(int batchSize,CancellationToken cancellationToken = default)
        {
            return await _context.OutboxMessages
                .Where(x => x.Status == "PublishFailed")
                .OrderBy(x => x.CreatedAt)
                .Take(batchSize)
                .ToListAsync(cancellationToken);
        }

        public async Task<List<OutboxMessage>> GetConsumerFailedMessagesAsync(int batchSize, CancellationToken cancellationToken = default)
        {
            return await _context.OutboxMessages
                .Where(x => x.Status == "ConsumerFailed")
                .OrderBy(x => x.CreatedAt)
                .Take(batchSize)
                .ToListAsync(cancellationToken);
        }
        public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}