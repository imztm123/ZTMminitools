// TW-API13 chat adapter.
// API13 exposes IChatGui.ChatMessage as a delegate with (XivChatType, timestamp,
// ref SeString sender, ref SeString message, ref bool isHandled), while the API15
// codebase consumes an IChatMessage object. This file supplies that small bridge.
#nullable enable
using System;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Lumina.Text.ReadOnly;
using Dalamud.Game.Chat;

namespace Dalamud.Game.Chat
{
    public interface IChatMessage
    {
        XivChatType LogKind { get; }
        XivChatRelationKind SourceKind { get; }
        ReadOnlySeString OriginalSender { get; }
        ReadOnlySeString OriginalMessage { get; }
        SeString Sender { get; }
        SeString Message { get; }
    }

    public enum XivChatRelationKind
    {
        Unknown = 0,
        PartyMember = 1,
    }

    internal sealed class ChatMessageAdapter : IChatMessage
    {
        public XivChatType LogKind { get; }
        public XivChatRelationKind SourceKind { get; }
        public ReadOnlySeString OriginalSender { get; }
        public ReadOnlySeString OriginalMessage { get; }
        public SeString Sender { get; }
        public SeString Message { get; }

        public ChatMessageAdapter(XivChatType logKind, SeString sender, SeString message)
        {
            LogKind = logKind;
            // Channel alone is not sender provenance. Resolve via player link or roster.
            SourceKind = XivChatRelationKind.Unknown;
            Sender = sender;
            Message = message;
            OriginalSender = new ReadOnlySeString(sender.Encode());
            OriginalMessage = new ReadOnlySeString(message.Encode());
        }
    }
}

namespace DeepDungeon.Fsd.Dalamud
{
    internal static class ChatEvents
    {
        private static Action<IChatMessage>? _handlers;
        private static bool _attached;

        public static event Action<IChatMessage>? Message
        {
            add
            {
                Attach();
                _handlers += value;
            }
            remove
            {
                _handlers -= value;
                if (_handlers == null && _attached)
                {
                    Service.Chat.ChatMessage -= OnChatMessage;
                    _attached = false;
                }
            }
        }

        private static void Attach()
        {
            if (_attached)
                return;
            Service.Chat.ChatMessage += OnChatMessage;
            _attached = true;
        }

        private static void OnChatMessage(XivChatType type, int timestamp, ref SeString sender, ref SeString message, ref bool isHandled)
        {
            _ = timestamp;
            _handlers?.Invoke(new ChatMessageAdapter(type, sender, message));
        }
    }
}
