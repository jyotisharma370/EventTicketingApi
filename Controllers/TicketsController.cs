using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TicketingApi.Data;
using TicketingApi.Dtos;
using TicketingApi.Services;

namespace TicketingApi.Controllers;

[ApiController]
[Route("api/tickets")]
public class TicketsController : ControllerBase
{
    private readonly ITicketService _tickets;
    private readonly AppDbContext _db;
    private readonly ILogger<TicketsController> _logger;

    public TicketsController(ITicketService tickets, AppDbContext db, ILogger<TicketsController> logger)
    {
        _tickets = tickets;
        _db = db;
        _logger = logger;
    }

    [HttpGet("{id:int}", Name = "GetTicket")]
    [ProducesResponseType(typeof(TicketDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTicket(int id, CancellationToken ct)
    {
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (ticket is null)
        {
            return Problem(
                title: "Ticket not found",
                detail: $"No ticket exists with id {id}.",
                statusCode: StatusCodes.Status404NotFound);
        }

        return Ok(new TicketDto(
            ticket.Id, ticket.EventId, ticket.Status.ToString(),
            ticket.HolderName, ticket.ReservedAt));
    }

    [HttpPost("{id:int}/purchase")]
    [ProducesResponseType(typeof(TicketDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Purchase(int id, [FromBody] PurchaseRequest body, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var holder = body.HolderName.Trim();
        if (holder.Length == 0)
        {
            ModelState.AddModelError(nameof(body.HolderName), "holderName must be non-empty.");
            return ValidationProblem(ModelState);
        }

        var result = await _tickets.PurchaseAsync(id, holder, ct);

        return result.Outcome switch
        {
            PurchaseOutcome.Success => Ok(new TicketDto(
                result.Ticket!.Id, result.Ticket.EventId, result.Ticket.Status.ToString(),
                result.Ticket.HolderName, result.Ticket.ReservedAt)),

            PurchaseOutcome.TicketNotFound => Problem(
                title: "Ticket not found",
                detail: $"No ticket exists with id {id}.",
                statusCode: StatusCodes.Status404NotFound),

            PurchaseOutcome.NotReservedByHolder => Problem(
                title: "Ticket not purchasable",
                detail: "Ticket is not currently reserved by the given holder, or the reservation has expired.",
                statusCode: StatusCodes.Status409Conflict),

            _ => Problem(statusCode: StatusCodes.Status500InternalServerError),
        };
    }
}
