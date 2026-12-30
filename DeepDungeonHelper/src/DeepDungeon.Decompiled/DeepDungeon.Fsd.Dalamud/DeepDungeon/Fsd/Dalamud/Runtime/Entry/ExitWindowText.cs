#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Never infer consent from the timing of a prompt or a fragment such as "exit".
// Keep title and button as a pair from the same client language.
internal sealed class ExitWindowText
{
    private readonly HashSet<string> _duty = new(StringComparer.Ordinal);
    private readonly HashSet<(string Title, string Button)> _results = new();
    private readonly HashSet<string> _rest = new(StringComparer.Ordinal);

    internal static string Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var result = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsWhiteSpace(c) || c is '\uFEFF' or '\u200B' or '\u00AD' or '\u2060') continue;
            result.Append(c switch { '？' => '?', '！' => '!', '’' => '\'', _ => c });
        }
        return result.ToString();
    }

    internal void Add(string? duty, string? title, string? button)
    {
        var question = Clean(duty);
        if (question.Length > 0) _duty.Add(question);
        var pair = (Clean(title), Clean(button));
        if (pair.Item1.Length > 0 && pair.Item2.Length > 0) _results.Add(pair);
    }

    internal void AddRest(string? text)
    {
        var value = Clean(text);
        if (value.Length > 0) _rest.Add(value);
    }

    internal ExitUiKind Prompt(string? text)
    {
        string value = Clean(text);
        bool duty = _duty.Contains(value), rest = _rest.Contains(value);
        return duty == rest ? ExitUiKind.Unknown :
            duty ? ExitUiKind.DutyConfirmation : ExitUiKind.RestConfirmation;
    }

    internal bool Result(string? title, string? button) => _results.Contains((Clean(title), Clean(button)));
    internal bool UniqueResult(string title, string label, int titles, int buttons) =>
        titles == 1 && buttons == 1 && Result(title, label);

    internal bool HasTitle(string title)
    {
        foreach (var item in _results) if (item.Title == title) return true;
        return false;
    }
    internal bool HasButton(string button)
    {
        foreach (var item in _results) if (item.Button == button) return true;
        return false;
    }
}
