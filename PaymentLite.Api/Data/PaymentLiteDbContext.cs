using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Models;

namespace PaymentLite.Api.Data
{
    public class PaymentLiteDbContext : DbContext
    {
        public PaymentLiteDbContext(DbContextOptions<PaymentLiteDbContext> options) : base(options)
        {
        }

        public DbSet<Account> Accounts { get; set; }
        public DbSet<Payment> Payments { get; set; }
        public DbSet<IdempotencyRecord> IdempotencyRecords { get; set; }
        public DbSet<OutboxMessage> OutboxMessages { get; set; }
        public DbSet<LedgerTransaction> LedgerTransactions { get; set; }
        public DbSet<LedgerEntry> LedgerEntries { get; set; }
        public DbSet<User> Users { get; set; }


        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<Account>(entity =>
            {
                entity.HasKey(a => a.Id);

                entity.Property(a => a.AccountNumber)
                    .IsRequired()
                    .HasMaxLength(50);

                entity.HasIndex(a => a.AccountNumber)
                    .IsUnique();

                entity.Property(a => a.Balance)
                   .HasPrecision(18, 2)
                   .IsRequired();

                // entity.Property(a => a.AvailableBalance)
                //     .HasPrecision(18, 2)
                //     .IsRequired();

                // entity.Property(a => a.ReservedBalance)
                //     .HasPrecision(18, 2)
                //     .IsRequired();

                entity.Property(a => a.Version)
                    .HasDefaultValue(1)
                    .ValueGeneratedOnAddOrUpdate()
                    .IsConcurrencyToken();         
           });

            modelBuilder.Entity<Payment>(entity =>
            {
                entity.HasKey(p => p.Id);

                entity.Property(p => p.Amount)
                    .HasPrecision(18, 2)
                    .IsRequired();

                entity.Property(p => p.Status)
                    .IsRequired()
                    //.HasConversion<string>()
                    .HasMaxLength(20);

                entity.Property(p => p.CreatedAt)
                    .IsRequired();
                entity.Property(p => p.GatewayReference)
                    .HasMaxLength(100);

                // entity.Property(p => p.IdempotencyKey)
                //     .IsRequired()
                //     .HasMaxLength(100);

                // entity.HasIndex(p => p.IdempotencyKey)
                //     .IsUnique();

                // entity.Property(p => p.ProviderReference)
                //     .HasMaxLength(100);

                // entity.Property(p => p.UpdatedAt)
                //     .IsRequired(false);

                // Sender relationship
                entity.HasOne<Account>()
                    .WithMany()
                    .HasForeignKey(p => p.SenderAccountId)
                    .OnDelete(DeleteBehavior.Restrict);

                // Receiver relationship
                entity.HasOne<Account>()
                    .WithMany()
                    .HasForeignKey(p => p.ReceiverAccountId)
                    .OnDelete(DeleteBehavior.Restrict);

                // Optimistic concurrency
                    // entity.Property(p => p.Version)
                    // .IsConcurrencyToken()
                    // .IsRequired();
            });
            
            modelBuilder.Entity<IdempotencyRecord>(entity =>
            {
                entity.HasKey(x => x.Id);

                entity.Property(x => x.Key)
                    .IsRequired()
                    .HasMaxLength(100);

                entity.HasIndex(x => x.Key)
                    .IsUnique();

                entity.Property(x => x.Response)
                    .IsRequired();

                entity.Property(x => x.CreatedAt)
                    .IsRequired();

                entity.HasOne(x => x.Payment)
                    .WithOne()
                    .HasForeignKey<IdempotencyRecord>(x => x.PaymentId)
                    .OnDelete(DeleteBehavior.Restrict);
            });
            
            modelBuilder.Entity<OutboxMessage>(entity =>
            {
                entity.HasKey(x => x.Id);

                entity.Property(x => x.Type)
                    .IsRequired()
                    .HasMaxLength(100);

                entity.Property(x => x.Payload)
                    .IsRequired()
                    .HasColumnType("json");

                entity.Property(x => x.Status)
                    .IsRequired()
                    .HasMaxLength(20);

                entity.Property(x => x.CreatedAt)
                    .IsRequired();

                entity.Property(x => x.LastError)
                    .HasMaxLength(2000);

                entity.HasIndex(x => new { x.Status, x.CreatedAt });
            });

            modelBuilder.Entity<LedgerTransaction>(entity =>
            {
                entity.HasKey(x => x.Id);

                entity.HasIndex(x => x.Reference)
                    .IsUnique();

                entity.Property(x => x.Reference)
                    .IsRequired()
                    .HasMaxLength(100);

                entity.Property(x => x.Type)
                    .IsRequired()
                    .HasMaxLength(30);

                entity.Property(x => x.Description)
                    .HasMaxLength(250);

                entity.Property(x => x.CreatedAt)
                    .IsRequired();

                // One transaction can have multiple entries.
                entity.HasMany(x => x.Entries)
                    .WithOne(x => x.LedgerTransaction)
                    .HasForeignKey(x => x.LedgerTransactionId)
                    .OnDelete(DeleteBehavior.Restrict);

                // A reversal references its original transaction.
                entity.HasOne<LedgerTransaction>()
                    .WithMany()
                    .HasForeignKey(x => x.ParentTransactionId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<LedgerEntry>(entity =>
            {
                entity.HasKey(x => x.Id);

                entity.Property(x => x.EntryType)
                    .IsRequired()
                    .HasMaxLength(10);

                entity.Property(x => x.Amount)
                    .HasPrecision(18, 2);

                entity.Property(x => x.CreatedAt)
                    .IsRequired();

                // Account relationship.
                entity.HasOne(x => x.Account)
                    .WithMany()
                    .HasForeignKey(x => x.AccountId)
                    .OnDelete(DeleteBehavior.Restrict);

                entity.HasIndex(x => x.LedgerTransactionId);

                entity.HasIndex(x => x.AccountId);
            });
            modelBuilder.Entity<User>(entity =>
            {
                entity.HasKey(x => x.Id);
                entity.HasIndex(e => e.Email).IsUnique();
                entity.Property(e => e.Email).IsRequired().HasMaxLength(100);
                entity.HasIndex(e => e.UserName).IsUnique();
                entity.Property(e => e.UserName).IsRequired().HasMaxLength(100);
                entity.Property(e => e.Role).IsRequired().HasMaxLength(100);
                entity.Property(e => e.PasswordHash).IsRequired();
                entity.Property(e => e.PasswordSalt).IsRequired();
                entity.Property(e => e.DateTimeCreated).IsRequired();
            });
        }

        private void EnforceLedgerImmutability()
        {
            var modifiedEntries = ChangeTracker.Entries()
                .Where(entry =>
                    (entry.Entity is LedgerTransaction ||
                     entry.Entity is LedgerEntry) &&
                    (entry.State == EntityState.Modified ||
                     entry.State == EntityState.Deleted));

            if (modifiedEntries.Any())
            {
                throw new InvalidOperationException(
                    "Posted ledger transactions and entries cannot be modified or deleted. Use a reversal transaction instead.");
            }
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            EnforceLedgerImmutability();

            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
        {
            EnforceLedgerImmutability();

            return base.SaveChangesAsync(
                acceptAllChangesOnSuccess,
                cancellationToken);
        }
    }
}