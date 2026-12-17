using Microsoft.EntityFrameworkCore;

namespace PaymentLite.Api.Data
{
    public static class DbUpdate
    {
        public static void PopulateDb(IApplicationBuilder app)
        {
            using (var serviceScope = app.ApplicationServices.CreateScope())
            {
                Console.WriteLine("Starting database migration...");
                try
                {
                    var context = serviceScope.ServiceProvider.GetRequiredService<PaymentLiteDbContext>();
                    SeedData(context);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error during database migration: {ex}");
                    throw;  // Preserve stack trace
                }
            }

        }

        public static void SeedData(PaymentLiteDbContext context)
        {
            Console.WriteLine("Running database migration...");
            bool migrationSuccess = false;
            int maxRetries = 5;
            int retryDelay = 5000; // 5 seconds

            for (int i = 0; i < maxRetries; i++)
            {
                try
                {
                    context.Database.Migrate();
                    migrationSuccess = true;
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Migration attempt {i + 1} failed: {ex.Message}");
                    Thread.Sleep(retryDelay); // Wait before retrying
                }
            }

            if (!migrationSuccess)
            {
                Console.WriteLine("Migration failed after multiple attempts. Exiting...");
                return;
            }
            else
            {
                Console.WriteLine("Database migration completed");
            }
        }
    }
}