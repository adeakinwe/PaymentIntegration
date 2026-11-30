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

        public async Task MarkAsPublishedAsync(OutboxMessage outboxMessage, CancellationToken cancellationToken = default)
        {            
            outboxMessage.Status = "Published";
            outboxMessage.PublishedAt = DateTime.UtcNow;
            outboxMessage.NextAttemptAt = null;
            outboxMessage.LastError = null;

            await SaveChangesAsync();
        }

        public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}