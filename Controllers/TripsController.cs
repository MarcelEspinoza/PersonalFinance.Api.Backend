using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PersonalFinance.Api.Extensions;
using PersonalFinance.Api.Features.Trips;

namespace PersonalFinance.Api.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/trips")]
    public sealed class TripsController(TripService service) : ControllerBase
    {
        [HttpGet]
        public async Task<ActionResult<IReadOnlyList<TripDto>>> List(
            [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await service.ListAsync(userId.Value, from, to, ct));
        }

        [HttpGet("candidate-entries")]
        public async Task<ActionResult<IReadOnlyList<TripCandidateEntryDto>>> CandidateEntries(
            [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? search, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await service.CandidatesAsync(userId.Value, from, to, search, ct));
        }

        [HttpGet("{id:guid}")]
        public async Task<ActionResult<TripDto>> Get(Guid id, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await service.GetAsync(userId.Value, id, ct));
        }

        [HttpPost]
        public async Task<ActionResult<TripDto>> Create(CreateTripDto dto, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await service.CreateAsync(userId.Value, dto, ct));
        }

        [HttpPut("{id:guid}")]
        public async Task<ActionResult<TripDto>> Update(Guid id, SaveTripDto dto, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await service.UpdateAsync(userId.Value, id, dto, ct));
        }

        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            await service.DeleteAsync(userId.Value, id, ct);
            return NoContent();
        }

        [HttpPost("{id:guid}/entries")]
        public async Task<ActionResult<TripDto>> AddEntries(Guid id, LinkTripEntriesDto dto, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await service.AddEntriesAsync(userId.Value, id, dto, ct));
        }

        [HttpDelete("{id:guid}/entries/{entryId:guid}")]
        public async Task<ActionResult<TripDto>> RemoveEntry(Guid id, Guid entryId, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await service.RemoveEntryAsync(userId.Value, id, entryId, ct));
        }
    }
}
