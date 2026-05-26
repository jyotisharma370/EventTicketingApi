using Microsoft.AspNetCore.Mvc;
using TicketingApi.Dtos;
using TicketingApi.Services;

namespace TicketingApi.Controllers;

[ApiController]
[Route("api/events")]
public class EventsController : ControllerBase
{
    private readonly ITicketService _tickets;
    private readonly ILogger<EventsController> _logger;

    public EventsController(ITicketService tickets, ILogger<EventsController> logger)
    {
        _tickets = tickets;
        _logger = logger;
    }

    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(EventDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEvent(int id, CancellationToken ct)
    {
        var details = await _tickets.GetEventAsync(id, ct);
        if (details is null)
        {
            _logger.LogInformation("GET event {EventId}: not found", id);
            return Problem(
                title: "Event not found",
                detail: $"No event exists with id {id}.",
                statusCode: StatusCodes.Status404NotFound);
        }

        _logger.LogInformation("GET event {EventId}: returned details", id);
        return Ok(details);
    }

    [HttpPost("{id:int}/reserve")]
    [ProducesResponseType(typeof(TicketDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reserve(int id, [FromBody] ReserveRequest body, CancellationToken ct)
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

        var result = await _tickets.ReserveAsync(id, holder, ct);

        return result.Outcome switch
        {
            ReserveOutcome.Success => CreatedAtAction(
                actionName: nameof(TicketsController.GetTicket),
                controllerName: "Tickets",
                routeValues: new { id = result.Ticket!.Id },
                value: new TicketDto(
                    result.Ticket.Id,
                    result.Ticket.EventId,
                    result.Ticket.Status.ToString(),
                    result.Ticket.HolderName,
                    result.Ticket.ReservedAt)),

            ReserveOutcome.EventNotFound => Problem(
                title: "Event not found",
                detail: $"No event exists with id {id}.",
                statusCode: StatusCodes.Status404NotFound),

            ReserveOutcome.SoldOut => Problem(
                title: "No tickets available",
                detail: "All tickets for this event are currently reserved or sold.",
                statusCode: StatusCodes.Status409Conflict),

            _ => Problem(statusCode: StatusCodes.Status500InternalServerError),
        };
    }
}
