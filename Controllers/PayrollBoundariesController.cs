using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PersonalFinance.Api.Extensions;
using PersonalFinance.Api.Features.Ledger.Common;
using PersonalFinance.Api.Features.Ledger.Dtos;

namespace PersonalFinance.Api.Controllers
{
    /// <summary>Nóminas que inician un mes financiero.</summary>
    [ApiController]
    [Authorize]
    [Route("api/payroll-boundaries")]
    public class PayrollBoundariesController : ControllerBase
    {
        private readonly PayrollBoundaryService _payroll;

        public PayrollBoundariesController(PayrollBoundaryService payroll) => _payroll = payroll;

        [HttpGet]
        public async Task<ActionResult<IReadOnlyList<PayrollBoundaryDto>>> List(CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await _payroll.ListAsync(userId.Value, ct));
        }

        [HttpPost("~/api/ledger-entries/{entryId:guid}/payroll")]
        public async Task<ActionResult<PayrollBoundaryDto>> Mark(
            Guid entryId, [FromBody] MarkPayrollDto dto, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await _payroll.MarkAsync(userId.Value, entryId, dto.Year, dto.Month, ct));
        }

        [HttpDelete("{boundaryId:guid}")]
        public async Task<IActionResult> Remove(Guid boundaryId, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            await _payroll.RemoveAsync(userId.Value, boundaryId, ct);
            return NoContent();
        }

        [HttpGet("{boundaryId:guid}/review")]
        public async Task<ActionResult<PayrollReviewDto>> Review(Guid boundaryId, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await _payroll.ReviewAsync(userId.Value, boundaryId, ct));
        }

        [HttpPost("{boundaryId:guid}/move-entries")]
        public async Task<ActionResult<object>> MoveEntries(
            Guid boundaryId, [FromBody] MoveEntriesDto dto, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(new { moved = await _payroll.MoveEntriesAsync(userId.Value, boundaryId, dto.EntryIds, ct) });
        }

        [HttpPost("{boundaryId:guid}/move-forecasts")]
        public async Task<ActionResult<object>> MoveForecasts(
            Guid boundaryId, [FromBody] MoveEntriesDto dto, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(new { moved = await _payroll.MoveForecastsAsync(userId.Value, boundaryId, dto.EntryIds, ct) });
        }
    }
}
