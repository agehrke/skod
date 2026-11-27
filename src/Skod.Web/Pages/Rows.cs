namespace Skod.Web.Pages;

public enum RowState { Normal, Confirm, Done, Error }

/// <summary>One class in the schedule list; also the htmx swap unit for book/confirm.</summary>
public sealed record SessionRowModel(Session Session, OrderItem? Mine, bool Favorite)
{
    public RowState State { get; init; } = RowState.Normal;
    public string? Message { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool Started => Session.StartTime <= Clock.Now;
    public bool CanBook => !Started && Mine is null && (!Session.IsFull || Session.WaitlistEnabled);
    public string DomId => "s-" + Session.Id;
}

/// <summary>One booked item on the bookings page; also the htmx swap unit for cancel/confirm.</summary>
public sealed record BookingRowModel(OrderItem Item, bool Duplicate)
{
    public RowState State { get; init; } = RowState.Normal;
    public string? Message { get; init; }

    public bool Past => Item.EndTime is { } end && end <= Clock.Now;
    public bool CanCancel => Item.CanCancel && !Item.IsCancelled && !Past;
    public string DomId => "b-" + Item.ItemId;
}
