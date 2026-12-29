#nullable enable
using System;
using System.Linq;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class PilgrimsTraverseAvailability
{
    internal enum Availability { Unknown, Absent, Available }
    // Supplied only by FsdInteractionChecks, never by a running plugin.
    internal static Availability? OfflineFixture { get; set; }
    private static Availability? _last;
    private static long _retryAt;
    internal static bool ValidRow(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Any(char.IsLetter) && !name.Contains("dummy", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("placeholder", StringComparison.OrdinalIgnoreCase);
    internal static Availability Evaluate(string? first, string? last, string? item) =>
        ValidRow(first) && ValidRow(last) && ValidRow(item) && !string.Equals(first?.Trim(), last?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? Availability.Available : Availability.Absent;
    public static bool IsAvailable => State == Availability.Available;
    internal static Availability State
    {
        get
        {
            if (OfflineFixture is { } fixture) return fixture;
            if (_last.HasValue && Environment.TickCount64 < _retryAt) return _last.Value;
            Availability result = Availability.Unknown;
            string reason = "waiting for game data";
            try
            {
                var data = Service.DataManager;
                if (data != null)
                {
                    var zones = data.GetExcelSheet<TerritoryType>();
                    var items = data.GetExcelSheet<Item>();
                    if (zones != null && items != null)
                    {
                        result = Evaluate(zones.GetRowOrDefault(1281)?.Name.ToString(),
                                          zones.GetRowOrDefault(1284)?.Name.ToString(),
                                          items.GetRowOrDefault(47098)?.Name.ToString());
                        reason = "TerritoryType 1281/1284 and Item 47098";
                    }
                }
            }
            catch (Exception ex) { reason = ex.GetType().Name; }
            if (result != _last) Service.Log?.Info($"[DDH] 7.35 content gate {result}: {reason}");
            _last = result;
            _retryAt = Environment.TickCount64 + (result == Availability.Unknown ? 2000 : 60000);
            return result;
        }
    }
}
