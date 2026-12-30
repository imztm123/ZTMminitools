#nullable enable
using System;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Describes only the registration shape, never pointers, save text or player identifiers.
internal struct TwCheckScan
{
    internal int Nodes, Events, Clicks, Foreign, Global, Mismatched;
    internal string? Types;
    internal string? Source, Node, Target, Failure;
    internal uint? Parameter;
    internal bool Retryable => Failure is "no-registration" or "no-click" or "loading";
    internal object Details() => new {
        nodes = Nodes, events = Events, types = Types, clicks = Clicks, foreignListeners = Foreign,
        global = Global, mismatched = Mismatched, source = Source, node = Node, target = Target,
        parameter = Parameter, failure = Failure
    };
}

internal static unsafe partial class TwDeleteDialog
{
    private const int NodeLimit = 32;
    private const int ChainLimit = 32;

    // AtkEventManager.RegisterEvent takes a node parameter and a target independently.
    // The node parameter can be null. Never follow an arbitrary event pointer as a node.
    private static string Relation(ReadOnlySpan<nint> nodes, nint value)
    {
        if (value == 0) return "none";
        if (value == nodes[0]) return "owner";
        return nodes.IndexOf(value) > 0 ? "component" : "other";
    }

    private static bool CollectNodes(AtkComponentCheckBox* check, Span<nint> nodes, out int count)
    {
        count = 1;
        nodes[0] = (nint)check->OwnerNode;
        var inner = &check->UldManager;
        if (inner->NodeListCount == 0) return true;
        if (!TwRowReader.CheckList(inner, 96)) return false;
        for (int i = 0; i < inner->NodeListCount; ++i)
        {
            var node = inner->NodeList[i];
            if (node == null || nodes[..count].Contains((nint)node)) continue;
            if (!TwRowReader.Readable(node, (nuint)sizeof(AtkResNode))) return false;
            // Only the checkbox's own root and its explicitly linked collision nodes.
            // Never scan the rest of SelectYesno for a similar looking button.
            if (node->Type == NodeType.Collision)
            {
                var collision = (AtkCollisionNode*)node;
                if (!TwRowReader.Readable(collision, (nuint)sizeof(AtkCollisionNode))) return false;
                if (collision->LinkedComponent != (AtkComponentBase*)check) continue;
            }
            else if (node != inner->RootNode && node != check->AtkResNode) continue;
            if (count == nodes.Length) return false;
            nodes[count++] = (nint)node;
        }
        return true;
    }

    internal static AtkEvent* FindClick(AtkUnitBase* dialog, AtkResNode* owner) =>
        FindClick(dialog, owner, out _);

    internal static AtkEvent* FindClick(AtkUnitBase* dialog, AtkResNode* owner, out TwCheckScan scan)
    {
        scan = default;
        if (!TwRowReader.Readable(dialog, (nuint)sizeof(AtkUnitBase)) ||
            !TwRowReader.Readable(owner, (nuint)sizeof(AtkComponentNode)) ||
            !TwRowReader.ComponentCandidate(owner->Type))
            return Reject(ref scan, "bad-owner");
        var check = (AtkComponentCheckBox*)((AtkComponentNode*)owner)->Component;
        if (!TwRowReader.Readable(check, (nuint)sizeof(AtkComponentCheckBox)) ||
            (AtkResNode*)check->OwnerNode != owner ||
            !Control(dialog, (AtkComponentBase*)check, out bool visible) || !visible)
            return Reject(ref scan, "unowned-control");

        Span<nint> storage = stackalloc nint[NodeLimit];
        if (!CollectNodes(check, storage, out scan.Nodes)) return Reject(ref scan, "loading");
        var nodes = storage[..scan.Nodes];
        Span<nint> chain = stackalloc nint[ChainLimit];
        AtkEvent* match = null;
        Span<byte> types = stackalloc byte[12];
        int typeCount = 0;
        for (int n = 0; n < nodes.Length; n++)
        {
            var source = (AtkResNode*)nodes[n];
            var item = source->AtkEventManager.Event;
            int count = 0;
            while (item != null)
            {
                if (count == ChainLimit || chain[..count].Contains((nint)item) ||
                    !TwRowReader.Readable(item, (nuint)sizeof(AtkEvent)))
                    return Reject(ref scan, "invalid-chain");
                chain[count++] = (nint)item;
                scan.Events++;
                var ev = item;
                item = ev->NextEvent;
                byte type = (byte)ev->State.EventType;
                if (typeCount < types.Length && !types[..typeCount].Contains(type))
                {
                    types[typeCount++] = type;
                    scan.Types = typeCount == 1 ? type.ToString() : scan.Types + "," + type;
                }
                if (ev->State.EventType != AtkEventType.ButtonClick) continue;
                scan.Clicks++;
                if (ev->Listener != (AtkEventListener*)dialog) { scan.Foreign++; continue; }
                if ((ev->State.StateFlags & AtkEventStateFlags.IsGlobalEvent) != 0) { scan.Global++; continue; }
                scan.Source = n == 0 ? "owner" : source->Type == NodeType.Collision ? "collision" : "root";
                scan.Node = Relation(nodes, (nint)ev->Node);
                scan.Target = Relation(nodes, (nint)ev->Target);
                if (scan.Node == "other" || scan.Target == "other" || (scan.Node == "none" && scan.Target == "none"))
                {
                    scan.Mismatched++;
                    return Reject(ref scan, "unverified-endpoint");
                }
                if (ev->Param > int.MaxValue) return Reject(ref scan, "invalid-parameter");
                if (match != null) return Reject(ref scan, "ambiguous-click");
                match = ev;
                scan.Parameter = ev->Param;
            }
        }
        if (match != null) return match;
        return Reject(ref scan, scan.Events == 0 ? "no-registration" : scan.Clicks == 0 ? "no-click" : "no-local-listener");
    }

    private static AtkEvent* Reject(ref TwCheckScan scan, string reason)
    {
        scan.Failure = reason;
        return null;
    }

    // A click registered on a confirmation button must never double as the checkbox
    // notification. Inspect these bindings for conflicts only, never dispatch them.
    internal static bool Conflicts(AtkUnitBase* dialog, AtkComponentButton* button, in AtkEvent click)
    {
        if (button == null) return false;
        if (!TwRowReader.Readable(button, (nuint)sizeof(AtkComponentButton)) ||
            !TwRowReader.Readable(button->OwnerNode, (nuint)sizeof(AtkComponentNode))) return true;
        var node = (AtkResNode*)button->OwnerNode;
        if (click.Node == node || click.Target == (AtkEventTarget*)node) return true;
        var ev = node->AtkEventManager.Event;
        for (int i = 0; ev != null; i++, ev = ev->NextEvent)
        {
            if (i >= ChainLimit || !TwRowReader.Readable(ev, (nuint)sizeof(AtkEvent))) return true;
            if (ev->Listener == (AtkEventListener*)dialog && ev->State.EventType == AtkEventType.ButtonClick &&
                ev->Param == click.Param) return true;
        }
        return false;
    }

    internal static bool CopyClick(AtkUnitBase* dialog, AtkComponentCheckBox* check,
        out AtkEvent click, out TwCheckScan scan)
    {
        click = default;
        scan = default;
        if (!TwRowReader.Readable(check, (nuint)sizeof(AtkComponentCheckBox)) ||
            !TwRowReader.Readable(check->OwnerNode, (nuint)sizeof(AtkComponentNode)) ||
            check->OwnerNode->Component != (AtkComponentBase*)check)
        {
            scan.Failure = "invalid-component";
            return false;
        }
        var match = FindClick(dialog, (AtkResNode*)check->OwnerNode, out scan);
        if (match == null) return false;
        // The handler may mark the event handled or rebuild controls. Use a local
        // value on this tick only, with no link back into the registration chain.
        click = *match;
        click.NextEvent = null;
        return true;
    }
}
