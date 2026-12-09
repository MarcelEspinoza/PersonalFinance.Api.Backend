using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PersonalFinance.Api.Extensions;
using PersonalFinance.Api.Features.Calendar;
using PersonalFinance.Api.Features.Contracts;

namespace PersonalFinance.Api.Controllers
{
    public sealed class ConnectGoogleCalendarDto
    {
        [Required]
        [StringLength(30)]
        public string ReturnPath { get; set; } = "/zeus";
    }

    public sealed class UpdateGoogleCalendarColorsDto
    {
        [Range(1, 11)]
        public int ZeusColorId { get; set; }

        [Range(1, 11)]
        public int PasanacoColorId { get; set; }

        [Range(1, 11)]
        public int? TripColorId { get; set; }

        [Range(1, 11)]
        public int? DebtColorId { get; set; }
    }

    [ApiController]
    [Authorize]
    [Route("api/calendar/google")]
    public sealed class GoogleCalendarController(GoogleCalendarService service, GmailService gmail) : ControllerBase
    {
        [HttpGet]
        public async Task<ActionResult<GoogleCalendarStateDto>> Get(CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(await service.GetStateAsync(userId.Value, ct));
        }

        [HttpPost("connect")]
        public async Task<IActionResult> Connect(ConnectGoogleCalendarDto dto, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            return Ok(new { authorizationUrl = await service.StartConnectionAsync(userId.Value, dto.ReturnPath, ct) });
        }

        [HttpPut("colors")]
        public async Task<ActionResult<GoogleCalendarStateDto>> UpdateColors(
            UpdateGoogleCalendarColorsDto dto, CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            await service.UpdateColorsAsync(userId.Value, dto.ZeusColorId, dto.PasanacoColorId, dto.TripColorId, dto.DebtColorId, ct);
            return Ok(await service.GetStateAsync(userId.Value, ct));
        }

        [AllowAnonymous]
        [HttpGet("callback")]
        public async Task<IActionResult> Callback(
            [FromQuery, StringLength(2048)] string? state,
            [FromQuery, StringLength(8192)] string? code,
            [FromQuery, StringLength(300)] string? error, CancellationToken ct) =>
            Redirect(await gmail.OwnsStateAsync(state, ct)
                ? await gmail.CompleteConnectionAsync(state!, code, error, ct)
                : await service.CompleteConnectionAsync(state, code, error, ct));

        [HttpPost("retry")]
        public async Task<ActionResult<GoogleCalendarStateDto>> Retry(CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            await service.RetryAsync(userId.Value, ct);
            return Ok(await service.GetStateAsync(userId.Value, ct));
        }

        [HttpDelete]
        public async Task<ActionResult<GoogleCalendarStateDto>> Disconnect(CancellationToken ct)
        {
            var userId = User.GetUserId();
            if (userId is null) return Unauthorized();
            await service.DisconnectAsync(userId.Value, ct);
            return Ok(await service.GetStateAsync(userId.Value, ct));
        }
    }
}
