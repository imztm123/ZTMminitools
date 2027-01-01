#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Short-lived, local authorization. Neither player IDs nor row fingerprints are logged.
// A slot number, a pinned save or the fact that a duty was completed cannot create this receipt.
internal sealed class CreatedSaveProof
{
    private static readonly ConditionalWeakTable<FarmingSession,CreatedSaveProof> Claims=new();
    // Only the exact in-memory checkpoint of a live creation can carry cleanup rights.
    // Re-reading an older file or copying its slot number never grants those rights.
    private sealed record PauseTicket(CreatedSaveProof Proof,SaveSlotSnapshot Slot);
    private static readonly ConditionalWeakTable<object,PauseTicket> Paused=new();
    private readonly uint _dungeon, _job;
    private readonly ulong _actor;
    private readonly int _slot;
    private readonly SaveSlotSnapshot _other;
    private int _entry;
    private bool _entered;
    private string? _identity;
    internal bool Consumed { get;private set; }
    internal bool Directed { get; private set; }
    private bool _summitVerified;

    internal bool PermitSummit(FarmingSession session,bool confirmed)
    {
        if (!Directed || !confirmed || Consumed || !_entered || _entry!=session.Plan.TerminalEntryFloor ||
            !(session.Plan.TargetBand?.Last==session.Plan.MaxFloor ||
              session.Plan is { FreshSeries:true,AnotherClimb:true } && session.Plan.ValidSeries()) || Get(session)!=this) return false;
        return _summitVerified=true;
    }

    // API 15 represents a freshly empty slot with a validated localized label
    // and no row fingerprint. Keep the exact observed sibling; never synthesize one.
    internal static CreatedSaveProof? ForTarget(uint dungeon,int slot,int floor,ulong actor,uint job,
        IReadOnlyList<SaveSlotSnapshot>? rows,bool sent,bool strict)
    {
        if (!SpeedLevelingPolicy.IsValidEntry(dungeon,floor) || rows==null ||
            !MemberSaveCheck.ValidRows(rows)) return null;
        var receipt=AfterSelection(dungeon,slot,floor,actor,job,rows,sent);
        if(receipt==null && !strict && sent && actor!=0 && job!=0 && slot is 0 or 1 &&
            SpeedLevelingPolicy.IsValidEntry(dungeon,floor) && rows is { Count:2 } &&
            rows[0].Index==0 && rows[1].Index==1 && rows[slot] is { Empty:true, Enterable:true, StartFloor:0 } &&
            !string.IsNullOrWhiteSpace(rows[slot].Progress) && !string.IsNullOrWhiteSpace(rows[1-slot].Progress) &&
            (rows[1-slot].Empty ? rows[1-slot].StartFloor==0 : !string.IsNullOrEmpty(rows[1-slot].RowFingerprint)))
            receipt=new(dungeon,slot,floor,actor,job,rows[1-slot]);
        if(receipt!=null) receipt.Directed=true;
        return receipt;
    }

    private CreatedSaveProof(uint dungeon,int slot,int floor,ulong actor,uint job,SaveSlotSnapshot sibling)
        => (_dungeon,_slot,_entry,_actor,_job,_other)=(dungeon,slot,floor,actor,job,sibling);

    internal static (ulong Actor,uint Job) Current()
    {
        try { return (Service.PlayerState.ContentId, Service.LocalPlayer?.ClassJob.RowId ?? 0); }
        catch {return default;}
    }
    internal static CreatedSaveProof? AfterSelection(uint dungeon,int slot,int floor,ulong actor,uint job,
        IReadOnlyList<SaveSlotSnapshot>? rows,bool sent)
    {
        if(!sent || actor==0 || job==0 || dungeon is <1 or >4 || floor<1 || floor%10!=1 ||
            floor>(dungeon==1?191:91) || slot is <0 or >1 || rows?.Count!=2 ||
            rows[slot] is not {Empty:true,Enterable:true,StartFloor:0,RowFingerprint.Length:>0} ||
            rows[slot].Index!=slot || rows[1-slot].Index!=1-slot ||
            string.IsNullOrEmpty(rows[1-slot].RowFingerprint))return null;
        return new CreatedSaveProof(dungeon,slot,floor,actor,job,rows[1-slot]);
    }

    // Only the new-save menu can change a provisional starting floor.
    // This cannot move an existing receipt to a different slot or owner.
    internal bool SelectNewFloor(int floor,int allowed)
    {
        if (_entered || Consumed || _identity!=null || !SpeedLevelingPolicy.IsValidEntry(_dungeon,floor)
            || (HoardBand.Bit(floor)&allowed)==0) return false;
        _entry=floor;
        return true;
    }

    internal bool ConfirmDuty(uint dungeon,int floor,(ulong Actor,uint Job) who,bool entryAcknowledged)
    {
        if(!entryAcknowledged || Consumed || who!=(_actor,_job) || dungeon!=_dungeon || floor!=_entry)
            return false;
        _entered=true;
        return true;
    }

    internal static void Remember(FarmingSession session,CreatedSaveProof receipt)
    {
        Claims.Remove(session);
        if (session.OwnedSlot==receipt._slot && session.Plan.DungeonId==receipt._dungeon &&
            session.Plan.SaveUse==SaveUse.Create && !session.Plan.EmergencyTakeover && receipt._entered && !receipt.Consumed)
            Claims.Add(session,receipt);
    }
    internal static CreatedSaveProof? Get(FarmingSession session) =>
        Claims.TryGetValue(session,out var proof) && !proof.Consumed && session.OwnedSlot==proof._slot ? proof : null;

    // Consumed receipts cannot authorize another selection. The exact flow that
    // verified the empty slot must still be allowed to finish closing its windows.
    internal static bool CanPollCleanup(FarmingSession session, GenericDeleteSaveFlow? flow)
    {
        if (!Claims.TryGetValue(session, out var claim) || session.OwnedSlot != claim._slot ||
            session.Plan.DungeonId != claim._dungeon || !claim._entered) return false;
        if (flow == null) return !claim.Consumed;
        return ReferenceEquals(flow.Proof, claim) && flow.VerifiedEmpty == claim.Consumed;
    }

    internal static void Pause(FarmingSession session,object checkpoint)
    {
        if (Get(session) is { _entered:true } proof && session.Source.Pinned is { } pinned &&
            pinned.Index==proof._slot && pinned.StartFloor==proof._entry+10 && pinned.Enterable &&
            !pinned.Empty && !string.IsNullOrEmpty(pinned.RowFingerprint))
        {
            Paused.Add(checkpoint,new(proof,pinned));
        }
    }

    internal static bool Restore(FarmingSession session,object checkpoint)
    {
        if (!Paused.TryGetValue(checkpoint,out var ticket) || ticket.Slot!=session.Source.Pinned) return false;
        var original=ticket.Proof;
        if (original.Consumed ||
            session.ResumeCharacter!=original._actor || !session.Source.RequireCheckpointMatch ||
            session.Source.Pinned is not { } row || row.Index!=original._slot ||
            row.StartFloor!=original._entry+10 || session.Plan.SaveUse!=SaveUse.Create ||
            session.Plan.DungeonId!=original._dungeon) return false;
        var copy=(CreatedSaveProof)original.MemberwiseClone();
        Remember(session,copy);
        return Get(session)==copy;
    }
    internal bool Matches(uint dungeon,int slot,IReadOnlyList<SaveSlotSnapshot> rows,(ulong Actor,uint Job) who)
    {
        if(Consumed || !_entered || dungeon!=_dungeon || slot!=_slot || who!=(_actor,_job) ||
            rows.Count!=2 || rows[slot].Index!=slot || rows[1-slot].Index!=1-slot) return false;
        var other=rows[1-slot];
        return other.Empty==_other.Empty && other.StartFloor==_other.StartFloor &&
            other.Identity==_other.Identity && other.RowFingerprint==_other.RowFingerprint;
    }
    internal bool Continue(int next,IReadOnlyList<SaveSlotSnapshot> rows,(ulong Actor,uint Job) who,bool sent)
    {
        if(!Matches(_dungeon,_slot,rows,who) || next!=_entry+10 || rows[_slot].StartFloor!=next ||
            !CanSelect(_dungeon,_slot,rows,who))return false;
        if (!sent) return true;
        _identity=rows[_slot].Identity;
        _entry=next;
        _entered=false;
        return true;
    }
    internal bool CanSelect(uint dungeon,int slot,IReadOnlyList<SaveSlotSnapshot> rows) =>
        CanSelect(dungeon,slot,rows,Current());
    internal bool CanSelect(uint dungeon,int slot,IReadOnlyList<SaveSlotSnapshot> rows,(ulong Actor,uint Job) who)
    {
        if(!Matches(dungeon,slot,rows,who))return false;
        var row=rows[slot];
        bool terminal=Directed && _summitVerified && row.CompletedSelectable && row.StartFloor==_entry+9;
        return !row.Empty && (row.Enterable || terminal) && row.StartFloor>=_entry && row.StartFloor<=_entry+10 &&
            (_identity==null || _identity==row.Identity) && !string.IsNullOrWhiteSpace(row.RowFingerprint);
    }
    internal void Consume()=>Consumed=true;
}

// A missing row must neither trigger an immediate destructive fallback nor keep a task alive forever.
internal sealed class SaveReadWait
{
    private long? _since;
    internal void Clear()=>_since=null;
    internal static bool HoldList(bool inDuty,bool atList,bool selectionSent,bool queuePending,bool queueMatches)
        => atList && selectionSent && !inDuty && !(queuePending && queueMatches);
    internal bool Expired(long now)
    {
        _since??=now;
        return now-_since>=20000;
    }
}
