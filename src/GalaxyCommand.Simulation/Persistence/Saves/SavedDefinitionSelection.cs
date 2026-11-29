using System.Text.Json;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>Reads only the exact identity bindings needed to materialize definitions before checkpoint decoding.</summary>
internal sealed record SavedDefinitionSelection(
    IReadOnlyDictionary<ConstructionDesignId, QualifiedContentKey> Ships,
    IReadOnlyDictionary<PrincipalId, QualifiedContentKey> Principals,
    QualifiedContentKey StandingPolicy,
    IReadOnlyDictionary<MaterialId, QualifiedContentKey> Materials,
    IReadOnlyDictionary<string, SystemId> Systems,
    IReadOnlyCollection<QualifiedContentKey> Sensors,
    IReadOnlyCollection<QualifiedContentKey> StationBases,
    IReadOnlyCollection<QualifiedContentKey> StationModules,
    IReadOnlyCollection<QualifiedContentKey> Dialogue,
    QualifiedContentKey? CargoPolicy,
    QualifiedContentKey? StationLossPolicy)
{
    /// <summary>Reads bindings through the existing strict wire contracts, without creating a scenario or allocating IDs.</summary>
    internal static SavedDefinitionSelection Read(JsonElement checkpoint, JsonElement compatibility, CheckpointValueCodec values)
    {
        const string checkpointPath = "$.checkpoint";
        const string policyPath = checkpointPath + ".runtimePolicies";
        const string relationshipPath = checkpointPath + ".relationships";
        const string stationPath = checkpointPath + ".stations.setup";
        const string dialoguePath = checkpointPath + ".dialogue";

        JsonElement policies = Member(checkpoint, "runtimePolicies", checkpointPath);
        JsonElement relationships = Member(checkpoint, "relationships", checkpointPath);
        var ships = values.Decode<SaveContentReferences.ShipReference[]>(
            Member(policies, "shipDefinitions", policyPath), policyPath + ".shipDefinitions");
        var principals = values.Decode<SaveContentReferences.PrincipalReference[]>(
            Member(relationships, "principals", relationshipPath), relationshipPath + ".principals");
        var standing = values.Decode<QualifiedContentKey>(
            Member(relationships, "standingPolicy", relationshipPath), relationshipPath + ".standingPolicy");
        QualifiedContentKey[] sensors = Keys(policies, "sensorDeployableDefinitions", policyPath, values);
        var cargo = Optional<SaveContentReferences.CargoReference>(policies, "cargoPolicy", policyPath, values);
        var materials = values.Decode<IReadOnlyDictionary<MaterialId, QualifiedContentKey>>(
            Member(compatibility, "materialBindings", "$.compatibility"), "$.compatibility.materialBindings");
        if (materials.Values.Any(key => key is null)) throw Invalid("$.compatibility.materialBindings");
        var systems = values.Decode<IReadOnlyDictionary<string, SystemId>>(
            Member(compatibility, "systemBindings", "$.compatibility"), "$.compatibility.systemBindings");

        QualifiedContentKey[] stationBases = [];
        QualifiedContentKey[] stationModules = [];
        SaveContentReferences.StationLossReference? stationLoss = null;
        JsonElement stations = Member(checkpoint, "stations", checkpointPath);
        if (stations.ValueKind != JsonValueKind.Null)
        {
            JsonElement setup = Member(stations, "setup", checkpointPath + ".stations");
            JsonElement definitions = Member(setup, "definitions", stationPath);
            stationBases = Keys(definitions, "stations", stationPath + ".definitions", values);
            stationModules = Keys(definitions, "modules", stationPath + ".definitions", values);
            stationLoss = Optional<SaveContentReferences.StationLossReference>(setup, "storageLossPolicy", stationPath, values);
        }

        JsonElement dialogue = Member(checkpoint, "dialogue", checkpointPath);
        DialogueDefinitionCompatibility[] dialogueDefinitions = dialogue.ValueKind == JsonValueKind.Null ? []
            : values.Decode<DialogueDefinitionCompatibility[]>(Member(dialogue, "definitions", dialoguePath), dialoguePath + ".definitions");
        return new SavedDefinitionSelection(
            Bind(ships.Select(ship => ship is null ? throw Invalid(policyPath + ".shipDefinitions")
                : (ship.Id, ship.Key)), policyPath + ".shipDefinitions"),
            Bind(principals.Select(principal => principal is null ? throw Invalid(relationshipPath + ".principals")
                : (principal.Id, principal.Key)), relationshipPath + ".principals"),
            standing, materials, systems, sensors, stationBases, stationModules,
            dialogueDefinitions.Select(item => item?.Key ?? throw Invalid(dialoguePath + ".definitions")).ToArray(),
            cargo?.Key, stationLoss?.Key);
    }

    /// <summary>Rejects missing save members at the authored binding boundary with their exact path.</summary>
    private static JsonElement Member(JsonElement owner, string name, string path) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out JsonElement value)
            ? value : throw Invalid(path + "." + name);

    /// <summary>Preserves explicit absence while requiring the property to be present.</summary>
    private static T? Optional<T>(JsonElement owner, string name, string path, CheckpointValueCodec values) where T : class
    {
        JsonElement element = Member(owner, name, path);
        return element.ValueKind == JsonValueKind.Null ? null : values.Decode<T>(element, path + "." + name);
    }

    /// <summary>Rejects null elements before the catalog resolver consumes raw reference arrays.</summary>
    private static QualifiedContentKey[] Keys(JsonElement owner, string name, string path, CheckpointValueCodec values)
    {
        QualifiedContentKey[] keys = values.Decode<QualifiedContentKey[]>(Member(owner, name, path), path + "." + name);
        if (keys.Any(key => key is null)) throw Invalid(path + "." + name);
        return keys;
    }

    /// <summary>Rejects a repeated runtime ID before materializing any definitions.</summary>
    private static Dictionary<T, QualifiedContentKey> Bind<T>(
        IEnumerable<(T Id, QualifiedContentKey Key)> references, string path) where T : notnull
    {
        var result = new Dictionary<T, QualifiedContentKey>();
        foreach ((T id, QualifiedContentKey key) in references)
            if (!result.TryAdd(id, key)) throw Invalid(path);
        return result;
    }

    private static CheckpointJsonException Invalid(string path) =>
        new(path, "A required saved content binding is missing, invalid or duplicated.");
}
