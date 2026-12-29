using System;
using Dalamud.Game.Chat;

namespace DeepDungeon.Fsd.Dalamud;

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
        remove => _handlers -= value;
    }

    private static void Attach()
    {
        if (_attached)
            return;
        _attached = true;
        Service.Chat.ChatMessage += message => _handlers?.Invoke(message);
    }
}
