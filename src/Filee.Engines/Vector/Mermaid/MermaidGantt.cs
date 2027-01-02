// Mermaid gantt charts: sections, date formats, start / end / duration / "after id" tasks, milestones and status
// colours (done, active, crit), with a day/month axis.

using System.Globalization;
using Filee.Core.Conversion;

namespace Filee.Engines.Vector.Mermaid;

internal static class MermaidGantt
{
    internal sealed class Task
    {
        public required string Name { get; init; }
        public required string Section { get; init; }
        public required string Id { get; init; }
        public required DateTime Start { get; set; }
        public required DateTime End { get; set; }
        public bool Done { get; init; }
        public bool Active { get; init; }
        public bool Crit { get; init; }
        public bool Milestone { get; init; }
        public double Y;
    }

    internal sealed class Diagram
    {
        internal required IReadOnlyList<Task> Tasks { get; init; }
        internal required IReadOnlyList<string> Sections { get; init; }
        public required string? Title { get; init; }
        public double Left { get; init; }
        public double Width { get; set; }
        public double Height { get; set; }

        public void Draw(MermaidCanvas canvas)
        {
            if (Tasks.Count == 0)
                throw new ConversionRefusedException("error.mermaid_empty");
            var min = Tasks.Min(t => t.Start);
            var max = Tasks.Max(t => t.End);
            var span = Math.Max(1, (max - min).TotalDays);
            var axisY = MermaidCanvas.Margin + (Title is null ? 24 : 58);
            var left = Left;
            var right = Width - MermaidCanvas.Margin;
            var plotW = Math.Max(80, right - left);
            var dayToX = (double day) => left + day / span * plotW;

            // Month ticks, plus the start date when the range doesn't cross a month boundary.
            var ticks = new List<DateTime>();
            for (var d = new DateTime(min.Year, min.Month, 1); d <= max; d = d.AddMonths(1))
                if (d >= min)
                    ticks.Add(d);
            if (ticks.Count == 0 || (ticks[0] - min).TotalDays > 7)
                ticks.Insert(0, min);
            foreach (var d in ticks)
            {
                var x = dayToX((d - min).TotalDays);
                canvas.Line(x, axisY, x, Height - MermaidCanvas.Margin, "#e0e0e0", 1);
                canvas.Text(x, axisY - 6, d.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                    MermaidText.SmallSize - 1, color: MermaidPalette.Muted);
            }
            canvas.Line(left, axisY, left, Height - MermaidCanvas.Margin, "#999999", 1);

            string? lastSection = null;
            foreach (var task in Tasks)
            {
                if (task.Section != lastSection)
                {
                    lastSection = task.Section;
                    canvas.Text(MermaidCanvas.Margin, task.Y, task.Section, MermaidText.SmallSize,
                        bold: true, align: "start");
                }
                canvas.Text(left - 10, task.Y, task.Name, MermaidText.SmallSize, align: "end");
                var x1 = dayToX((task.Start - min).TotalDays);
                var x2 = dayToX((task.End - min).TotalDays);
                var colour = task.Crit ? (task.Active || task.Done ? MermaidPalette.CritActiveFill : MermaidPalette.CritFill)
                    : task.Done ? MermaidPalette.DoneFill
                    : task.Active ? MermaidPalette.ActiveFill
                    : MermaidPalette.PrimaryFill;
                var stroke = task.Crit ? "#cc3333" : MermaidPalette.PrimaryStroke;
                if (task.Milestone)
                {
                    canvas.Polygon([(x1, task.Y - 7), (x1 + 7, task.Y), (x1, task.Y + 7), (x1 - 7, task.Y)],
                        colour, stroke);
                }
                else
                {
                    var w = Math.Max(6, x2 - x1);
                    canvas.Rect(x1, task.Y - 8, w, 16, colour, stroke, radius: 3);
                    if (w >= MermaidText.Width(task.Name, MermaidText.SmallSize - 1) + 12)
                        canvas.Text(x1 + w / 2, task.Y - 8, task.Name, MermaidText.SmallSize - 1, align: "middle");
                }
            }
        }
    }

    public static Diagram Build(MermaidSource source, CancellationToken ct)
    {
        var format = "yyyy-MM-dd";
        var tasks = new List<Task>();
        var byId = new Dictionary<string, Task>(StringComparer.Ordinal);
        var sections = new List<string>();
        var section = "";

        foreach (var raw in source.Lines)
        {
            ct.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.StartsWith("dateFormat ", StringComparison.OrdinalIgnoreCase))
            {
                format = line["dateFormat ".Length..].Trim().Trim('"');
                continue;
            }
            if (line.StartsWith("section ", StringComparison.OrdinalIgnoreCase))
            {
                section = line["section ".Length..].Trim();
                if (!sections.Contains(section, StringComparer.Ordinal))
                    sections.Add(section);
                continue;
            }
            if (line.StartsWith("excludes ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("todayMarker", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("inclusiveEndDates", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("topAxis", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("axisFormat ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("click ", StringComparison.OrdinalIgnoreCase))
                continue;
            var colon = line.IndexOf(':');
            if (colon <= 0)
                continue;
            var name = line[..colon].Trim();
            var fields = line[(colon + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var done = fields.Any(f => f.Equals("done", StringComparison.OrdinalIgnoreCase));
            var active = fields.Any(f => f.Equals("active", StringComparison.OrdinalIgnoreCase));
            var crit = fields.Any(f => f.Equals("crit", StringComparison.OrdinalIgnoreCase));
            var milestone = fields.Any(f => f.Equals("milestone", StringComparison.OrdinalIgnoreCase));
            var id = "";
            string? start = null, duration = null;
            var dates = new List<string>();
            foreach (var field in fields)
            {
                if (field is "done" or "active" or "crit" or "milestone")
                    continue;
                if (field.StartsWith("after ", StringComparison.OrdinalIgnoreCase))
                    start = field;
                else if (IsDuration(field))
                    duration = field;
                else if (IsDate(field, format))
                    dates.Add(field);
                else
                    id = field;
            }
            if (start is null && dates.Count == 0)
                continue;
            var (startDate, endDate) = Resolve(start, dates, duration, byId, format);
            var task = new Task
            {
                Name = name,
                Section = section,
                Id = id,
                Start = startDate,
                End = endDate,
                Done = done,
                Active = active,
                Crit = crit,
                Milestone = milestone,
            };
            tasks.Add(task);
            if (id.Length > 0)
                byId[id] = task;
        }

        if (tasks.Count == 0)
            throw new ConversionRefusedException("error.mermaid_empty");

        var y = MermaidCanvas.Margin + (source.Title is null ? 58 : 92);
        string? last = null;
        foreach (var task in tasks)
        {
            if (task.Section != last)
            {
                y += last is null ? 0 : 16;
                last = task.Section;
            }
            task.Y = y;
            y += 26;
        }
        var maxLabel = tasks.Max(t => MermaidText.Width(t.Name, MermaidText.SmallSize));
        var left = Math.Max(220, 150 + maxLabel + 24);
        return new Diagram
        {
            Tasks = tasks,
            Sections = sections,
            Title = source.Title,
            Left = left,
            Width = Math.Max(640, left + 280 + MermaidCanvas.Margin),
            Height = y + MermaidCanvas.Margin + 12,
        };
    }

    private static (DateTime Start, DateTime End) Resolve(string? start, IReadOnlyList<string> dates,
        string? duration, Dictionary<string, Task> byId, string format)
    {
        var startDate = start is not null && start.StartsWith("after ", StringComparison.OrdinalIgnoreCase)
            && byId.TryGetValue(start[6..].Trim(), out var prev)
            ? prev.End
            : dates.Count > 0 ? ParseDate(dates[0], format)
            : DateTime.Today;
        var endDate = duration is not null ? startDate.Add(Duration(duration))
            : dates.Count > 1 ? ParseDate(dates[1], format)
            : startDate.AddDays(1);
        if (endDate < startDate)
            endDate = startDate;
        return (startDate, endDate);
    }

    private static DateTime ParseDate(string text, string format)
    {
        var clean = text.Trim().Trim('"');
        foreach (var f in NormalizeFormats(format))
            if (DateTime.TryParseExact(clean, f, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return date;
        throw new ConversionRefusedException("error.mermaid_invalid", clean);
    }

    private static IEnumerable<string> NormalizeFormats(string format) =>
    [
        format,
        format.Replace("YYYY", "yyyy", StringComparison.Ordinal).Replace("DD", "dd", StringComparison.Ordinal),
        "yyyy-MM-dd", "yyyy/MM/dd", "MM/dd/yyyy", "yyyy-MM-dd HH:mm",
    ];

    private static bool IsDate(string text, string format) =>
        NormalizeFormats(format).Any(f => DateTime.TryParseExact(text.Trim('"'), f,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _));

    private static bool IsDuration(string text) => System.Text.RegularExpressions.Regex.IsMatch(text,
        @"^\d+\s*(?:d|h|w|m|s)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static TimeSpan Duration(string text)
    {
        var number = int.Parse(new string(text.TakeWhile(char.IsDigit).ToArray()), CultureInfo.InvariantCulture);
        var unit = new string(text.SkipWhile(char.IsDigit).ToArray()).Trim().ToLowerInvariant();
        return unit switch
        {
            "s" => TimeSpan.FromSeconds(number),
            "m" => TimeSpan.FromMinutes(number),
            "h" => TimeSpan.FromHours(number),
            "w" => TimeSpan.FromDays(number * 7),
            _ => TimeSpan.FromDays(number),
        };
    }
}
