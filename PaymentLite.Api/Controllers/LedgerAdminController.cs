using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Services.RateLimiting;

namespace PaymentLite.Api.Controllers
{
    [ApiController]
    [Route("api/admin/ledger")]
    [Authorize(Policy = "AdminOnly")]
    [EnableRateLimiting(RateLimitPolicies.WriteHeavy)]
    public class LedgerAdminController : ControllerBase
    {
        private readonly IOpeningBalanceService _openingBalanceService;
        private readonly ILedgerService _ledgerService;

        public LedgerAdminController(
            IOpeningBalanceService openingBalanceService, ILedgerService ledgerService)
        {
            _openingBalanceService = openingBalanceService;
            _ledgerService = ledgerService;
        }

        [HttpPost("initialize-opening-balances")]
        public async Task<IActionResult> InitializeOpeningBalances(
            CancellationToken cancellationToken)
        {
            await _openingBalanceService.InitializeOpeningBalanceAsync(cancellationToken);

            return Ok(new
            {
                Message = "Opening balances initialized successfully."
            });
        }

        [HttpGet("reconcile")]
        public async Task<IActionResult> Reconcile(CancellationToken cancellationToken)
        {
            var results = await _ledgerService
                .ReconcileAccountBalancesAsync(cancellationToken);

            var reconciledCount = results.Count(r => r.IsReconciled);
            var discrepancyCount = results.Count(r => !r.IsReconciled);

            return Ok(new
            {
                TotalAccounts = results.Count,
                ReconciledAccounts = reconciledCount,
                AccountsWithDiscrepancies = discrepancyCount,
                Results = results
            });
        }
    }
}