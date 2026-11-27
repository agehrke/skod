using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Skod;

Console.OutputEncoding = Encoding.UTF8;

CliArgs cli;
try
{
    cli = CliArgs.Parse(args);
}
catch (ArgumentException e)
{
    Ui.Error(e.Message);
    return 2;
}

if (cli.Command is null or "help" || cli.Has("--help"))
{
    Ui.PrintHelp();
    return 0;
}

try
{
    return await new App(cli).RunAsync();
}
catch (TrybeException e)
{
    Ui.Error(e.Message);
    return 1;
}
catch (HttpRequestException e)
{
    Ui.Error("Network error: " + e.Message);
    return 1;
}
catch (TaskCanceledException)
{
    Ui.Error("The request timed out.");
    return 1;
}

sealed partial class App(CliArgs cli)
{
    static readonly string[] Commands = ["whoami", "list", "ls", "book", "bookings", "mine", "cancel", "logout"];

    public async Task<int> RunAsync()
    {
        if (!Commands.Contains(cli.Command))
        {
            Ui.Error($"Unknown command '{cli.Command}'. Run 'skod help'.");
            return 2;
        }

        if (cli.Command == "logout")
        {
            TrybeClient.DeleteCookies();
            Console.WriteLine("Session cache removed.");
            return 0;
        }

        using var client = new TrybeClient(TrybeClient.DefaultCookieFile, cli.Has("--verbose"));
        var me = await client.EnsureLoggedInAsync(Credentials.Load());

        return cli.Command switch
        {
            "whoami" => WhoAmI(me),
            "list" or "ls" => await List(client),
            "book" => await Book(client, me),
            "bookings" or "mine" => await Bookings(client),
            "cancel" => await Cancel(client),
            _ => 2,
        };
    }

    static int WhoAmI(Me me)
    {
        Console.WriteLine($"Logged in as {me.FullName} <{me.Email}>");
        return 0;
    }

    // ------------------------------------------------------------------ list

    async Task<int> List(TrybeClient client)
    {
        var today = Clock.Today;
        var pos = cli.Positional.ToList();
        var days = cli.Int("--days", 7);
        DateOnly from = today, to = today.AddDays(days - 1);
        if (pos.Count > 0 && DateArgs.TryParseDay(pos[0], today, out var day))
        {
            pos.RemoveAt(0);
            from = day;
            to = cli.Options.ContainsKey("--days") ? day.AddDays(days - 1) : day;
        }
        var filter = string.Join(' ', pos);

        var scheduleTask = client.GetScheduleAsync(from, to);
        var ordersTask = client.GetOrdersAsync();
        var mine = MyBookings(await ordersTask);
        var now = Clock.Now;

        var sessions = (await scheduleTask)
            .Where(s => s.EndTime > now && Matches(s, filter))
            .Where(s => !cli.Has("--free") || !s.IsFull)
            .ToList();

        if (sessions.Count == 0)
        {
            Console.WriteLine($"No classes found{(filter.Length > 0 ? $" matching '{filter}'" : "")} between {Clock.Day(from)} and {Clock.Day(to)}.");
            return 0;
        }

        foreach (var group in sessions.GroupBy(s => Clock.LocalDate(s.StartTime)))
        {
            Ui.Header(Clock.Day(group.Key));
            foreach (var s in group) PrintSession(s, mine);
        }
        return 0;
    }

    static void PrintSession(Session s, ILookup<(string, DateTimeOffset), OrderItem>? mine = null)
    {
        var booked = mine?[(s.SessionType.Id, s.StartTime)].FirstOrDefault();
        Console.Write($"  {Clock.Time(s.StartTime)}  {Ui.Fit(s.SessionType.Name, 44)} {Ui.Fit(s.Practitioner?.Name ?? "", 22)} ");

        var capacity = s.IsFull
            ? s.WaitlistEnabled ? "full (waitlist)" : "full"
            : $"{s.RemainingCapacity}/{s.Capacity} free";
        Ui.Write(Ui.Fit(capacity, 16), s.IsFull ? ConsoleColor.Red : s.RemainingCapacity <= 3 ? ConsoleColor.Yellow : ConsoleColor.Green);

        Console.Write($" {s.ShortId}");
        if (booked != null)
            Ui.Write($"  ✓ {booked.StatusText}", ConsoleColor.Cyan);
        Console.WriteLine();
    }

    // ------------------------------------------------------------------ book

    async Task<int> Book(TrybeClient client, Me me)
    {
        var session = await ResolveSession(client);
        if (session is null) return 1;

        Ui.Header(Clock.Day(Clock.LocalDate(session.StartTime)));
        PrintSession(session);

        if (session.StartTime <= Clock.Now)
        {
            Ui.Error("That class has already started.");
            return 1;
        }

        var existing = (await client.GetOrdersAsync())
            .SelectMany(o => o.Items)
            .Where(i => !i.IsCancelled && i.OfferingId == session.SessionType.Id && i.Time == session.StartTime)
            .ToList();
        if (existing.Count > 0 && !cli.Has("--force"))
        {
            Ui.Warn($"You already have this class: {string.Join(", ", existing.Select(i => $"{i.StatusText} in order {i.OrderRef}"))}. Use --force to book again.");
            return 1;
        }

        if (session.IsFull)
        {
            if (!session.WaitlistEnabled)
            {
                Ui.Error("The class is full and has no waitlist.");
                return 1;
            }
            Ui.Warn("The class is full, so you will be put on the WAITLIST.");
        }

        if (!Ui.Confirm(session.IsFull ? "Join the waitlist?" : "Book this class?", cli.Has("--yes")))
            return 1;

        var result = await client.BookAsync(session, me);
        var reference = result.OrderRef is { } r ? $" Order ref {r}." : "";
        Ui.Ok(result.Waitlisted ? $"You're on the waitlist.{reference}" : $"Booked!{reference}");
        return 0;
    }

    async Task<Session?> ResolveSession(TrybeClient client)
    {
        var pos = cli.Positional;
        var today = Clock.Today;

        if (pos.Count == 1 && ParseShortId(pos[0]) is { } id)
        {
            var all = await client.GetScheduleAsync(today, today.AddDays(cli.Int("--days", 14) - 1));
            return PickOne(all.Where(s => s.Id.EndsWith(id, StringComparison.OrdinalIgnoreCase)).ToList(), $"id {id}");
        }

        if (pos.Count < 2 || !DateArgs.TryParseDay(pos[0], today, out var day) || !DateArgs.TryParseTime(pos[1], out var time))
        {
            Ui.Error("Usage: skod book <day> <time> [filter]   or   skod book <id>");
            return null;
        }

        var filter = string.Join(' ', pos.Skip(2));
        var sessions = await client.GetScheduleAsync(day, day);
        var matches = sessions.Where(s => Clock.LocalTime(s.StartTime) == time && Matches(s, filter)).ToList();
        if (matches.Count == 0)
        {
            Ui.Error($"No class{(filter.Length > 0 ? $" matching '{filter}'" : "")} starts at {time:HH\\:mm} on {Clock.Day(day)}.");
            var near = sessions.Where(s => Math.Abs((Clock.LocalTime(s.StartTime) - time).TotalHours) <= 2 || Math.Abs((time - Clock.LocalTime(s.StartTime)).TotalHours) <= 2).ToList();
            if (near.Count > 0)
            {
                Console.WriteLine("Nearby that day:");
                foreach (var s in near) PrintSession(s);
            }
            return null;
        }
        return PickOne(matches, filter.Length > 0 ? $"'{filter}'" : "that time");
    }

    static Session? PickOne(List<Session> matches, string what)
    {
        switch (matches.Count)
        {
            case 1:
                return matches[0];
            case 0:
                Ui.Error($"No upcoming class matches {what}.");
                return null;
            default:
                Ui.Error($"{matches.Count} classes match {what}. Add a filter word or use the id:");
                foreach (var s in matches) PrintSession(s);
                return null;
        }
    }

    // ------------------------------------------------------------------ bookings

    async Task<int> Bookings(TrybeClient client)
    {
        var previous = cli.Has("--previous");
        var items = await MyItems(client, previous);
        if (items.Count == 0)
        {
            Console.WriteLine(previous ? "No previous bookings." : "No upcoming bookings.");
            return 0;
        }

        var duplicates = items.Where(i => !i.IsCancelled)
            .GroupBy(i => (i.OfferingId, i.Time))
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToHashSet();

        foreach (var i in items) PrintItem(i, duplicates.Contains(i));
        if (duplicates.Count > 0)
            Ui.Warn("Some classes appear more than once (marked with !). Cancel the extra ones with 'skod cancel <id>'.");
        return 0;
    }

    static void PrintItem(OrderItem i, bool duplicate = false)
    {
        var when = i.Time is { } t ? Clock.DayTime(t) : "?";
        Console.Write($"  {Ui.Fit(when, 16)}  {Ui.Fit(i.Name, 44)} ");
        Ui.Write(Ui.Fit(i.StatusText, 10), i.IsCancelled ? ConsoleColor.DarkGray : i.IsWaitlist ? ConsoleColor.Yellow : ConsoleColor.Green);
        Console.Write($" {Ui.Fit(i.OrderRef, 7)} {i.ShortId}");
        if (duplicate) Ui.Write("  ! duplicate", ConsoleColor.Red);
        if (!i.CanCancel && !i.IsCancelled) Ui.Write("  (can't cancel online)", ConsoleColor.DarkGray);
        Console.WriteLine();
    }

    // ------------------------------------------------------------------ cancel

    async Task<int> Cancel(TrybeClient client)
    {
        var pos = cli.Positional;
        var items = (await MyItems(client, previous: false)).Where(i => !i.IsCancelled).ToList();

        List<OrderItem> matches;
        if (pos.Count == 1 && ParseShortId(pos[0]) is { } id)
        {
            matches = items.Where(i => i.ItemId.EndsWith(id, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        else if (pos.Count >= 2 && DateArgs.TryParseDay(pos[0], Clock.Today, out var day) && DateArgs.TryParseTime(pos[1], out var time))
        {
            var filter = string.Join(' ', pos.Skip(2));
            matches = items.Where(i => i.Time is { } t && Clock.LocalDate(t) == day && Clock.LocalTime(t) == time
                                       && (filter.Length == 0 || Text.ContainsAll(i.Name, filter))).ToList();
        }
        else
        {
            Ui.Error("Usage: skod cancel <day> <time> [filter]   or   skod cancel <id>   (ids are shown by 'skod bookings')");
            return 2;
        }

        if (matches.Count == 0)
        {
            Ui.Error("No matching upcoming booking. See 'skod bookings'.");
            return 1;
        }
        if (matches.Count > 1)
        {
            Ui.Error($"{matches.Count} bookings match. Pick one with 'skod cancel <id>':");
            foreach (var i in matches) PrintItem(i);
            return 1;
        }

        var item = matches[0];
        PrintItem(item);
        if (!item.CanCancel)
        {
            Ui.Error(item.CancelMessage ?? "This booking can't be cancelled online.");
            return 1;
        }
        if (!Ui.Confirm(item.IsWaitlist ? "Leave the waitlist?" : "Cancel this booking?", cli.Has("--yes")))
            return 1;

        await client.CancelAsync(item);
        Ui.Ok("Cancelled.");
        return 0;
    }

    // ------------------------------------------------------------------ helpers

    static async Task<List<OrderItem>> MyItems(TrybeClient client, bool previous)
    {
        var now = Clock.Now;
        return (await client.GetOrdersAsync(previous))
            .SelectMany(o => o.Items)
            .Where(i => previous || i.EndTime is null || i.EndTime > now)
            .OrderBy(i => i.Time ?? DateTimeOffset.MaxValue)
            .ToList();
    }

    static ILookup<(string, DateTimeOffset), OrderItem> MyBookings(IEnumerable<Order> orders) =>
        orders.SelectMany(o => o.Items)
            .Where(i => !i.IsCancelled && i.Time.HasValue)
            .OrderBy(i => i.IsWaitlist) // prefer showing "booked" over "waitlist"
            .ToLookup(i => (i.OfferingId, i.Time!.Value));

    static bool Matches(Session s, string filter) =>
        filter.Length == 0 || Text.ContainsAll(s.SessionType.Name + " " + s.Practitioner?.Name, filter);

    static string? ParseShortId(string arg)
    {
        var s = arg.TrimStart('#');
        return ShortIdRegex().IsMatch(s) && (arg.StartsWith('#') || s.Length >= 6) ? s : null;
    }

    [GeneratedRegex("^[0-9a-fA-F]{4,24}$")]
    private static partial Regex ShortIdRegex();
}

static class Text
{
    /// <summary>Every word of the filter appears in the text (case and accent insensitive).</summary>
    public static bool ContainsAll(string text, string filter) =>
        filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
}

sealed class CliArgs
{
    static readonly Dictionary<string, string> Aliases = new()
    {
        ["-y"] = "--yes", ["-v"] = "--verbose", ["-h"] = "--help", ["-d"] = "--days", ["-p"] = "--previous",
    };
    static readonly HashSet<string> BoolFlags = ["--yes", "--verbose", "--help", "--previous", "--free", "--force"];
    static readonly HashSet<string> ValueOptions = ["--days"];

    public string? Command { get; private set; }
    public List<string> Positional { get; } = [];
    public HashSet<string> Flags { get; } = [];
    public Dictionary<string, string> Options { get; } = [];

    public bool Has(string flag) => Flags.Contains(flag);

    public int Int(string option, int fallback)
    {
        if (!Options.TryGetValue(option, out var v)) return fallback;
        return int.TryParse(v, out var n) && n > 0 ? n : throw new TrybeException($"{option} needs a positive number, got '{v}'.");
    }

    public static CliArgs Parse(string[] args)
    {
        var cli = new CliArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith('-') && !(a.Length > 1 && char.IsDigit(a[1])))
            {
                var (name, inlineValue) = a.Split('=', 2) is [var n, var v] ? (n, v) : (a, null);
                name = Aliases.GetValueOrDefault(name, name);
                if (BoolFlags.Contains(name)) cli.Flags.Add(name);
                else if (ValueOptions.Contains(name))
                    cli.Options[name] = inlineValue ?? (i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{name} needs a value."));
                else throw new ArgumentException($"Unknown option '{a}'. Run 'skod help'.");
            }
            else if (cli.Command is null) cli.Command = a.ToLowerInvariant();
            else cli.Positional.Add(a);
        }
        return cli;
    }
}

static class Ui
{
    static readonly bool Color = !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null;

    public static void Write(string text, ConsoleColor color)
    {
        if (!Color)
        {
            Console.Write(text);
            return;
        }
        var old = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ForegroundColor = old;
    }

    public static void Header(string text)
    {
        Console.WriteLine();
        Write(text, ConsoleColor.White);
        Console.WriteLine();
    }

    public static void Ok(string msg)
    {
        Write(msg, ConsoleColor.Green);
        Console.WriteLine();
    }

    public static void Warn(string msg)
    {
        Write(msg, ConsoleColor.Yellow);
        Console.WriteLine();
    }

    public static void Error(string msg)
    {
        var old = Console.ForegroundColor;
        if (!Console.IsErrorRedirected) Console.ForegroundColor = ConsoleColor.Red;
        Console.Error.WriteLine(msg);
        Console.ForegroundColor = old;
    }

    public static string Fit(string s, int width) =>
        s.Length > width ? s[..(width - 1)] + "…" : s.PadRight(width);

    public static bool Confirm(string question, bool assumeYes)
    {
        if (assumeYes) return true;
        if (Console.IsInputRedirected)
        {
            Error($"{question} Refusing without a terminal; pass --yes to confirm.");
            return false;
        }
        Console.Write($"{question} [y/N] ");
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        if (answer is "y" or "yes" or "j" or "ja") return true;
        Console.WriteLine("Aborted.");
        return false;
    }

    public static void PrintHelp() => Console.WriteLine("""
        skod: book Skodsborg fitness classes from the terminal (skodsborg.try.be)

        Usage:
          skod list [day] [filter...] [--days N] [--free]   Show classes (default: next 7 days)
          skod book <day> <time> [filter...] [--yes]        Book a class (joins the waitlist if full)
          skod book <id> [--yes]                           Book by the id shown in 'list'
          skod bookings [--previous]                        Show your bookings
          skod cancel <day> <time> [filter...] [--yes]      Cancel a booking
          skod cancel <id> [--yes]                         Cancel by the id shown in 'bookings'
          skod whoami                                       Check the login
          skod logout                                       Forget the cached session

        Days:  today, tomorrow, mon..sun (also Danish: man, tir, ons, tor, fre, lør, søn),
               2026-12-01, 1/12, 1.12
        Times: 7, 0700, 7:00, 07.00
        Filter words match the class or instructor name, e.g. 'cross', 'yoga camilla'.

        Options:
          -y, --yes       Don't ask for confirmation
          -d, --days N    How many days to look ahead
          --free          Only classes with free spots
          --force         Book even if you already hold that class
          -v, --verbose   Log HTTP requests to stderr

        Credentials come from TRYBE_EMAIL / TRYBE_PASSWORD (environment or .env).

        Examples:
          skod list tue cross
          skod book tue 7 cross
          skod cancel 0be617
        """);
}
