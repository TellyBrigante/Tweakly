using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Optimisation_Tool.WindowsHealth
{
    internal sealed record BlueScreen(DateTime When, uint Code);
    internal sealed record BootDuration(DateTime When, double Seconds);

    /// <summary>Lectures ciblées des journaux Windows, du plus récent au plus ancien.</summary>
    internal static class EventQueries
    {
        private const long ThirtyDays = 30L * 24 * 60 * 60 * 1000;
        private static readonly string Recent = $"TimeCreated[timediff(@SystemTime) <= {ThirtyDays}]";

        public static List<BlueScreen> BlueScreens() => Query("System",
                $"*[System[Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001 and {Recent}]]", 50)
            .Select(item => new BlueScreen(item.When, BugCheckCode(item.Data.Values.FirstOrDefault() ?? "")))
            .ToList();

        /// <summary>
        /// Coupures sans écran bleu ni appui long sur le bouton : courant, alimentation ou blocage complet.
        /// </summary>
        public static List<DateTime> PowerLosses() => Query("System",
                $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41 and {Recent}]]", 50)
            .Where(item => IsZero(item.Data, "BugcheckCode") && IsZero(item.Data, "PowerButtonTimestamp")
                && !item.Data.GetValueOrDefault("LongPowerButtonPressDetected", "false")
                    .Equals("true", StringComparison.OrdinalIgnoreCase))
            .Select(item => item.When)
            .ToList();

        public static List<BootDuration> Boots() => Query("Microsoft-Windows-Diagnostics-Performance/Operational",
                "*[System[EventID=100]]", 5)
            .Where(item => item.Data.ContainsKey("BootTime"))
            .Select(item => new BootDuration(item.When,
                double.Parse(item.Data["BootTime"], CultureInfo.InvariantCulture) / 1000))
            .ToList();

        internal static uint BugCheckCode(string text)
        {
            Match match = Regex.Match(text, "0x([0-9a-f]{1,8})", RegexOptions.IgnoreCase);
            return match.Success ? uint.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : 0;
        }

        private static bool IsZero(Dictionary<string, string> data, string name)
            => data.GetValueOrDefault(name, "0") is "0" or "0x0" or "";

        private static List<(DateTime When, Dictionary<string, string> Data)> Query(string log, string query, int maximum)
        {
            var result = new List<(DateTime, Dictionary<string, string>)>();
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true });
            while (result.Count < maximum && reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";
                    var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (XElement item in XElement.Parse(record.ToXml()).Descendants(ns + "Data"))
                        data.TryAdd((string?)item.Attribute("Name") ?? $"#{data.Count}", item.Value);
                    result.Add((record.TimeCreated ?? DateTime.MinValue, data));
                }
            }
            return result;
        }
    }
}
