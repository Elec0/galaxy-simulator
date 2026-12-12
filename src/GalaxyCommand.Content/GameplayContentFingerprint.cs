using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GalaxyCommand.Content;

/// <summary>Computes compatibility evidence directly from validated neutral definitions.</summary>
internal static class GameplayContentFingerprint
{
    /// <summary>Hashes one definition and its direct reference keys independently of serialization and package versions.</summary>
    internal static string Compute(ContentDefinitionSource definition)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write("galaxy-command-definition-gameplay-v1");
        writer.Write(definition.Key.ToString());
        writer.Write(definition.References.Count);
        foreach (QualifiedContentKey reference in definition.References.Order(QualifiedContentKeyComparer.Instance))
        {
            writer.Write(reference.ToString());
        }

        ContentObjectValue gameplayValues = definition.Key.ContentKind.Value == "dialogue"
            ? ProjectDialogueGameplay(definition.Values)
            : definition.Values;
        WriteValue(writer, gameplayValues);
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length))).ToLowerInvariant();
    }

    /// <summary>Retains fields that affect continuation. Player contact roles guide the UI when starting new conversations.</summary>
    private static ContentObjectValue ProjectDialogueGameplay(ContentObjectValue values) =>
        MapObjectArray(WithoutProperty(values, "playerContact"), "nodes", node =>
            MapObjectArray(WithoutProperty(node, "segments"), "choices", choice => WithoutProperty(choice, "label")));

    private static ContentObjectValue WithoutProperty(ContentObjectValue value, string property) =>
        value.Properties.ContainsKey(property) ? new(value.Properties.Where(item => item.Key != property)) : value;

    /// <summary>Projects objects only at the named path, retaining other values for the owning domain validator.</summary>
    private static ContentObjectValue MapObjectArray(
        ContentObjectValue owner,
        string property,
        Func<ContentObjectValue, ContentObjectValue> map)
    {
        if (owner.Properties.GetValueOrDefault(property) is not ContentArrayValue array)
        {
            return owner;
        }

        var projected = new ContentArrayValue(array.Items.Select(item => item is ContentObjectValue value ? map(value) : item));
        return new ContentObjectValue(owner.Properties.Select(item =>
            item.Key == property ? KeyValuePair.Create<string, ContentValue>(item.Key, projected) : item));
    }

    /// <summary>Frames each type and nested collection so distinct neutral values cannot share an encoding.</summary>
    private static void WriteValue(BinaryWriter writer, ContentValue value)
    {
        switch (value)
        {
            case ContentNullValue:
                writer.Write((byte)0);
                break;
            case ContentBooleanValue boolean:
                writer.Write((byte)1);
                writer.Write(boolean.Value);
                break;
            case ContentNumberValue number:
                writer.Write((byte)2);
                // Equal decimal values can carry different scales in the neutral model.
                writer.Write(number.Value.ToString("G29", CultureInfo.InvariantCulture));
                break;
            case ContentStringValue text:
                writer.Write((byte)3);
                writer.Write(text.Value);
                break;
            case ContentArrayValue array:
                writer.Write((byte)4);
                writer.Write(array.Items.Count);
                foreach (ContentValue item in array.Items)
                {
                    WriteValue(writer, item);
                }
                break;
            case ContentObjectValue contentObject:
                writer.Write((byte)5);
                writer.Write(contentObject.Properties.Count);
                foreach ((string key, ContentValue propertyValue) in contentObject.Properties)
                {
                    writer.Write(key);
                    WriteValue(writer, propertyValue);
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(value), value.GetType(), "Unknown content value type.");
        }
    }
}
