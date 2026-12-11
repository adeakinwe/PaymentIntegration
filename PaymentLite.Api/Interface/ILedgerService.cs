using PaymentLite.Api.Models;

namespace PaymentLite.Api.Interface
{
    public interface ILedgerService
    {
        Task PostPaymentEntriesToLedgerAsync(
            long paymentId,
            long senderAccountId,
            long receiverAccountId,
            decimal amount,
            CancellationToken cancellationToken = default);

        Task ReversePaymentLedgerEntriesAsync(
            long paymentId,
            CancellationToken cancellationToken = default);

        Task<List<AccountReconciliation>>ReconcileAccountBalancesAsync(
        CancellationToken cancellationToken = default);
    }
}