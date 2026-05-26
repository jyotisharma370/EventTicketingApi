using Microsoft.EntityFrameworkCore;
using TicketingApi.Data;
using TicketingApi.Dtos;
using TicketingApi.Entities;

namespace TicketingApi.Services;

public interface ITicketService
{
    Task<EventDetailsDto?> GetEventAsync(int eventId, CancellationToken ct);
    Task<ReserveResult> ReserveAsync(int eventId, string holderName, CancellationToken ct);
    Task<PurchaseResult> PurchaseAsync(int ticketId, string holderName, CancellationToken ct);
}

public enum ReserveOutcome { Success, EventNotFound, SoldOut }
public enum PurchaseOutcome { Success, TicketNotFound, NotReservedByHolder }

public record ReserveResult(ReserveOutcome Outcome, Ticket? Ticket = null);
public record PurchaseResult(PurchaseOutcome Outcome, Ticket? Ticket = null);

public class TicketService : ITicketService
{
    // Business rule: a reservation older than 10 minutes is considered expired
    // and the seat becomes available again.
    public static readonly TimeSpan ReservationTtl = TimeSpan.FromMinutes(10);

    private readonly AppDbContext _db;
    private readonly ILogger<TicketService> _logger;

    public TicketService(AppDbContext db, ILogger<TicketService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<EventDetailsDto?> GetEventAsync(int eventId, CancellationToken ct)
    {
        var ev = await _db.Events
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == eventId, ct);

        if (ev is null) return null;

        var now = DateTime.UtcNow;
        var cutoff = now - ReservationTtl;

        // Apply the "expired reservation counts as available" rule at read time.
        // Single-row aggregate keeps it in one round-trip without fetching ticket rows.
        var counts = await _db.Tickets
            .AsNoTracking()
            .Where(t => t.EventId == eventId)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Available = g.Sum(t =>
                    t.Status == TicketStatus.Available
                 || (t.Status == TicketStatus.Reserved && t.ReservedAt < cutoff)
                    ? 1 : 0),
                Reserved = g.Sum(t =>
                    t.Status == TicketStatus.Reserved && t.ReservedAt >= cutoff
                    ? 1 : 0),
                Sold = g.Sum(t => t.Status == TicketStatus.Sold ? 1 : 0),
            })
            .FirstOrDefaultAsync(ct);

        var available = counts?.Available ?? 0;
        var reserved  = counts?.Reserved  ?? 0;
        var sold      = counts?.Sold      ?? 0;

        return new EventDetailsDto(
            ev.Id,
            ev.Name,
            ev.StartsAt,
            ev.TotalSeats,
            available,
            reserved,
            sold);
    }

    public async Task<ReserveResult> ReserveAsync(int eventId, string holderName, CancellationToken ct)
    {
        var eventExists = await _db.Events.AnyAsync(e => e.Id == eventId, ct);
        if (!eventExists) return new ReserveResult(ReserveOutcome.EventNotFound);

        var now = DateTime.UtcNow;
        var cutoff = now - ReservationTtl;

        // We try a few times: another caller may grab the candidate we picked
        // between SELECT and UPDATE. The UPDATE is the source of truth — only
        // one transaction can flip a row from (Available | ExpiredReserved) to
        // Reserved because the WHERE clause re-checks the current state atomically.
        const int MaxAttempts = 5;

        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            // Pick a candidate: either truly Available, or Reserved-but-expired.
            var candidateId = await _db.Tickets
                .Where(t => t.EventId == eventId &&
                            (t.Status == TicketStatus.Available ||
                             (t.Status == TicketStatus.Reserved && t.ReservedAt < cutoff)))
                .OrderBy(t => t.Id)
                .Select(t => (int?)t.Id)
                .FirstOrDefaultAsync(ct);

            if (candidateId is null)
            {
                _logger.LogInformation(
                    "Reserve failed: event {EventId} sold out (holder={Holder})",
                    eventId, holderName);
                return new ReserveResult(ReserveOutcome.SoldOut);
            }

            // *** CONCURRENCY GUARD ***
            // Atomic compare-and-swap inside the database.
            // The WHERE clause re-asserts the precondition (Available, or
            // Reserved-and-expired) inside the same UPDATE that flips the row.
            // Two concurrent UPDATEs serialize on the row; only one matches
            // the precondition and changes 1 row — the other matches 0 rows
            // and we loop to try the next candidate.
            var affected = await _db.Tickets
                .Where(t => t.Id == candidateId &&
                            (t.Status == TicketStatus.Available ||
                             (t.Status == TicketStatus.Reserved && t.ReservedAt < cutoff)))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.Status, TicketStatus.Reserved)
                    .SetProperty(t => t.HolderName, holderName)
                    .SetProperty(t => t.ReservedAt, now), ct);

            if (affected == 1)
            {
                var ticket = await _db.Tickets
                    .AsNoTracking()
                    .FirstAsync(t => t.Id == candidateId, ct);

                _logger.LogInformation(
                    "Reserved ticket {TicketId} on event {EventId} for {Holder}",
                    ticket.Id, eventId, holderName);

                return new ReserveResult(ReserveOutcome.Success, ticket);
            }

            _logger.LogDebug(
                "Lost race on ticket {TicketId} for event {EventId}, attempt {Attempt}",
                candidateId, eventId, attempt + 1);
        }

        _logger.LogWarning(
            "Reserve gave up after {Attempts} attempts on event {EventId} (high contention)",
            MaxAttempts, eventId);
        return new ReserveResult(ReserveOutcome.SoldOut);
    }

    public async Task<PurchaseResult> PurchaseAsync(int ticketId, string holderName, CancellationToken ct)
    {
        var exists = await _db.Tickets.AnyAsync(t => t.Id == ticketId, ct);
        if (!exists) return new PurchaseResult(PurchaseOutcome.TicketNotFound);

        var cutoff = DateTime.UtcNow - ReservationTtl;

        // Same compare-and-swap pattern: a single UPDATE that requires the
        // ticket be Reserved, by THIS holder, and not yet expired.
        // Anything else -> 0 rows affected -> 409.
        var affected = await _db.Tickets
            .Where(t => t.Id == ticketId
                     && t.Status == TicketStatus.Reserved
                     && t.HolderName == holderName
                     && t.ReservedAt >= cutoff)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Status, TicketStatus.Sold), ct);

        if (affected != 1)
        {
            _logger.LogInformation(
                "Purchase rejected: ticket {TicketId} not reserved by {Holder} (or expired)",
                ticketId, holderName);
            return new PurchaseResult(PurchaseOutcome.NotReservedByHolder);
        }

        var ticket = await _db.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticketId, ct);
        _logger.LogInformation("Sold ticket {TicketId} to {Holder}", ticketId, holderName);
        return new PurchaseResult(PurchaseOutcome.Success, ticket);
    }
}
