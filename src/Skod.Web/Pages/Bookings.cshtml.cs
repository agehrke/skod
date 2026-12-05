using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Skod.Web.Services;

namespace Skod.Web.Pages;

public class BookingsModel(TrybeAccessFactory trybeFactory, ScheduleCache schedule, ILogger<BookingsModel> log) : PageModel
{
    TrybeAccess Trybe => field ??= trybeFactory.For(User.UserId());

    public List<BookingRowModel> Rows { get; private set; } = [];
    public int DuplicateCount { get; private set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync()
    {
        try
        {
            Rows = await BuildRows();
            DuplicateCount = Rows.Count(r => r.Duplicate);
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(e, "Loading bookings failed");
            Error = "Couldn't load your bookings from Skodsborg. Try again in a moment.";
        }
    }

    public async Task<IActionResult> OnGetRowAsync(string item) => await RowResult(item, r => r);

    public async Task<IActionResult> OnGetConfirmAsync(string item) => await RowResult(item, r => r with { State = RowState.Confirm });

    public async Task<IActionResult> OnPostCancelAsync(string item)
    {
        var row = await FindRow(item);
        if (row is null) return Gone();
        if (!row.CanCancel)
            return Partial("_BookingRow", row with { State = RowState.Error, Message = row.Item.CancelMessage ?? "This booking can't be cancelled online." });

        try
        {
            await Trybe.CancelAsync(row.Item, schedule);
            log.LogInformation("Cancelled item {Item} of order {Order}", row.Item.ItemId, row.Item.OrderRef);
            var fresh = await FindRow(item);
            return Partial("_BookingRow", (fresh ?? row) with
            {
                State = RowState.Done,
                Message = row.Item.IsWaitlist ? "You've left the waitlist." : "Cancelled.",
            });
        }
        catch (Exception e) when (e is TrybeException or HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(e, "Cancelling {Item} failed", item);
            return Partial("_BookingRow", row with { State = RowState.Error, Message = e is TrybeException ? e.Message : "Skodsborg didn't answer. Reload to check whether it was cancelled." });
        }
    }

    /// <summary>Today's bookings (including ones already over) and everything after.</summary>
    async Task<List<BookingRowModel>> BuildRows()
    {
        var today = Clock.Today;
        var items = (await Trybe.GetOrdersAsync())
            .SelectMany(o => o.Items)
            .Where(i => i.Time is not { } t || Clock.LocalDate(t) >= today)
            .OrderBy(i => i.Time ?? DateTimeOffset.MaxValue)
            .ThenBy(i => i.IsCancelled)
            .ToList();

        var duplicates = items.Where(i => !i.IsCancelled)
            .GroupBy(i => (i.OfferingId, i.Time))
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(i => i.ItemId))
            .ToHashSet();

        return items.Select(i => new BookingRowModel(i, duplicates.Contains(i.ItemId))).ToList();
    }

    async Task<IActionResult> RowResult(string item, Func<BookingRowModel, BookingRowModel> shape) =>
        await FindRow(item) is { } row ? Partial("_BookingRow", shape(row)) : Gone();

    async Task<BookingRowModel?> FindRow(string itemId) =>
        (await BuildRows()).FirstOrDefault(r => r.Item.ItemId == itemId);

    ContentResult Gone() => Content("""<li class="row"><p class="msg msg-error">This booking is no longer listed. Reload the page.</p></li>""", "text/html");
}
