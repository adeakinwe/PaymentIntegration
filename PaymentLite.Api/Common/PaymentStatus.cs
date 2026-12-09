
namespace PaymentLite.Api.Common
{
    public static class PaymentStatus
    {
        public const string Pending = "Pending";
        public const string Initialized = "Initialized";
        public const string InitializationFailed = "InitializationFailed";
        public const string Compensated = "Compensated";
        public const string Processing = "Processing";

        public static bool CanTransition(string currentStatus, string newStatus)
        {
            return (currentStatus, newStatus) switch
            {
                (Pending, Processing) => true,
                (Processing, Initialized) => true,
                (Processing, InitializationFailed) => true,
                (InitializationFailed, Compensated) => true,

                _ => false
            };
        }

        public static void EnsureTransition(string currentStatus, string newStatus)
        {
            if (!CanTransition(currentStatus, newStatus))
            {
                throw new InvalidOperationException(
                    $"Invalid payment status transition: " +
                    $"{currentStatus} -> {newStatus}.");
            }
        }
    }
}
