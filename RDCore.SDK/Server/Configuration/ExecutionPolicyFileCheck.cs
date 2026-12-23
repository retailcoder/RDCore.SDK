using System.Text.Json;
using RDCore.SDK.Runtime;

namespace RDCore.SDK.Server.Configuration;

// refuses what a settings file says of the execution policy and the binder would drop or fail on: a section of the wrong shape, a key that is no setting
// of the policy, a value that is none of its setting's, a section at the wrong level. Dropping any of them would leave a policy that allows more than the
// file says. A field a rule of a library or member does not have is an issue, as the other faults of such a rule are (ExecutionPolicyIssue).
internal static class ExecutionPolicyFileCheck
{
    private const string Configuration = "Configuration";
    private const string Environment = "Environment";
    private const string ExecutionPolicySection = "ExecutionPolicy";
    private const string Rules = nameof(SdkExecutionRuleOptions.Rules);
    private const string Mode = nameof(SdkExecutionRuleOptions.Mode);
    private const string Audit = nameof(SdkExecutionRuleOptions.Audit);

    private static readonly HashSet<string> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(SdkExecutionPolicyOptions.LibraryImports), nameof(SdkExecutionPolicyOptions.Automation),
        nameof(SdkExecutionPolicyOptions.ProcessLaunch), nameof(SdkExecutionPolicyOptions.Keystrokes),
        nameof(SdkExecutionPolicyOptions.FileSystemWrite), nameof(SdkExecutionPolicyOptions.FileSystemRead),
        nameof(SdkExecutionPolicyOptions.Registry), nameof(SdkExecutionPolicyOptions.Environment),
        nameof(SdkExecutionPolicyOptions.Network), nameof(SdkExecutionPolicyOptions.FileIO),
    };

    private enum Kind
    {
        // nothing of the policy: not checked.
        Other,
        Object,
        Mode,
        Audit,
        Switch,
        Names,
        Name,
        Unknown,
        UnknownInRule,
        WrongLevel,
    }

    // throws for what cannot be used; returns the issues of the rules of libraries and members.
    public static IReadOnlyList<ExecutionPolicyIssue> Check(string path, JsonElement root)
    {
        var issues = new List<ExecutionPolicyIssue>();
        Visit(path, [], root, issues);
        return issues;
    }

    private static void Visit(string path, List<string> keys, JsonElement element, List<ExecutionPolicyIssue> issues)
    {
        foreach (var property in element.EnumerateObject())
        {
            // a ':' in a name is a level of the configuration, except in the key of a rule, which names a library or a member.
            var segments = keys is [.., var last] && Same(last, Rules) ? [property.Name] : property.Name.Split(':');
            List<string> here = [.. keys];
            foreach (var segment in segments[..^1])
            {
                here.Add(segment);
                // a level a name passes through holds what follows it: it has to be one that takes an object, or a list given by its indexes.
                if (KindOf(here) is not (Kind.Other or Kind.Object or Kind.Names))
                {
                    Refuse(path, here, KindOf(here), property.Value);
                }
            }

            here.Add(segments[^1]);
            var kind = KindOf(here);
            var value = property.Value;
            switch (kind)
            {
                case Kind.Other:
                    if (value.ValueKind is JsonValueKind.Object)
                    {
                        Visit(path, here, value, issues);
                    }

                    break;
                case Kind.Object when value.ValueKind is JsonValueKind.Object:
                    Visit(path, here, value, issues);
                    break;
                case Kind.Mode when IsNameOf<ExecutionPolicyMode>(value):
                case Kind.Audit when IsNameOf<ExecutionAuditLevel>(value):
                case Kind.Switch when value.ValueKind is JsonValueKind.True or JsonValueKind.False
                    || value.ValueKind is JsonValueKind.String && bool.TryParse(value.GetString(), out _):
                case Kind.Names when value.ValueKind is JsonValueKind.Array && value.EnumerateArray().All(item => item.ValueKind is JsonValueKind.String):
                case Kind.Name when value.ValueKind is JsonValueKind.String:
                    break;
                case Kind.UnknownInRule:
                    // a rule with no field of its own at all is reported by ToPolicy, as one that sets nothing.
                    if (element.EnumerateObject().Any(sibling => IsRuleField(sibling.Name)))
                    {
                        var rule = here.FindIndex(3, key => Same(key, Rules));
                        issues.Add(new(here[3], here[rule + 1], ExecutionPolicyIssueKind.UnknownField, field: here[^1]));
                    }

                    break;
                default:
                    Refuse(path, here, kind, value);
                    break;
            }
        }
    }

    // what the setting at a path of the configuration takes.
    private static Kind KindOf(List<string> keys)
    {
        var levels = keys.Count - 1;
        var name = keys[^1];
        var above = keys.Take(levels).All(key => Same(key, Configuration) || Same(key, Environment));
        if (levels < 3 || !Same(keys[0], Configuration) || !Same(keys[1], Environment) || !Same(keys[2], ExecutionPolicySection))
        {
            if (keys is [var first] && Same(first, Configuration)
                || keys is [var root, var second] && Same(root, Configuration) && Same(second, Environment))
            {
                return Kind.Object;
            }

            if (keys is [var top, var section, _] && Same(top, Configuration) && Same(section, Environment))
            {
                if (Same(name, ExecutionPolicySection))
                {
                    return Kind.Object;
                }

                if (Same(name, nameof(SdkEnvironmentOptions.AllowDllImports)) || Same(name, nameof(SdkEnvironmentOptions.AllowAutomation)))
                {
                    return Kind.Switch;
                }
            }

            // Environment is a category's name and the settings section's: it is not taken for a category out of its place.
            return above && (Same(name, ExecutionPolicySection) || Categories.Contains(name) && !Same(name, Environment))
                ? Kind.WrongLevel : Kind.Other;
        }

        // under the policy: a category, its fields, then any number of rules and their fields.
        if (levels == 3)
        {
            return Categories.Contains(name) ? Kind.Object : Kind.Unknown;
        }

        var libraryImports = Same(keys[3], nameof(SdkExecutionPolicyOptions.LibraryImports));
        var at = 4;
        var inRule = false;
        while (at < keys.Count)
        {
            var field = keys[at];
            if (Same(field, Rules))
            {
                if (at == keys.Count - 1)
                {
                    return Kind.Object;
                }

                // the rule's key, then its fields.
                if (at + 1 == keys.Count - 1)
                {
                    return Kind.Object;
                }

                inRule = true;
                at += 2;
                continue;
            }

            if (at == keys.Count - 1)
            {
                if (Same(field, Mode))
                {
                    return Kind.Mode;
                }

                if (Same(field, Audit))
                {
                    return Kind.Audit;
                }

                if (!inRule && libraryImports && IsGrantList(field))
                {
                    return Kind.Names;
                }

                return inRule ? Kind.UnknownInRule : Kind.Unknown;
            }

            // an item of a list, written by its index.
            if (!inRule && libraryImports && IsGrantList(field) && at == keys.Count - 2 && int.TryParse(keys[^1], out _))
            {
                return Kind.Name;
            }

            // what is under a field a rule does not have is ignored with it.
            return inRule ? Kind.Other : Kind.Unknown;
        }

        return Kind.Unknown;
    }

    private static bool IsGrantList(string name)
        => Same(name, nameof(SdkLibraryImportsRuleOptions.TrustedLibraries)) || Same(name, nameof(SdkLibraryImportsRuleOptions.UntrustedFunctions));

    private static bool IsRuleField(string name) => Same(name, Mode) || Same(name, Audit) || Same(name, Rules);

    private static bool Same(string name, string other) => string.Equals(name, other, StringComparison.OrdinalIgnoreCase);

    // a name of the enumeration, which the binder also reads as a number: a number is refused.
    private static bool IsNameOf<TEnum>(JsonElement value) where TEnum : struct, Enum
        => value.ValueKind is JsonValueKind.String && Enum.GetNames<TEnum>().Contains(value.GetString(), StringComparer.OrdinalIgnoreCase);

    private static void Refuse(string path, List<string> keys, Kind kind, JsonElement value)
    {
        var setting = string.Join(':', keys);
        // the value as the file writes it, on one line.
        var written = string.Join(' ', value.GetRawText().Split('\n').Select(line => line.Trim()));
        throw new InvalidDataException(kind switch
        {
            Kind.Mode => string.Format(Exceptions.PolicyFile_UnknownValue, path, setting, written, string.Join(", ", Enum.GetNames<ExecutionPolicyMode>())),
            Kind.Audit => string.Format(Exceptions.PolicyFile_UnknownValue, path, setting, written, string.Join(", ", Enum.GetNames<ExecutionAuditLevel>())),
            Kind.Switch => string.Format(Exceptions.PolicyFile_UnknownValue, path, setting, written, "true, false"),
            Kind.Names => string.Format(Exceptions.PolicyFile_NotAList, path, setting, written),
            Kind.Name => string.Format(Exceptions.PolicyFile_NotAList, path, setting, written),
            Kind.WrongLevel => string.Format(Exceptions.PolicyFile_WrongLevel, path, setting),
            Kind.Unknown => string.Format(Exceptions.PolicyFile_UnknownKey, path, setting),
            _ => string.Format(Exceptions.PolicyFile_NotAnObject, path, setting, written),
        });
    }
}
