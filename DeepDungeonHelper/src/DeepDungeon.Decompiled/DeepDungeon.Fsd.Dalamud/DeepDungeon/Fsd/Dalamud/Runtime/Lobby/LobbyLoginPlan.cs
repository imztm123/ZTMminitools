#nullable enable
using System;
using System.Globalization;
using System.Text;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Lobby;

// This is a character selector within the client's existing session. There is
// deliberately no launcher, credential, duty, or save-slot operation here.
internal readonly record struct LoginCharacter(ulong Id, ushort World)
{
    internal bool Valid => Id is > 0 and < ulong.MaxValue;
    internal string Format() => World==0 ? Id.ToString(CultureInfo.InvariantCulture)
        : FormattableString.Invariant($"{Id}@{World}");

    internal static bool TryRead(string? value, out LoginCharacter result)
    {
        result=default;
        if (string.IsNullOrWhiteSpace(value) || value.Length>32) return false;
        ReadOnlySpan<char> text=value.AsSpan().Trim();
        int split=text.IndexOf('@');
        ushort world=0;
        if (split>=0 && (!ushort.TryParse(text[(split+1)..],NumberStyles.None,CultureInfo.InvariantCulture,out world)
            || world==0)) return false;
        var id=split<0 ? text : text[..split];
        if (!ulong.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out var cid)
            || cid is 0 or ulong.MaxValue) return false;
        result=new(cid,world);
        return true;
    }
}

internal enum LobbyPrompt { None, Login, Connection, LobbyError, Busy, Queue, Unexpected }
internal enum RejoinPhase { Off, Title, Opening, Switching, Selecting, Confirming, Entering, Queued, Retry, Online, Manual, Stopped }
internal enum RejoinAction { None, Start, World, Select, RefreshRow, Reselect, Confirm, SubmitSelected, Acknowledge }
internal readonly record struct LobbyChoice(ulong Id,ushort World,int Slot,string Name)
{
    internal bool Matches(ulong target) => Id!=0 && target==Id && World!=0 &&
        Slot is >=0 and < 64 && !string.IsNullOrWhiteSpace(Name);
}

internal readonly record struct LobbyView(
    bool Title=false,bool List=false,bool Busy=false,bool Queued=false,
    LobbyPrompt Prompt=LobbyPrompt.None,ushort World=0,ushort Destination=0,int WorldIndex=-1,
    LobbyChoice Choice=default, bool Ambiguous=false, ulong Selected=0);

internal static class LobbyMessages
{
    internal const uint Lost=16000;
    internal static bool LobbyFailure(uint row) => row is 13001 or 13006;
    internal static bool Dropped(int code) => code is 90001 or 90002 or 90006 or 16000 or 13001 or 13006;

    // Titles are obtained from the installed client's own language sheets.
    // Compare the entire message including the position of the character name.
    private static string Plain(string value)
    {
        var b=new StringBuilder(value.Length);
        foreach(char c in value)
            if (!char.IsWhiteSpace(c) && c is not ('\u200b' or '\ufeff')) b.Append(c);
        return b.ToString();
    }

    internal static bool Login(string prompt,string template,string name)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(template) ||
            string.IsNullOrWhiteSpace(prompt) || prompt.Length>1024) return false;
        string value=Plain(prompt), who=Plain(name);
        int at=value.IndexOf(who,StringComparison.Ordinal);
        return at>=0 && value.Remove(at,who.Length)==Plain(template);
    }

    internal static bool Queue(string raw,string template)
    {
        if(string.IsNullOrWhiteSpace(template) || raw.Length>1024) return false;
        // The position is inserted inside the localized sentence.
        var actual=Plain(raw);
        var expected=Plain(template);
        int i=0;
        foreach(char c in actual)
        {
            if(char.IsAsciiDigit(c) || c==',' || c=='，') continue;
            while (i<expected.Length && (char.IsAsciiDigit(expected[i]) || expected[i] is ',' or '，')) ++i;
            if (i>=expected.Length || expected[i++]!=c) return false;
        }
        return i==expected.Length;
    }

    internal static bool Message(string? raw,string? template)
    {
        if (string.IsNullOrWhiteSpace(template) || string.IsNullOrWhiteSpace(raw) || raw.Length>1024) return false;
        var text=Plain(raw);
        var expected=Plain(template);
        if (expected.Length==0 || !text.StartsWith(expected,StringComparison.Ordinal)) return false;
        var tail=text.AsSpan(expected.Length);
        if (tail.IsEmpty) return true;
        // A client may append a numeric transport code in parentheses.
        if (tail.Length>=2 && (tail[0]=='(' && tail[^1]==')' || tail[0]=='（' && tail[^1]=='）'))
            tail=tail[1..^1];
        return tail.Length is >=3 and <=6 && tail.IndexOfAnyExceptInRange('0','9')<0;
    }
}

internal sealed class LobbyLoginPlan
{
    internal RejoinPhase Phase { get; private set; }
    internal string Reason { get; private set; }="off";
    internal LoginCharacter Target { get; private set; }
    internal LobbyChoice Chosen { get; private set; }
    internal ushort Destination { get; private set; }
    internal int Attempts { get; private set; }
    internal bool Running => Phase is RejoinPhase.Title or RejoinPhase.Opening or RejoinPhase.Switching
        or RejoinPhase.Selecting or RejoinPhase.Confirming or RejoinPhase.Entering or RejoinPhase.Queued or RejoinPhase.Retry;
    private long _since, _next, _seenAt, _acknowledged;
    private bool _armed, _justQueued;
    private ulong _previous;
    private LobbyChoice _seen;
    private LobbyPrompt _lastPopup;
    private int _followup, _retries;
    private const int MaxAttempts=4;

    internal void Setup(LoginCharacter target,bool logged,ulong actor,long now)
    {
        Target=target;
        Attempts=_retries=0;
        _armed=target.Valid && !logged;
        _previous=logged?actor:0;
        _lastPopup=LobbyPrompt.None;
        _justQueued=false;
        ClearSelection();
        Set(!target.Valid?RejoinPhase.Off:logged?RejoinPhase.Online:RejoinPhase.Title,"configured",now);
    }

    private void ClearSelection()
    {
        _followup=0;
        _seen=Chosen=default;
        _seenAt=0;
        Destination=0;
    }

    private void Set(RejoinPhase phase,string reason,long now,int wait=0)
    {
        Phase=phase;
        Reason=reason;
        _since=now;
        _next=now+wait;
    }

    internal void Online(ulong id,long now)
    {
        if (id!=0) _previous=id;
        if (!Target.Valid || Phase==RejoinPhase.Online) return;
        _armed=false;
        _justQueued=false;
        _lastPopup=LobbyPrompt.None;
        Attempts=_retries=0;
        ClearSelection();
        Set(RejoinPhase.Online,"online",now);
    }

    internal void Offline(bool lost,long now)
    {
        if (!Target.Valid || Phase!=RejoinPhase.Online) return;
        ClearSelection();
        if (_previous==0 || _previous!=Target.Id)
        {
            Stop("character-changed",now);
            return;
        }
        _armed=lost;
        if (lost) Set(RejoinPhase.Title,"disconnect",now,2000);
        else Set(RejoinPhase.Manual,"logout",now);
    }

    internal void Stop(string reason,long now)
    {
        ClearSelection();
        _armed=false;
        Set(RejoinPhase.Stopped,reason,now);
    }

    private void Retry(long now)
    {
        ClearSelection();
        _justQueued=false;
        if (++_retries>=MaxAttempts || Attempts>=MaxAttempts) { Stop("retry-limit",now); return; }
        Set(RejoinPhase.Retry,"connection-retry",now,Attempts switch {0=>2500,1=>4500,2=>10000,_=>20000});
    }

    internal RejoinAction Tick(in LobbyView v,bool guardReady,long now,bool legacyList=false)
    {
        if (!Target.Valid || Phase is RejoinPhase.Off or RejoinPhase.Stopped or RejoinPhase.Online)
            return RejoinAction.None;

        if (v.Prompt==LobbyPrompt.None) _lastPopup=LobbyPrompt.None;
        if (v.Prompt is LobbyPrompt.Connection or LobbyPrompt.LobbyError or LobbyPrompt.Busy)
        {
            if (_lastPopup==v.Prompt)
            {
                if (now-_acknowledged>15000) Stop("dialog-still-open",now);
                return RejoinAction.None;
            }
            if (Phase==RejoinPhase.Manual)
            {
                // A zero logout code alone never authorizes re-entry.
                if (_previous!=Target.Id || now-_since>30000 || v.Prompt!=LobbyPrompt.Connection)
                    return RejoinAction.None;
                _armed=true;
            }
            if (!_armed) return RejoinAction.None;
            if (v.Prompt==LobbyPrompt.LobbyError && !guardReady)
            {
                Stop("protection-unavailable",now);
                return RejoinAction.None;
            }
            _lastPopup=v.Prompt;
            _acknowledged=now;
            Retry(now);
            return Running ? RejoinAction.Acknowledge : RejoinAction.None;
        }
        if (!_armed) return RejoinAction.None;
        if (v.Prompt==LobbyPrompt.Unexpected || v.Ambiguous)
        {
            Stop(v.Ambiguous?"character-unavailable":"manual-dialog",now);
            return RejoinAction.None;
        }
        if (v.Queued || v.Prompt==LobbyPrompt.Queue)
        {
            if (Phase is RejoinPhase.Confirming or RejoinPhase.Entering or RejoinPhase.Queued)
            {
                if (Phase!=RejoinPhase.Queued) Set(RejoinPhase.Queued,"queue",now);
                _justQueued=true;
            }
            else Stop("existing-queue",now);
            return RejoinAction.None;
        }
        if (Phase==RejoinPhase.Queued)
        {
            // A momentary zero position is not evidence of a failed queue.
            Set(RejoinPhase.Entering,"queue-transition",now,2000);
            return RejoinAction.None;
        }
        if (v.Prompt==LobbyPrompt.Login && Phase!=RejoinPhase.Confirming)
        {
            // Once dispatched, allow the same dialog to finish closing.
            if (Phase!=RejoinPhase.Entering || now-_since>5000) Stop("unexpected-confirm",now);
            return RejoinAction.None;
        }
        if (Phase==RejoinPhase.Title && !v.Title)
        {
            if (v.List) Stop("manual-selection",now);
            return RejoinAction.None;
        }
        if (Phase!=RejoinPhase.Title && now-_since>180000)
        {
            Stop("stage-timeout",now);
            return RejoinAction.None;
        }
        if (v.Busy || now<_next) return RejoinAction.None;
        if (v.Title && Phase is RejoinPhase.Selecting or RejoinPhase.Switching or RejoinPhase.Confirming)
        {
            Stop("returned-to-title",now);
            return RejoinAction.None;
        }
        if (Phase==RejoinPhase.Entering)
        {
            if (_justQueued && v.Title && !v.List) Retry(now);
            return RejoinAction.None;
        }
        if (Phase is RejoinPhase.Title or RejoinPhase.Retry)
        {
            if (v.Title && !v.List)
            {
                ++Attempts;
                Set(RejoinPhase.Opening,"start",now,800);
                return RejoinAction.Start;
            }
            if (Phase!=RejoinPhase.Retry || !v.List) return RejoinAction.None;
            ++Attempts;
            Set(RejoinPhase.Opening,"list-returned",now);
        }
        if (Phase==RejoinPhase.Confirming)
        {
            if (v.Prompt==LobbyPrompt.Login)
            {
                if (Chosen!=v.Choice || v.World!=Chosen.World || (v.Selected!=0 && v.Selected!=Target.Id))
                {
                    Stop("confirmation-mismatch",now);
                    return RejoinAction.None;
                }
                Set(RejoinPhase.Entering,"confirmed",now,700);
                return RejoinAction.Confirm;
            }
            if (!legacyList && v.List && v.Prompt==LobbyPrompt.None && now-_since is >=600 and <=2200 &&
                v.Selected==Target.Id && v.World==Chosen.World && v.Choice==Chosen)
            {
                // Some API 15 menus accept the character before a separate
                // prompt is drawn. Never submit an index or previous highlight alone.
                Set(RejoinPhase.Entering,"selected-id-confirmed",now,700);
                return RejoinAction.SubmitSelected;
            }
            if (v.List && now-_since>12000) Stop("no-confirmation",now);
            else if (legacyList && v.List && v.Prompt==LobbyPrompt.None && _followup<2)
            {
                // API 13 uses the list's select / refresh / select cycle. Once a
                // dialog or queue appears, never emit another list callback.
                if (v.Choice!=Chosen || v.World!=Chosen.World || v.Selected!=0 && v.Selected!=Target.Id)
                {
                    Stop("row-changed",now);
                    return RejoinAction.None;
                }
                _next=now+300;
                return ++_followup==1 ? RejoinAction.RefreshRow : RejoinAction.Reselect;
            }
            return RejoinAction.None;
        }
        if (!v.List || v.Title || v.World==0) return RejoinAction.None;
        if (Phase==RejoinPhase.Switching && v.World!=Destination)
        {
            if(now-_since>15000) Stop("world-timeout",now);
            return RejoinAction.None;
        }
        if (Phase==RejoinPhase.Opening && v.Destination!=0 && v.Destination!=v.World)
        {
            if(v.WorldIndex is <0 or >7)
            {
                if(now-_since>15000) Stop("check-world",now);
                return RejoinAction.None;
            }
            Destination=v.Destination;
            Set(RejoinPhase.Switching,"switch-world",now,800);
            return RejoinAction.World;
        }
        if (Destination!=0 && Destination!=v.World)
        {
            Stop("world-changed",now);
            return RejoinAction.None;
        }
        Destination=v.World;
        if (!v.Choice.Matches(Target.Id) || v.Choice.World!=v.World)
        {
            _seen=default;
            if(now-_since>20000) Stop("target-not-found",now);
            return RejoinAction.None;
        }
        if (_seen!=v.Choice)
        {
            _seen=v.Choice;
            _seenAt=now;
            Set(RejoinPhase.Selecting,"verify-character",now);
            return RejoinAction.None;
        }
        if (now-_seenAt<350) return RejoinAction.None;
        Chosen=v.Choice;
        Set(RejoinPhase.Confirming,"select",now,200);
        return RejoinAction.Select;
    }
}
