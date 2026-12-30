#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using DeepDungeon.Fsd.Dalamud.GameState;
using Lumina.Text.Expressions;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Addon 10412 is not plain text. SelectYesno renders the floor term and
// both DeepDungeonEquipment names before it displays the warning.
internal sealed class TwResetText
{
    private readonly HashSet<string> _prompts=new(StringComparer.Ordinal);
    private readonly string _label;
    private TwResetText(string label) => _label=Clean(label);

    internal bool MatchesPrompt(string prompt) => _prompts.Contains(Clean(prompt));
    internal bool MatchesLabel(string label) => _label.Length!=0 && _label==Clean(label);
    private static string Clean(string text)
    {
        var result=new StringBuilder(text.Length);
        foreach (char ch in text)
            if (!char.IsWhiteSpace(ch) && ch is not ('\u200B' or '\uFEFF'))
                result.Append(ch switch { '・' or '‧' or '•' => '·', '（'=>'(', '）'=>')', _=>ch });
        return result.ToString();
    }

    private static bool Parameter(ReadOnlySeExpressionSpan expression,ExpressionType type,uint index) =>
        expression.TryGetParameterExpression(out var kind,out var number) &&
        kind==(byte)type && number.TryGetUInt(out var value) && value==index;

    internal static TwResetText? Parse(ReadOnlySpan<byte> template,string label,string arm,string armor)
    {
        if(template.Length is 0 or > 2048 || label.Length>128) return null;
        var result=new TwResetText(label);
        var text=new StringBuilder();
        var alternatives=new List<string>(3);
        int insert=-1,strings=0;
        foreach (var part in new ReadOnlySeStringSpan(template))
        {
            if(part.Type==ReadOnlySePayloadType.Text)
            {
                if(!System.Text.Unicode.Utf8.IsValid(part.Body))return null;
                text.Append(Encoding.UTF8.GetString(part.Body));
                continue;
            }
            if(part.Type!=ReadOnlySePayloadType.Macro) return null;
            switch(part.MacroCode)
            {
                case MacroCode.NewLine:
                case MacroCode.Color:
                case MacroCode.EdgeColor:
                case MacroCode.ColorType:
                case MacroCode.EdgeColorType:
                case MacroCode.Italic:
                case MacroCode.Bold:
                    break;
                case MacroCode.String:
                    if(++strings>2 || !part.TryGetExpression(out var expr) ||
                        !Parameter(expr,ExpressionType.LocalString,(uint)strings))return null;
                    var equipment=strings==1 ? arm : armor;
                    if(string.IsNullOrWhiteSpace(equipment) || equipment.Length>100 || arm==armor) return null;
                    text.Append(equipment);
                    break;
                case MacroCode.Switch:
                    if(insert>=0 || part.ExpressionCount is <2 or >5) return null;
                    insert=text.Length;
                    int index=0;
                    foreach(var arg in part)
                    {
                        if(index++==0)
                        {
                            if(!Parameter(arg,ExpressionType.LocalNumber,3))return null;
                        }
                        else
                        {
                            if(!arg.TryGetString(out var term) || !TwRowReader.Plain(term.Data,out var word) ||
                                word.Length is 0 or >32) return null;
                            alternatives.Add(word);
                        }
                    }
                    if(index!=part.ExpressionCount) return null;
                    break;
                default: return null;
            }
        }
        if (strings==1 || insert>=0 && strings!=2 || text.Length is 0 or >512) return null;
        string body=text.ToString();
        if(insert<0)result._prompts.Add(Clean(body));
        else foreach(var word in alternatives)result._prompts.Add(Clean(body.Insert(insert,word)));
        result._prompts.Remove("");
        return result._prompts.Count>0 ? result : null;
    }

    internal static TwResetText? Load(uint dungeon)
    {
        var data=Service.DataManager;
        var rows=data.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
        var body=rows.GetRowOrDefault(10412);
        if (!body.HasValue) return null;
        string label=rows.GetRowOrDefault(10413)?.Text.ExtractText()??"";
        // The adjacent prompt is for converting a fixed party, not deleting a save.
        var conversion=rows.GetRowOrDefault(10410);
        if(conversion.HasValue && body.Value.Text.Data.Span.SequenceEqual(conversion.Value.Text.Data.Span))return null;
        string other=rows.GetRowOrDefault(10411)?.Text.ExtractText()??"";
        if(Clean(label)==Clean(other))label="";
        var area=data.GetExcelSheet<Lumina.Excel.Sheets.DeepDungeon>().GetRowOrDefault(dungeon);
        if(!area.HasValue)return null;
        string arm=area.Value.AetherpoolArm.ValueNullable?.Name.ExtractText()??"";
        string armor=area.Value.AetherpoolArmor.ValueNullable?.Name.ExtractText()??"";
        return Parse(body.Value.Text.Data.Span,label,arm,armor);
    }
}

// Addresses here are identity tokens only. Every frame resolves the live
// controls again, after the flow has revalidated the two save rows.
internal readonly record struct TwConsentIdentity(nint Window,ushort Id,ushort Parent,
    nint Yes,nint Check,string Body,string Label);
internal enum TwConsentAction { Wait, Check, Notify, Submit, Stop }

internal sealed class TwConsentGate
{
    private TwConsentIdentity? _bound;
    private long _since,_changedAt,_retryAfter;
    internal int Lookups { get; private set; }
    internal string StopReason { get; private set; } = "consent-changed";

    // Only called when no native event was sent. Keep the original six-second deadline.
    internal void DeferLookup(long now)
    {
        if (_finished || !_notified || Lookups >= 3) return;
        _notified = false;
        _retryAfter = now + 400;
    }
    private bool _requested,_notified,_checked,_finished;
    internal bool Bound => _bound.HasValue;

    internal TwConsentAction Next(in TwConsentIdentity view,bool bodyMatches,bool labelMatches,
        bool checkEnabled,bool isChecked,bool yesEnabled,long now)
    {
        if(_finished || !bodyMatches || view.Window==0 || view.Id==0 || view.Yes==0 ||
            view.Check!=0 && !labelMatches || _bound.HasValue && _bound.Value!=view)
            return Stop();
        if(!_bound.HasValue)
        {
            _bound=view;
            _since=now;
            _checked=isChecked;
            return TwConsentAction.Wait;
        }
        if(now<_since || _checked && !isChecked)return Stop();
        if(now-_since>=6000)
        {
            StopReason = isChecked && !yesEnabled ? "consent-yes-disabled" : "consent-expired";
            return Stop();
        }
        if(now-_since<150)return TwConsentAction.Wait;
        if(view.Check!=0)
        {
            if(!isChecked)
            {
                if(_requested || !checkEnabled)return TwConsentAction.Wait;
                _requested=true;
                _changedAt=now;
                return TwConsentAction.Check;
            }
            _checked=true;
            // Some clients update the button on the next frame, others only
            // when notified of the bound checkbox's own ButtonClick event.
            if(!yesEnabled && checkEnabled && _requested && !_notified && now-_changedAt>=300 && now>=_retryAfter)
            {
                _notified=true;
                Lookups++;
                return TwConsentAction.Notify;
            }
        }
        if(!yesEnabled)return TwConsentAction.Wait;
        _finished=true;
        return TwConsentAction.Submit;
    }

    private TwConsentAction Stop()
    {
        _finished=true;
        return TwConsentAction.Stop;
    }
}
