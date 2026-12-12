using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>Publicly authored topics for one ship or station design, in authored order.</summary>
public sealed class DialogueContactProfile
{
    internal DialogueContactProfile(DialogueDefinition[] topics) => Topics = Array.AsReadOnly(topics);

    public ReadOnlyCollection<DialogueDefinition> Topics { get; }
}

/// <summary>Validated dialogue definitions and player-visible profiles indexed by qualified content identity.</summary>
public sealed class DialogueDefinitionCatalog
{
    private readonly Dictionary<QualifiedContentKey, DialogueDefinition> _definitions;
    private readonly Dictionary<QualifiedContentKey, DialogueContactProfile> _contactProfiles;

    /// <summary>Copies immutable definitions and rejects null entries or duplicate identities before publication.</summary>
    public DialogueDefinitionCatalog(IEnumerable<DialogueDefinition> definitions)
        : this(definitions, []) { }

    /// <summary>Publishes definitions and a resolved profile index without exposing the loader's mutable collections.</summary>
    internal DialogueDefinitionCatalog(IEnumerable<DialogueDefinition> definitions,
        Dictionary<QualifiedContentKey, DialogueContactProfile> contactProfiles)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        _definitions = [];
        foreach (DialogueDefinition definition in definitions)
        {
            if (definition is null || !_definitions.TryAdd(definition.Key, definition))
                throw new ArgumentException("Dialogue definitions must be nonnull and have distinct identities.", nameof(definitions));
        }
        Definitions = Array.AsReadOnly(_definitions.Values.OrderBy(definition => definition.Key.ToString(), StringComparer.Ordinal).ToArray());
        _contactProfiles = new(contactProfiles);
    }

    public ReadOnlyCollection<DialogueDefinition> Definitions { get; }

    /// <summary>Returns a resolved definition or throws when its stable identity is absent.</summary>
    public DialogueDefinition Get(QualifiedContentKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _definitions[key];
    }

    /// <summary>Looks up a resolved definition without altering catalog or session state.</summary>
    public bool TryGet(QualifiedContentKey key, [NotNullWhen(true)] out DialogueDefinition? definition)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _definitions.TryGetValue(key, out definition);
    }

    /// <summary>Looks up the authored profile using the contact's qualified design identity.</summary>
    public bool TryGetContactProfile(QualifiedContentKey target, [NotNullWhen(true)] out DialogueContactProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(target);
        return _contactProfiles.TryGetValue(target, out profile);
    }
}
