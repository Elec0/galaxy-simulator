using System.Text.Json;
using System.Text.Json.Serialization;

namespace GalaxyCommand.Client;

internal enum GameplayShortcutFamily { Keyboard, Controller }

internal enum GameplayShortcutAction { TogglePause, Slower, Faster, Galaxy, Recenter, CancelOrders, OpenMenu }

internal readonly record struct GameplayShortcut(GameplayShortcutFamily Family, long Code);

internal sealed record GameplayShortcutProposal(GameplayShortcuts? Configuration, IReadOnlyList<GameplayShortcutAction> Conflicts);

/// <summary>Holds optional shortcuts independently of immutable native menu navigation bindings.</summary>
internal sealed class GameplayShortcuts
{
    private const string Category = "gameplayShortcuts";
    private readonly Dictionary<(GameplayShortcutAction Action, GameplayShortcutFamily Family), GameplayShortcut> _bindings;

    private GameplayShortcuts(Dictionary<(GameplayShortcutAction, GameplayShortcutFamily), GameplayShortcut> bindings) =>
        _bindings = bindings;

    internal static GameplayShortcuts Empty { get; } = new([]);

    internal GameplayShortcut? Get(GameplayShortcutAction action, GameplayShortcutFamily family) =>
        _bindings.TryGetValue((action, family), out GameplayShortcut shortcut) ? shortcut : null;

    internal GameplayShortcutAction[] ActionsFor(GameplayShortcut shortcut) => _bindings
        .Where(entry => entry.Value == shortcut)
        .Select(entry => entry.Key.Action).Order().ToArray();

    /// <summary>Builds a proposal without changing the current bindings. The caller confirms any non-reserved conflict.</summary>
    internal GameplayShortcutProposal Propose(GameplayShortcutAction action, GameplayShortcut shortcut,
        IReadOnlyCollection<GameplayShortcut> reserved)
    {
        if (reserved.Contains(shortcut)) return new(null, []);

        var next = new Dictionary<(GameplayShortcutAction, GameplayShortcutFamily), GameplayShortcut>(_bindings)
        {
            [(action, shortcut.Family)] = shortcut,
        };
        return new(new GameplayShortcuts(next), Array.AsReadOnly(ActionsFor(shortcut).Where(other => other != action).ToArray()));
    }

    internal GameplayShortcuts ResetAction(GameplayShortcutAction action) => new(_bindings
        .Where(entry => entry.Key.Action != action).ToDictionary());

    internal GameplayShortcuts ResetFamily(GameplayShortcutFamily family) => new(_bindings
        .Where(entry => entry.Key.Family != family).ToDictionary());

    /// <summary>Reads only the input category and rejects malformed or reserved stored assignments as a unit.</summary>
    internal static (GameplayShortcuts Configuration, bool Invalid) Load(DeviceLocalPreferenceStore store,
        IReadOnlyCollection<GameplayShortcut> reserved, Predicate<GameplayShortcut> isBindable)
    {
        DeviceLocalPreferenceSnapshot preferences = store.Load();
        if (store.LastLoadFailure is not null) return (Empty, true);
        if (!preferences.OtherCategories.TryGetValue(Category, out JsonElement payload)) return (Empty, false);

        try
        {
            BindingDocument?[]? rows = payload.Deserialize<BindingDocument?[]>();
            if (rows is null || rows.Length > Enum.GetValues<GameplayShortcutAction>().Length * Enum.GetValues<GameplayShortcutFamily>().Length)
                return (Empty, true);

            var bindings = new Dictionary<(GameplayShortcutAction, GameplayShortcutFamily), GameplayShortcut>();
            foreach (BindingDocument? row in rows)
            {
                if (row is null) return (Empty, true);
                var shortcut = new GameplayShortcut(row.Family, row.Code);
                if (!Enum.IsDefined(row.Action) || !Enum.IsDefined(row.Family) || !isBindable(shortcut)
                    || reserved.Contains(shortcut) || !bindings.TryAdd((row.Action, row.Family), shortcut))
                    return (Empty, true);
            }
            return (new GameplayShortcuts(bindings), false);
        }
        catch (JsonException)
        {
            return (Empty, true);
        }
    }

    /// <summary>Persists optional assignments through the shared local store without changing other settings.</summary>
    internal void Save(DeviceLocalPreferenceStore store)
    {
        if (_bindings.Count == 0)
        {
            store.ResetCategory(Category);
            return;
        }

        BindingDocument[] rows = _bindings.OrderBy(entry => entry.Key.Action).ThenBy(entry => entry.Key.Family)
            .Select(entry => new BindingDocument(entry.Key.Action, entry.Key.Family, entry.Value.Code)).ToArray();
        store.SaveCategory(Category, JsonSerializer.SerializeToElement(rows));
    }

    private sealed record BindingDocument([property: JsonRequired] GameplayShortcutAction Action,
        [property: JsonRequired] GameplayShortcutFamily Family, [property: JsonRequired] long Code);
}
