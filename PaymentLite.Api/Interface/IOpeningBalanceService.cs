namespace PaymentLite.Api.Interface
{
    public interface IOpeningBalanceService
    {
        Task InitializeOpeningBalanceAsync(
            CancellationToken cancellationToken = default);
    }
}