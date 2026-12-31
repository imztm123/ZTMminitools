#nullable enable
using System;
using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal enum ActivityKind { Unknown, Warning, Expulsion, Party, Away, Disconnect, DutyLimit, Unverified }
internal readonly record struct ActivitySignal(ActivityKind Kind, uint Id, int Elapsed = 0, int Limit = 0)
{
    internal int? Remaining => Kind == ActivityKind.Warning && Limit > Elapsed ? Limit - Elapsed : null;
}

// Mandatory local table validation. A native ID by itself is not evidence. On API 13
// the ShowLogMessage overloads can be missed, so retain the original system-chat path.
internal sealed class DutyActivityMessages
{
    private readonly string _warning, _self, _party;
    private readonly bool _alternate, _parameters;
    private static readonly Regex Number = new("[0-9０-９]+", RegexOptions.CultureInvariant);
    internal bool WarningAvailable => _warning.Length != 0 && _parameters;
    internal bool ExitAvailable => _self.Length != 0;

    internal DutyActivityMessages(string warning, string self, string party, string alternate, bool parameters)
    {
        _warning = warning.Trim();
        _party = party.Trim();
        _parameters = parameters;
        // 915 and 914 have different subjects. Require the paired messages and
        // the two-argument warning from this build, even on translated clients.
        _self = parameters && _warning.Length > 0 && !string.IsNullOrWhiteSpace(self) &&
            _party.Length > 0 && self.Trim() != _party && self.Trim() != _warning ? self.Trim() : "";
        _alternate = ExitAvailable && alternate.Trim() == _self;
    }

    internal static DutyActivityMessages Load()
    {
        try
        {
            var sheet = Service.DataManager.GetExcelSheet<LogMessage>();
            string SystemText(uint id)
            {
                try
                {
                    var row = sheet.GetRowOrDefault(id);
                    return row is { } value && value.LogKind.RowId == 57 ? value.Text.ToString() : "";
                }
                catch (ArgumentOutOfRangeException) { return ""; } // optional row 11665 on older builds
            }
            var warning = sheet.GetRowOrDefault(916);
            bool first=false, second=false;
            if (warning is { } w)
            {
                foreach (var part in w.Text)
                {
                    // Num(LocalNumber(1)), Num(LocalNumber(2)); grammar macros
                    // between them do not affect the order of displayed numbers.
                    if ((int)part.MacroCode != 0x20 || part.Body.Length != 2 || part.Body.Span[0] != 0xE8) continue;
                    first |= part.Body.Span[1] == 2;
                    second |= first && part.Body.Span[1] == 3;
                }
            }
            return new(SystemText(916),SystemText(914),SystemText(915),SystemText(11665),first && second);
        }
        catch { return new("","","","",false); }
    }

    internal ActivitySignal Native(in NativeDeepDungeonLogMessage m)
    {
        var id=m.Id;
        if (id == 916 && WarningAvailable && !m.HasString && m.ParameterCount == 2 &&
            m.Value1 > 0 && m.Value1 < m.Value2 && m.Value2 <= 1440)
            return new(ActivityKind.Warning,id,(int)m.Value1,(int)m.Value2);
        if (ExitAvailable && (id == 914 || id == 11665 && _alternate) && !m.HasString && m.ParameterCount == 0)
            return new(ActivityKind.Expulsion,id);
        return new(id switch {
            915 => ActivityKind.Party, 97 => ActivityKind.Away, 1479 => ActivityKind.Disconnect,
            1533 or 2609 => ActivityKind.DutyLimit, 916 or 914 or 11665 => ActivityKind.Unverified,
            _ => ActivityKind.Unknown
        }, id);
    }

    internal ActivitySignal Chat(bool system, bool emptySender, string text)
    {
        if (!system || !emptySender || text.Length is 0 or >512) return default;
        text=text.Trim();
        if (_party.Length > 0 && text == _party) return new(ActivityKind.Party,915);
        // 914 and 11665 have identical rendered text. Never invent a row ID.
        if (ExitAvailable && text == _self) return new(ActivityKind.Expulsion,0);
        if (!WarningAvailable) return default;
        var numbers=Number.Matches(text);
        if (numbers.Count!=2 || !Parse(numbers[0].Value,out var elapsed) || !Parse(numbers[1].Value,out var limit)
            || elapsed < 1 || limit <= elapsed || limit > 1440) return default;
        bool english = _warning.Contains("elapsed since your last activity",StringComparison.Ordinal) &&
                       _warning.Contains("expelled from the duty",StringComparison.Ordinal);
        if (english)
        {
            string expected = $"{elapsed} minute{(elapsed==1?" has":"s have")} elapsed since your last activity. " +
                $"If you are inactive for {limit} minute{(limit==1?"":"s")}, you will be expelled from the duty.";
            if (text != expected) return default;
        }
        else if (Number.Replace(text,"") != _warning) return default;
        return new(ActivityKind.Warning,916,elapsed,limit);

        static bool Parse(string value,out int minutes)
        {
            minutes=0;
            if (value.Length>4) return false;
            foreach(char digit in value) minutes=minutes*10+digit-(digit>='０'?'０':'0');
            return true;
        }
    }
}
