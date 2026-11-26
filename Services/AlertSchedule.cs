using System.Globalization;
using FTP_Tool.Models;

namespace FTP_Tool.Services
{
    /// <summary>
    /// Values substituted into alert email templates.
    /// </summary>
    public sealed record AlertTemplateContext(
        int Threshold,
        string Status,
        string Host,
        string Remote,
        string Local,
        DateTime LastActivity,
        DateTime Now);

    /// <summary>
    /// Pure (UI-independent) alert scheduling and template logic, extracted from
    /// <c>MainWindow</c> so it can be unit tested.
    /// </summary>
    public static class AlertSchedule
    {
        private static readonly char[] s_listSeparators = new[] { ',', ';' };

        /// <summary>
        /// Replaces the documented placeholders ({threshold}, {status}, {host},
        /// {remote}, {local}, {lastActivity}, {now}) in <paramref name="template"/>.
        /// </summary>
        public static string RenderTemplate(string template, AlertTemplateContext ctx)
        {
            if (string.IsNullOrEmpty(template)) return string.Empty;
            return template
                .Replace("{threshold}", ctx.Threshold.ToString(CultureInfo.InvariantCulture))
                .Replace("{status}", ctx.Status)
                .Replace("{host}", ctx.Host)
                .Replace("{remote}", ctx.Remote)
                .Replace("{local}", ctx.Local)
                .Replace("{lastActivity}", ctx.LastActivity.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                .Replace("{now}", ctx.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Determines if <paramref name="now"/> is within the allowed alert schedule.
        /// </summary>
        public static bool IsAlertTime(AppSettings? settings, DateTime now)
        {
            if (settings == null) return false;
            if (!settings.AlertsEnabled) return false;

            // AlertAlways (24/7 mode): Ignore ALL schedule settings
            if (settings.AlertAlways) return true;

            // Check weekday - both AllDay and normal schedule respect selected days
            var days = (settings.AlertWeekdays ?? string.Empty)
                .Split(s_listSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim());
            // Settings store English abbreviations (Mon, Tue, ...) so this must be
            // culture-invariant; on tr-TR "ddd" would be "Pzt", "Sal", ... and never match.
            var shortDay = now.ToString("ddd", CultureInfo.InvariantCulture);
            if (!days.Contains(shortDay)) return false;

            // If AllDay is enabled, we honor the selected weekdays but ignore work hours
            if (settings.AllDay)
            {
                // Still respect daily excluded intervals if provided
                return !IsInExcludedIntervals(now.TimeOfDay, settings.ExcludedIntervals);
            }

            // Multi-shift mode: check the configured shifts
            if (!string.IsNullOrWhiteSpace(settings.WorkShifts))
            {
                var shifts = ParseIntervals(settings.WorkShifts);
                var t = now.TimeOfDay;

                var inAnyShift = shifts.Any(si => IsTimeInInterval(t, si.start, si.end));
                if (!inAnyShift) return false;

                return !IsInExcludedIntervals(t, settings.ExcludedIntervals);
            }

            // No WorkShifts configured and not AllDay / AlertAlways: no schedule defined.
            return false;
        }

        /// <summary>Parses a ';'/','-separated list of HH:mm-HH:mm into intervals.</summary>
        public static List<(TimeSpan start, TimeSpan end)> ParseIntervals(string? input)
        {
            var result = new List<(TimeSpan, TimeSpan)>();
            if (string.IsNullOrWhiteSpace(input)) return result;

            var parts = input.Split(s_listSeparators, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts.Select(p => p.Trim()))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                var range = part.Split('-', 2, StringSplitOptions.RemoveEmptyEntries);
                if (range.Length != 2) continue;
                if (TimeSpan.TryParse(range[0].Trim(), out var s) && TimeSpan.TryParse(range[1].Trim(), out var e))
                {
                    result.Add((s, e));
                }
            }
            return result;
        }

        /// <summary>
        /// True if <paramref name="time"/> is inside [start, end]. Supports overnight
        /// intervals (start &gt; end); start == end means the whole day.
        /// </summary>
        public static bool IsTimeInInterval(TimeSpan time, TimeSpan start, TimeSpan end)
        {
            if (start == end) return true;
            if (start < end) return time >= start && time <= end;
            return time >= start || time <= end;
        }

        public static bool IsInExcludedIntervals(TimeSpan time, string? excludedIntervals)
        {
            if (string.IsNullOrWhiteSpace(excludedIntervals)) return false;
            foreach (var (start, end) in ParseIntervals(excludedIntervals))
            {
                if (IsTimeInInterval(time, start, end)) return true;
            }
            return false;
        }
    }
}
