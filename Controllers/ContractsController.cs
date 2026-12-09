using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PersonalFinance.Api.Extensions;
using PersonalFinance.Api.Features.Contracts;
using PersonalFinance.Api.Models.Entities;

namespace PersonalFinance.Api.Controllers
{
    public sealed class GmailLabelDto
    {
        [Required]
        [StringLength(GmailConnection.LabelMaxLength)]
        public string Label { get; set; } = GmailConnection.DefaultLabel;
    }

    [ApiController]
    [Authorize]
    [Route("api/contracts")]
    public sealed class ContractsController(ContractService contracts, GmailService gmail, ContractExplainer explainer) : ControllerBase
    {
        [HttpGet]
        public async Task<ActionResult<IReadOnlyList<ContractSummaryDto>>> List(CancellationToken ct) =>
            User.GetUserId() is { } userId ? Ok(await contracts.ListAsync(userId, ct)) : Unauthorized();

        [HttpGet("{id:guid}")]
        public async Task<ActionResult<ContractDetailDto>> Get(Guid id, CancellationToken ct) =>
            User.GetUserId() is { } userId ? Ok(await contracts.GetAsync(userId, id, ct)) : Unauthorized();

        [HttpPost]
        public async Task<ActionResult<ContractDetailDto>> Create(ContractRequest request, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            var id = await contracts.CreateAsync(userId, request, ct);
            return Ok(await contracts.GetAsync(userId, id, ct));
        }

        [HttpPut("{id:guid}")]
        public async Task<ActionResult<ContractDetailDto>> Update(Guid id, ContractRequest request, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            await contracts.UpdateAsync(userId, id, request, ct);
            return Ok(await contracts.GetAsync(userId, id, ct));
        }

        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            await contracts.DeleteAsync(userId, id, ct);
            return NoContent();
        }

        [HttpPost("{id:guid}/documents")]
        [RequestSizeLimit(ContractDocument.MaxContentBytes + 1024 * 1024)]
        public async Task<ActionResult<ContractDetailDto>> Upload(Guid id, IFormFile file, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            if (file is null || file.Length == 0) return BadRequest(new { message = "Selecciona un archivo." });
            if (file.Length > ContractDocument.MaxContentBytes)
                return BadRequest(new { message = "El archivo no puede pasar de 5 MB." });
            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, ct);
            var versionId = await contracts.UploadAsync(userId, id,
                new ContractFile(file.FileName, file.ContentType ?? string.Empty, stream.ToArray()), ct);
            await explainer.ExplainAsync(versionId, ct);
            return Ok(await contracts.GetAsync(userId, id, ct));
        }

        [HttpGet("documents/{documentId:guid}")]
        public async Task<IActionResult> Download(Guid documentId, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            var file = await contracts.DownloadAsync(userId, documentId, ct);
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(file.Content, file.ContentType, file.FileName);
        }

        [HttpGet("pending")]
        public async Task<ActionResult<IReadOnlyList<ContractVersionDto>>> Pending(CancellationToken ct) =>
            User.GetUserId() is { } userId ? Ok(await contracts.PendingAsync(userId, ct)) : Unauthorized();

        [HttpPost("pending/{versionId:guid}/assign")]
        public async Task<IActionResult> Assign(Guid versionId, ContractPendingAssignRequest request, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            await contracts.AssignAsync(userId, versionId, request.ContractId, ct);
            return NoContent();
        }

        [HttpPost("pending/{versionId:guid}/create")]
        public async Task<ActionResult<ContractDetailDto>> CreateFromPending(
            Guid versionId, ContractPendingCreateRequest request, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            var id = await contracts.CreateFromPendingAsync(userId, versionId, request, ct);
            return Ok(await contracts.GetAsync(userId, id, ct));
        }

        [HttpDelete("pending/{versionId:guid}")]
        public async Task<IActionResult> Dismiss(Guid versionId, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            await contracts.DismissPendingAsync(userId, versionId, ct);
            return NoContent();
        }

        [HttpPost("versions/{versionId:guid}/explain")]
        public async Task<IActionResult> Explain(Guid versionId, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            await contracts.RequestExplanationAsync(userId, versionId, ct);
            await explainer.ExplainAsync(versionId, ct);
            return NoContent();
        }

        [HttpPost("versions/{versionId:guid}/read")]
        public async Task<IActionResult> Read(Guid versionId, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            await contracts.MarkReadAsync(userId, versionId, ct);
            return NoContent();
        }

        [HttpGet("notices")]
        public async Task<ActionResult<IReadOnlyList<ContractNoticeDto>>> Notices(CancellationToken ct) =>
            User.GetUserId() is { } userId ? Ok(await contracts.NoticesAsync(userId, ct)) : Unauthorized();

        [HttpGet("gmail")]
        public async Task<ActionResult<GmailStateDto>> GmailState(CancellationToken ct) =>
            User.GetUserId() is { } userId ? Ok(await gmail.GetStateAsync(userId, ct)) : Unauthorized();

        [HttpPost("gmail/connect")]
        public async Task<IActionResult> GmailConnect(CancellationToken ct) =>
            User.GetUserId() is { } userId
                ? Ok(new { authorizationUrl = await gmail.StartConnectionAsync(userId, ct) })
                : Unauthorized();

        [HttpPut("gmail/label")]
        public async Task<ActionResult<GmailStateDto>> GmailLabel(GmailLabelDto dto, CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            await gmail.SetLabelAsync(userId, dto.Label, ct);
            return Ok(await gmail.GetStateAsync(userId, ct));
        }

        [HttpPost("gmail/sync")]
        public async Task<ActionResult<GmailStateDto>> GmailSync(CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            await gmail.RequestSyncAsync(userId, ct);
            return Ok(await gmail.GetStateAsync(userId, ct));
        }

        [HttpDelete("gmail")]
        public async Task<ActionResult<GmailStateDto>> GmailDisconnect(CancellationToken ct)
        {
            if (User.GetUserId() is not { } userId) return Unauthorized();
            await gmail.DisconnectAsync(userId, ct);
            return Ok(await gmail.GetStateAsync(userId, ct));
        }
    }
}
