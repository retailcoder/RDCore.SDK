using System.Globalization;
using System.IO.Abstractions;
using System.Resources;

namespace RDCore.SDK.Workspace;

/// <summary>
/// A file a project is read from leads to another machine, or to a device, and is not opened (<see cref="ProjectFilePaths.ThrowIfRefused"/>).
/// </summary>
/// <param name="message">Which file it is, and why it is not opened, as the user is told it.</param>
public sealed class ProjectFileRefusedException(string message) : IOException(message);

/// <summary>
/// Why there is no file to open at a path that a file of a project names (<see cref="ProjectFilePaths.FileOf"/>).
/// </summary>
public enum ProjectFilePathProblem
{
    /// <summary>
    /// The path is not written as one under the project's folder: it starts with a separator, has a colon (a drive, a web address) or a <c>..</c>, or names a
    /// device. The file system is asked nothing about it.
    /// </summary>
    NotUnderFolder,

    /// <summary>
    /// The path leads to another machine, or to a device, through a link (<see cref="ProjectFilePaths.LeavesTheMachine"/>).
    /// </summary>
    AnotherMachine,

    /// <summary>
    /// The folder has no file of that path, in any letter case.
    /// </summary>
    NotFound,

    /// <summary>
    /// The folder has no file of that exact path, and more than one that differs from it only in letter case.
    /// </summary>
    SeveralInAnotherCase,
}

/// <summary>
/// Which of the paths a project's files name the platform opens: never one that leads to another machine, or to a device. Opening a project contacts no
/// machine that its files name.
/// </summary>
/// <remarks>
/// <para>
/// A <c>.rdproj</c> or a <c>.vbp</c> comes with the project, and may name any path. Whoever reads a path that a project's file names asks
/// <see cref="LeavesTheMachine"/> first, before any other call with it, <see cref="Path.GetFullPath(string)"/> included.
/// </para>
/// <para>
/// A path on a drive is the machine's, and so is a network drive the user mapped. A project the user opened from a share may list the files of that share.
/// </para>
/// <para>
/// The files a project is read from (its <c>.rdproj</c> or <c>.vbp</c>, the <c>.rdworkspace</c>, the workspace's <c>appsettings.json</c>) come with it too, and
/// may be links: whoever reads or writes one asks <see cref="ThrowIfRefused"/> first.
/// </para>
/// </remarks>
public static class ProjectFilePaths
{
    // the most links a path is followed through, as Windows has it: past it, the path opens nothing.
    private const int MostLinks = 63;

    private static readonly ResourceManager Messages = new("RDCore.SDK.Workspace.ProjectFilePathMessages", typeof(ProjectFilePaths).Assembly);

    /// <summary>
    /// Whether a path that a project's file names is refused: it leads to another machine or to a device, by its text or through a link.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A path that starts with two separators, in either form (<c>\\host\share</c>, <c>//host/share</c>, <c>\\.\</c>, <c>\\?\</c>), is refused by its text
    /// alone, and nothing is asked of the file system. One on the share that <paramref name="folder"/> is on is not refused.
    /// </para>
    /// <para>
    /// Any other path is refused when a file or folder on the way, from the project's folder on, is a link to such a path, directly or through other links.
    /// Each link is read for its target, in order, and what it points to is not opened. An absolute path outside the project's folder is not looked into. One
    /// relative to the current folder of a drive (<c>C:..\Util.bas</c>) is not absolute: it is followed from where that folder leads it.
    /// </para>
    /// </remarks>
    /// <param name="fileSystem">The file system the project is on.</param>
    /// <param name="folder">The absolute path of the folder the path is relative to: the project's.</param>
    /// <param name="path">The path, as the project's file writes it.</param>
    /// <returns><see langword="true"/> when the path is not to be opened, nor resolved.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static bool LeavesTheMachine(IFileSystem fileSystem, string folder, string path)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(path);
        if (IsElsewhere(path, folder))
        {
            return true;
        }

        var home = Location.Of(folder);
        // C:..\lnk\X.bas is resolved from the current folder, wherever the project is: a link on the way is looked for as for any path that is not absolute.
        var driveRelative = home.Root != "/" && IsDriveRelative(path);
        var listed = driveRelative ? DriveRelative(fileSystem, path) : home.To(path);
        var common = home.CommonWith(listed, WorkspacePaths.Comparison);
        if (Location.IsRooted(path) && !driveRelative && (common < home.Segments.Count || !string.Equals(home.Root, listed.Root, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var separator = folder.Contains('\\') ? '\\' : '/';
        var (root, at) = (listed.Root, listed.Segments.Take(common).ToList());
        var ahead = new Stack<string>(listed.Segments.Skip(common).Reverse());
        var links = 0;
        while (ahead.TryPop(out var segment))
        {
            if (segment == "..")
            {
                if (at.Count > 0)
                {
                    at.RemoveAt(at.Count - 1);
                }

                continue;
            }

            // a stream of a folder (lnk::$INDEX_ALLOCATION) is the folder.
            at.Add(segment.Split(':')[0]);
            var asked = new Location(root, at).ToString(separator);
            // Windows drops the spaces and periods that end a path, and keeps them in a name that a separator follows (but a single period): a name with
            // more after it is asked with its separator.
            if (separator == '\\' && ahead.Count > 0 && asked is [.., ' ' or '.'])
            {
                asked += separator;
            }

            if (TargetOf(fileSystem, asked) is not { } target)
            {
                continue;
            }

            if (++links > MostLinks || IsElsewhere(target, folder) || IsDevice(target))
            {
                return true;
            }

            // what is ahead is under the target, which a relative one names from the folder of the link.
            at.RemoveAt(at.Count - 1);
            if (Location.IsRooted(target))
            {
                root = Location.Of(target).Root is { Length: > 1 } own ? own : root;
                at.Clear();
            }

            foreach (var next in Location.Of(target).Segments.Reverse())
            {
                ahead.Push(next);
            }
        }

        return false;
    }

    /// <summary>
    /// The file that a file of a project names by its path under the project's folder, such as the picture of a form (<c>assets/icons/save.png</c>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The path is relative to the project's folder, with <c>/</c> or <c>\</c>. One that is not written so is refused by its text, the same on every platform,
    /// and nothing is asked of the file system: a path that starts with a separator (<c>/x.png</c>, <c>\\host\share\x.png</c>), that has a colon
    /// (<c>C:\x.png</c>, <c>https://host/x.png</c>), that has a <c>..</c>, or that names a device (<c>NUL.png</c>). A path through a link to another machine is
    /// refused as <see cref="LeavesTheMachine"/> refuses it.
    /// </para>
    /// <para>
    /// The file of the exact path is the one named. When there is none, it is the only file whose path differs from it in letter case alone, so a
    /// project made on Windows opens on a file system that has regard to case.
    /// </para>
    /// <para>
    /// The file is found, and not opened. A folder that cannot be read has no files.
    /// </para>
    /// </remarks>
    /// <param name="fileSystem">The file system the project is on.</param>
    /// <param name="folder">The absolute path of the project's folder.</param>
    /// <param name="path">The path, as the project's file writes it.</param>
    /// <param name="problem">Why there is no file to open; <see langword="null"/> when there is one. <see cref="MessageOf"/> says it to the user.</param>
    /// <returns>The absolute path of the file; <see langword="null"/> when there is none to open.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static string? FileOf(IFileSystem fileSystem, string folder, string path, out ProjectFilePathProblem? problem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(path);
        if (!IsUnderFolder(path))
        {
            problem = ProjectFilePathProblem.NotUnderFolder;
            return null;
        }

        var separator = folder.Contains('\\') ? '\\' : '/';
        var start = folder.TrimEnd('/', '\\') + separator;
        var names = path.Split('/', '\\').Where(name => name is not ("" or ".")).ToArray();
        var exact = string.Join(separator, names);
        problem = LeavesTheMachine(fileSystem, folder, exact) ? ProjectFilePathProblem.AnotherMachine : null;
        if (problem is not null || fileSystem.File.Exists(start + exact))
        {
            return problem is null ? start + exact : null;
        }

        // every path that is the same but for case, a name at a time: a link among them is asked about before anything is asked of where it leads.
        List<string> found = [string.Empty];
        for (var i = 0; i < names.Length; i++)
        {
            var isFile = i == names.Length - 1;
            var next = new List<string>();
            foreach (var entry in found.SelectMany(under => EntriesOf(fileSystem, start, under, names[i])))
            {
                if (LeavesTheMachine(fileSystem, folder, entry))
                {
                    problem = ProjectFilePathProblem.AnotherMachine;
                    return null;
                }

                if (isFile ? fileSystem.File.Exists(start + entry) : fileSystem.Directory.Exists(start + entry))
                {
                    next.Add(entry + (isFile ? string.Empty : separator));
                }
            }

            found = next;
        }

        problem = found.Count switch
        {
            0 => ProjectFilePathProblem.NotFound,
            1 => null,
            _ => ProjectFilePathProblem.SeveralInAnotherCase,
        };
        return problem is null ? start + found[0] : null;
    }

    /// <summary>
    /// Why there is no file to open at a path that a file of a project names, as the user is told it.
    /// </summary>
    /// <param name="problem">What <see cref="FileOf"/> found.</param>
    /// <param name="folder">The folder of the project.</param>
    /// <param name="path">The path, as the project's file writes it.</param>
    /// <param name="culture">The language of the reader; the current UI culture by default.</param>
    /// <returns>The message, which names the path and the folder.</returns>
    public static string MessageOf(ProjectFilePathProblem problem, string folder, string path, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        var name = problem switch
        {
            ProjectFilePathProblem.NotUnderFolder => "ProjectFile_NotUnderFolder",
            ProjectFilePathProblem.AnotherMachine => "ProjectFile_OwnFileLeavesTheMachine",
            ProjectFilePathProblem.SeveralInAnotherCase => "ProjectFile_SeveralInAnotherCase",
            _ => "ProjectFile_NotFound",
        };
        return string.Format(culture, Messages.GetString(name, culture) ?? "{0}: {1}", path, folder);
    }

    /// <summary>
    /// Whether the name of a project can name the files that are made of it: with an extension after it, it is one file, in the folder it is combined with.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A <c>.rdproj</c> or a <c>.vbp</c> may give a project any name, and a name that is a path (<c>\\host\share\App</c>, <c>..\App</c>, <c>C:App</c>) leads
    /// elsewhere than that folder. Whoever makes a path of a project's name asks this first, before any call with the path.
    /// </para>
    /// <para>
    /// The answer is the same on every platform, and is Windows' own: a name has no separator, no control character and none of <c>: * ? " &lt; &gt; |</c>, is
    /// not blank, <c>.</c> or <c>..</c>, and is not a device's (<c>CON</c>, <c>PRN</c>, <c>AUX</c>, <c>NUL</c>, <c>COM1</c> to <c>COM9</c>, <c>LPT1</c> to
    /// <c>LPT9</c>), which stays one with an extension (<c>NUL.Tools</c>). Spaces, periods, hyphens and accents are a name's like any other character.
    /// </para>
    /// </remarks>
    /// <param name="name">The name, as the project's file writes it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static bool NamesAFile(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && !name.Any(each => each < ' ' || "\\/:*?\"<>|".Contains(each))
            && !IsDeviceName(name.Split('.')[0].Trim());
    }

    /// <summary>
    /// A project with the files the platform opens: without the modules, the other files and the folders that <see cref="LeavesTheMachine"/> refuses.
    /// </summary>
    /// <remarks>
    /// This is the project to read the files of, and not the one to write: the project's file keeps what it lists.
    /// </remarks>
    /// <param name="fileSystem">The file system the project is on.</param>
    /// <param name="folder">The absolute path of the project's folder.</param>
    /// <param name="project">The project, as its file says it.</param>
    /// <returns><paramref name="project"/> itself when none of its files is refused.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static RDCoreProject WithoutRefused(IFileSystem fileSystem, string folder, RDCoreProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        bool IsOpened(string path) => !LeavesTheMachine(fileSystem, folder, path);
        return project.Modules.All(module => IsOpened(module.RelativeUri)) && project.OtherFiles.All(file => IsOpened(file.RelativeUri))
            && project.Folders.All(IsOpened)
            ? project
            : project with
            {
                Modules = [.. project.Modules.Where(module => IsOpened(module.RelativeUri))],
                OtherFiles = [.. project.OtherFiles.Where(file => IsOpened(file.RelativeUri))],
                Folders = [.. project.Folders.Where(IsOpened)],
            };
    }

    /// <summary>
    /// Why a file that a project lists is not loaded, as the user is told it: <see cref="LeavesTheMachine"/> refuses its path.
    /// </summary>
    /// <param name="folder">The folder of the project.</param>
    /// <param name="path">The path, as the project's file writes it.</param>
    /// <param name="culture">The language of the reader; the current UI culture by default.</param>
    public static string RefusalOf(string folder, string path, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        return string.Format(culture, Messages.GetString("ProjectFile_LeavesTheMachine", culture) ?? "{0}: {1}", path, folder);
    }

    /// <summary>
    /// Refuses a file a project is read from (its <c>.rdproj</c> or <c>.vbp</c>, the <c>.rdworkspace</c>, a settings file) when
    /// <see cref="LeavesTheMachine"/> refuses its path: it is not absent, and it is neither read nor written.
    /// </summary>
    /// <param name="fileSystem">The file system the project is on.</param>
    /// <param name="folder">The absolute path of the folder the file is in: the project's, or the workspace's.</param>
    /// <param name="file">The path of the file, absolute or relative to <paramref name="folder"/>.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ProjectFileRefusedException">The file leads to another machine, or to a device. The message names it.</exception>
    public static void ThrowIfRefused(IFileSystem fileSystem, string folder, string file)
    {
        if (LeavesTheMachine(fileSystem, folder, file))
        {
            var culture = CultureInfo.CurrentUICulture;
            throw new ProjectFileRefusedException(
                string.Format(culture, Messages.GetString("ProjectFile_OwnFileLeavesTheMachine", culture) ?? "{0}: {1}", file, folder));
        }
    }

    // whether a path is written as one of a file under the folder it is relative to: not rooted on any platform, with no colon (a drive, a stream, a URI's),
    // no NUL, no .. and no device's name. A name of periods and spaces alone is refused with the .. it may be read as.
    internal static bool IsUnderFolder(string path)
        => path.IndexOfAny([':', '\0']) < 0 && path is not ['/' or '\\', ..] && path.Split('/', '\\') is var names
            && names.Any(name => name is not ("" or "."))
            && names.All(name => name is "" or "." || (name.TrimEnd('.', ' ').Length > 0 && !IsDeviceName(name.Split('.')[0].Trim())));

    // the entries of a folder of the project that have this name in any letter case, as paths from the project's folder.
    private static List<string> EntriesOf(IFileSystem fileSystem, string start, string under, string name)
    {
        try
        {
            return [.. fileSystem.Directory.EnumerateFileSystemEntries(start + under).Select(entry => fileSystem.Path.GetFileName(entry))
                .Where(entry => string.Equals(entry, name, StringComparison.OrdinalIgnoreCase)).Select(entry => under + entry)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // whether the text of a path is of another machine or of a device: it starts with two separators, or with the \??\ of the NT namespace, and is not on the
    // share the folder is on.
    internal static bool IsElsewhere(string path, string? folder)
    {
        if (path is not (['/' or '\\', '/' or '\\', ..] or ['/' or '\\', '?', '?', '/' or '\\', ..]))
        {
            return false;
        }

        var share = ShareOf(path);
        return share is null || folder is null || !string.Equals(share, ShareOf(folder), StringComparison.OrdinalIgnoreCase);
    }

    // a path of the project written relative to its folder, with its .. (../Shared/Util.bas), worked out of the text of both; null when they are on two drives,
    // and for one relative to a drive's current folder, which the text does not say.
    internal static string? RelativeTo(string folder, string path)
    {
        var home = Location.Of(folder);
        var file = home.To(path);
        if (!string.Equals(home.Root, file.Root, StringComparison.OrdinalIgnoreCase) || (path.Contains(':') && !Location.IsRooted(path)) || IsDriveRelative(path))
        {
            return null;
        }

        var common = home.CommonWith(file, WorkspacePaths.Comparison);
        return string.Join('/', Enumerable.Repeat("..", home.Segments.Count - common).Concat(file.Segments.Skip(common)));
    }

    // C:Util.bas: relative to the current folder of the drive.
    private static bool IsDriveRelative(string path) => path is [_, ':', not ('/' or '\\'), ..] && char.IsAsciiLetter(path[0]);

    // the current folder is known when it is on that drive, and is the drive's root otherwise.
    private static Location DriveRelative(IFileSystem fileSystem, string path)
    {
        var current = Location.Of(fileSystem.Directory.GetCurrentDirectory());
        return (string.Equals(current.Root, path[..2], StringComparison.OrdinalIgnoreCase) ? current : new Location(path[..2], [])).To(path[2..]);
    }

    // \\host\share; null for a path of no share, and for a device's: \\.\ and \\?\ name no host.
    private static string? ShareOf(string path)
        => path is ['/' or '\\', '/' or '\\', ..] && path[2..].Split('/', '\\') is [{ Length: > 0 } host, { Length: > 0 } share, ..] && host is not ("." or "?")
            ? $@"\\{host}\{share}"
            : null;

    // the target of a link: null for what is no link, or is not there. The link is read, never followed.
    private static string? TargetOf(IFileSystem fileSystem, string path)
    {
        try
        {
            var info = fileSystem.FileInfo.New(path);
            return info.Attributes.HasFlag(FileAttributes.ReparsePoint) ? info.LinkTarget : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    // a device has its name in every folder and with any extension; the digits of COM and LPT may be superscript.
    private static bool IsDeviceName(string name)
        => name.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL"
            or ['C', 'O', 'M', (>= '1' and <= '9') or '\u00B9' or '\u00B2' or '\u00B3'] or ['L', 'P', 'T', (>= '1' and <= '9') or '\u00B9' or '\u00B2' or '\u00B3'];

    // a link's target may be a name of the NT namespace that reads as a relative path.
    private static bool IsDevice(string target)
        => target.Split('/', '\\').SkipWhile(segment => segment.Equals("Global", StringComparison.OrdinalIgnoreCase)).FirstOrDefault() is { } first
            && (first.Equals("UNC", StringComparison.OrdinalIgnoreCase) || first.Equals("GLOBALROOT", StringComparison.OrdinalIgnoreCase));

    // a path by its text: a drive (C:), a share (\\host\share) or a Unix root (/), and the names from there, with no . among them.
    private sealed record class Location(string Root, IReadOnlyList<string> Segments)
    {
        public static bool IsRooted(string path) => path is ['/' or '\\', ..] or [_, ':', ..] && (path[0] is '/' or '\\' || char.IsAsciiLetter(path[0]));

        public static Location Of(string path)
        {
            var segments = path.Split('/', '\\').Where(segment => segment.Length > 0 && segment != ".").ToList();
            if (path is ['/' or '\\', '/' or '\\', ..])
            {
                // \\?\UNC\host\share is a share too, and .Split leaves the . of \\.\ out of the names.
                var names = path[2..].Split('/', '\\');
                var length = names is ["." or "?", var kind, ..] && kind.Equals("UNC", StringComparison.OrdinalIgnoreCase) ? 4 : 2;
                return new Location(@"\\" + string.Join('\\', names.Take(length)), [.. names.Skip(length).Where(name => name.Length > 0 && name != ".")]);
            }

            return !IsRooted(path) ? new Location(string.Empty, segments)
                : path[0] is '/' or '\\' ? new Location("/", segments)
                : new Location(path[..2], [.. path[2..].Split('/', '\\').Where(segment => segment.Length > 0 && segment != ".")]);
        }

        // where a path leads from this folder, with its .. resolved: it climbs no higher than the root, and one that names no drive is on this one's.
        public Location To(string path)
        {
            var to = Of(path);
            var resolved = IsRooted(path) ? [] : Segments.ToList();
            foreach (var segment in to.Segments)
            {
                if (segment != "..")
                {
                    resolved.Add(segment);
                }
                else if (resolved.Count > 0)
                {
                    resolved.RemoveAt(resolved.Count - 1);
                }
            }

            return new Location(to.Root.Length > 1 ? to.Root : Root, resolved);
        }

        // how many names, from the root, the two have in common; none on two drives.
        public int CommonWith(Location other, StringComparison comparison)
            => string.Equals(Root, other.Root, StringComparison.OrdinalIgnoreCase)
                ? Segments.Zip(other.Segments).TakeWhile(pair => string.Equals(pair.First, pair.Second, comparison)).Count()
                : 0;

        public string ToString(char separator)
            => (Root == "/" ? string.Empty : Root) + (Root.Length > 0 ? separator : string.Empty) + string.Join(separator, Segments);
    }
}
