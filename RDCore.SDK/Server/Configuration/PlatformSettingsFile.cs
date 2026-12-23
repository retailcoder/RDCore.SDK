using System.Text.Json;

namespace RDCore.SDK.Server.Configuration;

// the text of a settings file, read strictly: what AddPlatformSettings' providers would not load is refused with the file's name and what is wrong,
// instead of being dropped.
internal static class PlatformSettingsFile
{
    // the options the JSON configuration provider parses a file with: what it loads, this loads.
    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // the document of the file's content; path names the file in what is thrown.
    public static JsonDocument Parse(string path, byte[] content)
    {
        // the encoding the provider reads the file in: UTF-8, or what a byte order mark says.
        using var reader = new StreamReader(new MemoryStream(content, writable: false));
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(reader.ReadToEnd(), Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(exception.LineNumber is { } line
                ? string.Format(Exceptions.SettingsFile_NotJsonAtLine, path, line + 1)
                : string.Format(Exceptions.SettingsFile_NotJson, path), exception);
        }

        if (document.RootElement.ValueKind is not JsonValueKind.Object)
        {
            document.Dispose();
            throw new InvalidDataException(string.Format(Exceptions.SettingsFile_NotAnObject, path));
        }

        try
        {
            RefuseDuplicates(path, document.RootElement, null, new(StringComparer.OrdinalIgnoreCase));
        }
        catch (InvalidDataException)
        {
            document.Dispose();
            throw;
        }

        return document;
    }

    // a setting written twice, by the path the configuration gives it (its keys joined by ':', without regard to case): the provider would load nothing of
    // the file. An object or a list may be written twice with different settings. An empty one takes its path, so that only a value written there after
    // it is refused, as the provider has it.
    private static void RefuseDuplicates(string path, JsonElement element, string? key, HashSet<string> settings)
    {
        var empty = true;
        if (element.ValueKind is JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                empty = false;
                RefuseDuplicates(path, property.Value, key is null ? property.Name : $"{key}:{property.Name}", settings);
            }
        }
        else if (element.ValueKind is JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
            {
                empty = false;
                RefuseDuplicates(path, item, $"{key}:{index++}", settings);
            }
        }

        // an empty object or list takes its path without asking whether it is taken; a value asks.
        if (empty && key is not null && !settings.Add(key) && element.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            throw new InvalidDataException(string.Format(Exceptions.SettingsFile_DuplicateKey, path, key));
        }
    }
}
