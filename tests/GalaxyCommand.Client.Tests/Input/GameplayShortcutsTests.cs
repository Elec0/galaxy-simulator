using System.Text.Json;

namespace GalaxyCommand.Client.Tests;

public sealed class GameplayShortcutsTests
{
    private static readonly GameplayShortcut Keyboard = new(GameplayShortcutFamily.Keyboard, 80);
    private static readonly GameplayShortcut Controller = new(GameplayShortcutFamily.Controller, 2);

    [Fact]
    public void ReservedFallbackDoesNotProduceACommittableChange()
    {
        GameplayShortcutProposal proposal = GameplayShortcuts.Empty.Propose(
            GameplayShortcutAction.TogglePause, Keyboard, [Keyboard]);

        Assert.Null(proposal.Configuration);
        Assert.Empty(proposal.Conflicts);
    }

    [Fact]
    public void ConflictsListEveryOtherActionWithoutMutatingCurrentAssignments()
    {
        GameplayShortcuts original = GameplayShortcuts.Empty
            .Propose(GameplayShortcutAction.Recenter, Keyboard, []).Configuration!
            .Propose(GameplayShortcutAction.Galaxy, Keyboard, []).Configuration!;

        GameplayShortcutProposal proposal = original.Propose(GameplayShortcutAction.TogglePause, Keyboard, []);

        Assert.Equal([GameplayShortcutAction.Galaxy, GameplayShortcutAction.Recenter], proposal.Conflicts);
        Assert.Null(original.Get(GameplayShortcutAction.TogglePause, GameplayShortcutFamily.Keyboard));
        Assert.Equal([GameplayShortcutAction.TogglePause, GameplayShortcutAction.Galaxy, GameplayShortcutAction.Recenter],
            proposal.Configuration!.ActionsFor(Keyboard));
    }

    [Fact]
    public void ResetsOnlyTheirSelectedScope()
    {
        GameplayShortcuts original = GameplayShortcuts.Empty
            .Propose(GameplayShortcutAction.TogglePause, Keyboard, []).Configuration!
            .Propose(GameplayShortcutAction.TogglePause, Controller, []).Configuration!
            .Propose(GameplayShortcutAction.Recenter, Keyboard, []).Configuration!;

        Assert.Equal([GameplayShortcutAction.Recenter], original.ResetAction(GameplayShortcutAction.TogglePause).ActionsFor(Keyboard));
        Assert.Empty(original.ResetAction(GameplayShortcutAction.TogglePause).ActionsFor(Controller));
        Assert.Equal([GameplayShortcutAction.TogglePause], original.ResetFamily(GameplayShortcutFamily.Keyboard).ActionsFor(Controller));
        Assert.Empty(original.ResetFamily(GameplayShortcutFamily.Keyboard).ActionsFor(Keyboard));
    }

    [Fact]
    public void MalformedShortcutCategoryPreservesTheFileAndUsesDefaults()
    {
        string directory = Directory.CreateTempSubdirectory("galaxy-bindings-").FullName;
        try
        {
            var store = new DeviceLocalPreferenceStore(directory);
            store.SaveCategory("gameplayShortcuts", JsonSerializer.SerializeToElement<object?[]>([null]));
            string path = Path.Combine(directory, "preferences.json");
            byte[] before = File.ReadAllBytes(path);

            (GameplayShortcuts shortcuts, bool invalid) = GameplayShortcuts.Load(store, [], _ => true);

            Assert.True(invalid);
            Assert.Empty(shortcuts.ActionsFor(Keyboard));
            Assert.Equal(before, File.ReadAllBytes(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void SaveAndResetSurviveReopenAndKeepUnrelatedPreferences()
    {
        string directory = Directory.CreateTempSubdirectory("galaxy-bindings-").FullName;
        try
        {
            var store = new DeviceLocalPreferenceStore(directory);
            store.SaveCategory("unrelated", JsonSerializer.SerializeToElement(7));
            GameplayShortcuts.Empty.Propose(GameplayShortcutAction.TogglePause, Keyboard, []).Configuration!.Save(store);

            var reopened = new DeviceLocalPreferenceStore(directory);
            (GameplayShortcuts shortcuts, bool invalid) = GameplayShortcuts.Load(reopened, [], _ => true);
            Assert.False(invalid);
            Assert.Equal(Keyboard, shortcuts.Get(GameplayShortcutAction.TogglePause, GameplayShortcutFamily.Keyboard));

            GameplayShortcuts.Empty.Save(reopened);
            var reset = new DeviceLocalPreferenceStore(directory);
            Assert.Empty(GameplayShortcuts.Load(reset, [], _ => true).Configuration.ActionsFor(Keyboard));
            Assert.Equal(7, reset.Load().OtherCategories["unrelated"].GetInt32());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
