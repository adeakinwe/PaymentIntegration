using Microsoft.AspNetCore.Mvc;
using PaymentLite.Api.Interface;

namespace PaymentLite.Api.Controllers
{
    [ApiController]
    [Route("api/admin/ledger")]
    public class LedgerAdminController : ControllerBase
    {
        private readonly IOpeningBalanceService _openingBalanceService;

        public LedgerAdminController(
            IOpeningBalanceService openingBalanceService)
        {
            _openingBalanceService = openingBalanceService;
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
    }
}