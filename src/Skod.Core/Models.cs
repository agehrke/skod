using System.Text.Json;

namespace Skod;

public sealed record DataEnvelope<T>(T Data);

public sealed record ScheduleResponse(List<Session> Data, List<Practitioner>? Practitioners);

public sealed record Practitioner(string Id, string Name);

public sealed record SessionType(string Id, string Name, string? Description);

/// <summary>One scheduled class occurrence, from /api/schedule.</summary>
public sealed record Session(
    string Id,
    int Capacity,
    int RemainingCapacity,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    bool WaitlistEnabled,
    decimal Price,
    Practitioner? Practitioner,
    SessionType SessionType)
{
    public bool IsFull => RemainingCapacity <= 0;
    public string ShortId => Ids.Short(Id);
}

public sealed record Me(string Id, string FirstName, string LastName, string FullName, string Email, string? Phone = null);

public sealed record Basket(string? Id, string? OrderRef, string Status, List<BasketItem> Items);

public sealed record BasketItem(
    string Id,
    string OfferingId,
    string OfferingName,
    DateTimeOffset? Time,
    int? Duration,
    bool WillBeWaitlisted,
    ItemValidity? Validity);

public sealed record ItemValidity(bool Valid, JsonElement Errors);

public sealed record Order(string Id, string Ref, List<OrderItem> Items);

/// <summary>One booked item, scraped from /my-account/orders/{id}.</summary>
public sealed record OrderItem(
    string OrderId,
    string OrderRef,
    string ItemId,
    string OfferingId,
    string Name,
    DateTimeOffset? Time,
    int? Duration,
    string? Badge,
    bool CanCancel,
    string? CancelMessage,
    bool Cancelled,
    string Token)
{
    public string ShortId => Ids.Short(ItemId);
    public bool IsWaitlist => Badge?.Contains("waitlist", StringComparison.OrdinalIgnoreCase) == true;
    public bool IsCancelled => Cancelled || Badge?.Contains("cancel", StringComparison.OrdinalIgnoreCase) == true;
    public DateTimeOffset? EndTime => Time?.AddMinutes(Duration ?? 60);

    public string StatusText => IsCancelled ? "cancelled" : IsWaitlist ? "waitlist" : Badge is { Length: > 0 } b ? b.ToLowerInvariant() : "booked";
}

public sealed record BookingResult(string? OrderId, string? OrderRef, bool Waitlisted);

public static class Ids
{
    /// <summary>The ids are 24-hex Mongo ObjectIds; the last 6 chars (a counter) are unique enough to type.</summary>
    public static string Short(string id) => id.Length > 6 ? id[^6..] : id;
}
