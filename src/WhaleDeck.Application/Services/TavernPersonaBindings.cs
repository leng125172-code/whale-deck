namespace WhaleDeck.Application.Services;

public sealed record TavernPersonaCharacterConnection(Guid CharacterId, Guid PersonaId);
public sealed record TavernPersonaCharacterName(Guid Id, string Name);
public sealed record TavernPersonaEntry(TavernPersonaSettings Settings, TavernConversation Conversation,
    Guid? SelectedId, string Reason, Guid[] Choices);
public sealed record EnterTavernPersona(long ExpectedVersion, Guid? Choice = null);
public sealed record BindTavernChatPersona(long ExpectedVersion, long ConversationVersion, Guid? PersonaId);
public sealed record TavernPersonaPreference(Guid? Id, string Reason, Guid[] Choices);

public static class TavernPersonaBindings
{
    public static TavernPersonaDraft Normalize(TavernPersonaDraft draft) => draft with
    {
        CharacterConnections = draft.CharacterConnections ?? [],
        AllowMultipleCharacterConnections = draft.AllowMultipleCharacterConnections ?? false,
        AutoLock = draft.AutoLock ?? false
    };

    public static TavernPersonaDraft Merge(TavernPersonaDraft draft, TavernPersonaDraft previous)
    {
        var ids = draft.Personas!.Select(item => item.Id).ToHashSet();
        return Normalize(draft with
        {
            CharacterConnections = draft.CharacterConnections ?? (previous.CharacterConnections ?? [])
                .Where(item => ids.Contains(item.PersonaId)).ToArray(),
            AllowMultipleCharacterConnections = draft.AllowMultipleCharacterConnections ?? previous.AllowMultipleCharacterConnections,
            AutoLock = draft.AutoLock ?? previous.AutoLock
        });
    }

    public static TavernPersonaPreference Prefer(TavernPersonaDraft draft, TavernConversation chat, Guid? choice = null)
    {
        var ids = draft.Personas!.Select(item => item.Id).ToHashSet();
        if (chat.PersonaId is { } locked && ids.Contains(locked)) return Result(locked, "chat");
        var connected = (draft.CharacterConnections ?? []).Where(item => item.CharacterId == chat.CharacterId && ids.Contains(item.PersonaId))
            .Select(item => item.PersonaId).Distinct().ToArray();
        if (connected.Length > 1)
        {
            if (choice is null) return new(null, "choice", connected);
            if (!connected.Contains(choice.Value)) throw new ArgumentException("TAVERN_PERSONA_INVALID");
            return new(choice, "character", []);
        }
        if (connected.Length == 1) return Result(connected[0], "character");
        if (draft.DefaultId is { } fallback && ids.Contains(fallback)) return Result(fallback, "default");
        if (draft.ActiveId is { } active && ids.Contains(active)) return Result(active, "current");
        return Result(null, "none");

        TavernPersonaPreference Result(Guid? id, string reason)
        {
            if (choice is not null && choice != id) throw new ArgumentException("TAVERN_PERSONA_INVALID");
            return new(id, reason, []);
        }
    }

    public static TavernPersona? Resolve(TavernPersonaSettings settings, TavernConversation chat, TavernPersonaSelection? selection)
    {
        if (selection is not null) return TavernPersonas.Resolve(settings, selection);
        var preference = Prefer(settings.Draft, chat);
        if (preference.Choices.Length != 0) throw new InvalidOperationException("TAVERN_PERSONA_CHOICE_REQUIRED");
        return preference.Id is { } id ? settings.Draft.Personas!.Single(item => item.Id == id) : null;
    }
}
