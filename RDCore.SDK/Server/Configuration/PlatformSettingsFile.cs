using System.Globalization;
using System.IO.Abstractions;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using RDCore.SDK.Runtime;

namespace RDCore.SDK.Server.Configuration;

// the platform's settings file, read strictly: a file that can't be opened or loaded, or that says something that can't be used, is refused with its name and
// what is wrong (PlatformSettingsRefusal), instead of being dropped. The one reader of the file, for every component (AddPlatformSettings) and for a program
// that runs without one (SdkExecutionPolicyOptions.ReadFrom).
internal static class PlatformSettingsFile
{
    // what the file says: its values by their path in the configuration, its execution policy, and what is wrong with it that makes it no less strict.
    public sealed record class Content(IReadOnlyDictionary<string, string?> Values, ExecutionPolicy Policy, IReadOnlyList<ExecutionPolicyIssue> Issues);

    // null for a file that is not there. The values are the ones that were checked: the file is opened once.
    public static Content? Read(string path, IFileSystem fileSystem, SettingsSchema schema)
    {
        // opened and not asked about first: File.Exists is false for a file in a folder that may not be read, too.
        byte[] content;
        try
        {
            content = fileSystem.File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception)
        {
            throw PlatformSettingsRefusal.Of(exception, nameof(Exceptions.SettingsFile_CannotOpen), path);
        }

        using var document = Parse(path, content);
        ExecutionPolicyFileCheck.Check(path, document.RootElement);
        var values = new Provider(content).Read();
        RefuseWrongKinds(path, values, schema);

        var environment = new ConfigurationBuilder().AddInMemoryCollection(values).Build().GetSection($"{SettingsSchema.Root}:Environment");
        var options = new SdkExecutionPolicyOptions();
        environment.GetSection(nameof(SdkEnvironmentOptions.ExecutionPolicy)).Bind(options);
        var policy = options.ToPolicy(out var issues).Allowing(
            environment.GetValue(nameof(SdkEnvironmentOptions.AllowDllImports), true),
            environment.GetValue(nameof(SdkEnvironmentOptions.AllowAutomation), true));
        ExecutionPolicyFileCheck.RefuseLoosened(path, issues);
        return new(values, policy, issues);
    }

    // the values as the configuration's own JSON provider has them.
    private sealed class Provider(byte[] content)
        : JsonStreamConfigurationProvider(new JsonStreamConfigurationSource { Stream = new MemoryStream(content, writable: false) })
    {
        public IReadOnlyDictionary<string, string?> Read()
        {
            Load();
            return new Dictionary<string, string?>(Data, StringComparer.OrdinalIgnoreCase);
        }
    }

    // a value the settings types could not be bound with, which would keep a component from starting, or a section or list written as a value, which would
    // be dropped. A null sets nothing. A setting the schema does not have is another component's to check.
    private static void RefuseWrongKinds(string path, IReadOnlyDictionary<string, string?> values, SettingsSchema schema)
    {
        foreach (var (key, value) in values)
        {
            if (schema.Governing(key) is not { } setting)
            {
                if (!string.IsNullOrEmpty(value)
                    && schema.Settings.Any(other => SettingsSchema.ConfigurationPathOf(other).StartsWith(key + ":", StringComparison.OrdinalIgnoreCase)))
                {
                    throw PlatformSettingsRefusal.Of(nameof(Exceptions.PolicyFile_NotAnObject), path, key, $"\"{value}\"");
                }

                continue;
            }

            var settingPath = SettingsSchema.ConfigurationPathOf(setting);
            var isUnder = key.Length > settingPath.Length;
            var written = isUnder ? "{ ... }" : $"\"{value}\"";
            var isWrong = setting.Kind switch
            {
                // an empty list has an empty value.
                SettingValueKind.TextList or SettingValueKind.DiagnosticCodeList => !isUnder && !string.IsNullOrEmpty(value),
                SettingValueKind.Text => isUnder,
                _ => isUnder || value is not null && !IsOfItsKind(setting, value),
            };
            if (isWrong)
            {
                throw setting.Kind switch
                {
                    SettingValueKind.TextList or SettingValueKind.DiagnosticCodeList
                        => PlatformSettingsRefusal.Of(nameof(Exceptions.PolicyFile_NotAList), path, settingPath, written),
                    SettingValueKind.Text => PlatformSettingsRefusal.Of(nameof(Exceptions.SettingsFile_NotAText), path, settingPath),
                    SettingValueKind.Integer => PlatformSettingsRefusal.Of(nameof(Exceptions.SettingsFile_NotANumber), path, settingPath, written),
                    _ => PlatformSettingsRefusal.Of(nameof(Exceptions.PolicyFile_UnknownValue), path, settingPath, written, string.Join(", ", setting.Choices)),
                };
            }
        }
    }

    // a number outside what the setting is documented to take is still a number, and so is a choice written as one: both can be bound.
    private static bool IsOfItsKind(SettingDescriptor setting, string value)
        => SettingsSchema.TryParse(setting, value, out _)
        || setting.Kind is SettingValueKind.Integer or SettingValueKind.Choice
            && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);

    // the options the JSON configuration provider parses a file with: what it loads, this loads.
    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // the document of the file's content; path names the file in what is thrown.
    private static JsonDocument Parse(string path, byte[] content)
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
            throw exception.LineNumber is { } line
                ? PlatformSettingsRefusal.Of(exception, nameof(Exceptions.SettingsFile_NotJsonAtLine), path, $"{line + 1}")
                : PlatformSettingsRefusal.Of(exception, nameof(Exceptions.SettingsFile_NotJson), path);
        }

        if (document.RootElement.ValueKind is not JsonValueKind.Object)
        {
            document.Dispose();
            throw PlatformSettingsRefusal.Of(nameof(Exceptions.SettingsFile_NotAnObject), path);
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
            throw PlatformSettingsRefusal.Of(nameof(Exceptions.SettingsFile_DuplicateKey), path, key);
        }
    }
}
