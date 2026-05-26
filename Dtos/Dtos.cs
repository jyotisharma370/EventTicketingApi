using System.ComponentModel.DataAnnotations;

namespace TicketingApi.Dtos;

public record EventDetailsDto(
    int Id,
    string Name,
    DateTime StartsAt,
    int TotalSeats,
    int AvailableCount,
    int ReservedCount,
    int SoldCount);

public class ReserveRequest
{
    [Required(AllowEmptyStrings = false, ErrorMessage = "holderName is required.")]
    [StringLength(200, MinimumLength = 1)]
    public string HolderName { get; set; } = string.Empty;
}

public class PurchaseRequest
{
    [Required(AllowEmptyStrings = false, ErrorMessage = "holderName is required.")]
    [StringLength(200, MinimumLength = 1)]
    public string HolderName { get; set; } = string.Empty;
}

public record TicketDto(
    int Id,
    int EventId,
    string Status,
    string? HolderName,
    DateTime? ReservedAt);
