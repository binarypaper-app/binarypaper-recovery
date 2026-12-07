// Copyright 2026 BinaryPaper
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace BinaryPaper.Recovery;

/// <summary>What was written.</summary>
/// <param name="Files">Paths written, relative to <paramref name="Directory"/>, '/'-separated.</param>
/// <param name="Renamed">Entries written under a different name because a sibling with the same
/// name already existed when compared the way common file systems compare names (Unicode NFC,
/// ignoring case). Empty when nothing was renamed.</param>
public sealed record PublishedOutput(string Directory, IReadOnlyList<string> Files, IReadOnlyList<RenamedOutput>? Renamed = null)
{
    public IReadOnlyList<RenamedOutput> RenamedEntries => Renamed ?? [];
}

/// <summary>An entry written under an adapted name: <paramref name="Original"/> is the path the
/// backup declares, <paramref name="Written"/> the path on disk.</summary>
public sealed record RenamedOutput(string Original, string Written);

/// <summary>
/// Writes restored content to disk. SPEC.md security considerations section 5.
/// </summary>
/// <remarks>
/// <para>Two rules drive the design. Nothing is published until every earlier stage has passed, and
/// a failure leaves no directory that looks like a successful recovery — because a user who sees
/// output may throw the paper away, and half-written output is worse than a clean failure.</para>
///
/// <para>Content is therefore staged in a sibling temporary directory and moved into place only
/// once every byte is written.</para>
/// </remarks>
public static class OutputPublisher
{
    public static PublishedOutput Publish(RestoredContent content, string destination, bool overwrite)
    {
        string full = Path.GetFullPath(destination);

        if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any() && !overwrite)
        {
            throw new RecoveryException(RecoveryErrorCategory.OutputUnsafeDestination, RecoveryStage.Output,
                $"'{full}' already exists and is not empty. Choose an empty or new directory, or pass "
                + "--overwrite if you intend to replace its contents.");
        }

        if (File.Exists(full))
        {
            throw new RecoveryException(RecoveryErrorCategory.OutputUnsafeDestination, RecoveryStage.Output,
                $"'{full}' is a file, not a directory.");
        }

        string staging = full + ".partial-" + Guid.NewGuid().ToString("n")[..8];

        try
        {
            Directory.CreateDirectory(staging);
            (List<string> written, List<RenamedOutput> renamed) = WriteContent(content, staging);

            if (Directory.Exists(full) && overwrite)
            {
                Directory.Delete(full, recursive: true);
            }

            Directory.Move(staging, full);
            return new PublishedOutput(full, written, renamed);
        }
        catch (RecoveryException)
        {
            TryRemove(staging);
            throw;
        }
        catch (Exception ex)
        {
            TryRemove(staging);
            throw new RecoveryException(RecoveryErrorCategory.IoFailed, RecoveryStage.Output,
                $"Could not write recovered content to '{full}': {ex.Message}");
        }
    }

    /// <summary>The folder that holds the files of a backup with files and a note.</summary>
    public const string FilesFolderName = "files";

    /// <summary>The file that holds the note of a backup with files and a note.</summary>
    public const string NoteFileName = "note.txt";

    private const string SummaryFileName = "RECOVERED.txt";

    private static (List<string> Written, List<RenamedOutput> Renamed) WriteContent(RestoredContent content, string staging)
    {
        var written = new List<string>();
        var renamed = new List<RenamedOutput>();
        var root = new NameNode();

        if (content.HasFilesAndNote)
        {
            // Files and a note: the note beside a folder holding the files component. Keeping
            // the two apart means a user file that happens to be called note.txt is never
            // confused with, or renamed because of, the backup's own note.
            root.Reserve(NoteFileName);
            NameNode files = root.ChildFolder(FilesFolderName, FilesFolderName, out _);
            WriteFile(staging, NoteFileName, Encoding.UTF8.GetBytes(content.TextNote ?? string.Empty));
            written.Add(NoteFileName);
            WriteEntries(content.Entries, files, FilesFolderName + "/", staging, written, renamed);
        }
        else
        {
            WriteEntries(content.Entries, root, string.Empty, staging, written, renamed);
        }

        // A short sidecar naming the payload, so a recovered directory is self-describing years
        // later. The display name is untrusted text and is never used as a path. It never
        // replaces a recovered file of the same name.
        string summaryName = root.ClaimFile(SummaryFileName);
        var summary = new StringBuilder();
        summary.Append("BinaryPaper recovered content\n");
        summary.Append($"kind: {content.Kind}\n");
        summary.Append($"display name: {content.DisplayName}\n");
        summary.Append($"entries: {content.Entries.Count}\n");
        if (content.HasFilesAndNote)
        {
            summary.Append($"manifest version: {content.ManifestVersion}\n");
            summary.Append($"note: {NoteFileName}\n");
            summary.Append($"files: {FilesFolderName}/\n");
        }

        foreach (RenamedOutput rename in renamed)
        {
            summary.Append($"renamed: {rename.Original} -> {rename.Written}\n");
        }

        File.WriteAllText(Path.Combine(staging, summaryName), summary.ToString(), new UTF8Encoding(false));
        written.Add(summaryName);

        return (written, renamed);
    }

    private static void WriteEntries(
        IReadOnlyList<PayloadEntry> entries,
        NameNode root,
        string prefix,
        string staging,
        List<string> written,
        List<RenamedOutput> renamed)
    {
        foreach (PayloadEntry entry in entries)
        {
            string[] segments = entry.Path.Split('/');
            NameNode folder = root;
            var adapted = new string[segments.Length];
            bool changed = false;

            for (int i = 0; i < segments.Length - 1; i++)
            {
                folder = folder.ChildFolder(segments[i], segments[i], out adapted[i]);
                changed |= adapted[i] != segments[i];
            }

            adapted[^1] = folder.ClaimFile(segments[^1]);
            changed |= adapted[^1] != segments[^1];

            string relative = prefix + string.Join('/', adapted);
            WriteFile(staging, relative, entry.Bytes);
            written.Add(relative);
            if (changed)
            {
                renamed.Add(new RenamedOutput(prefix + entry.Path, relative));
            }
        }
    }

    private static void WriteFile(string staging, string relative, byte[] bytes)
    {
        // The path was validated at parse time, but the containment check is repeated here
        // against the resolved destination. A path check that lives only in the parser is one
        // refactor away from being bypassed, and the cost of repeating it is nothing.
        string target = Path.GetFullPath(Path.Combine(staging, relative));
        string root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;

        if (!target.StartsWith(root, StringComparison.Ordinal))
        {
            throw new RecoveryException(RecoveryErrorCategory.OutputUnsafeDestination, RecoveryStage.Output,
                $"Payload entry '{relative}' resolves outside the output directory.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        // CreateNew: the name plan below guarantees a free name, so an existing file here means
        // the plan and the file system disagree. Failing beats silently replacing recovered data.
        using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
        stream.Write(bytes);
    }

    /// <summary>
    /// The names already used in one output folder, compared the way case-insensitive and
    /// normalizing file systems compare them.
    /// </summary>
    /// <remarks>
    /// A backup may legitimately hold <c>README.txt</c> and <c>Readme.txt</c>, or the composed
    /// and decomposed spellings of <c>naïve.txt</c>: they are different names where they were
    /// made. Written as-is to a file system that treats them as one, the second would replace the
    /// first. A clashing name instead gets a <c> (2)</c>, <c> (3)</c>… suffix, before the last
    /// extension of a file and after the name of a folder, and is reported.
    /// </remarks>
    private sealed class NameNode
    {
        private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (NameNode Node, string Name)> _folders = new(StringComparer.Ordinal);

        public void Reserve(string name) => _used.Add(Key(name));

        public NameNode ChildFolder(string original, string preferred, out string assigned)
        {
            if (_folders.TryGetValue(original, out (NameNode Node, string Name) existing))
            {
                assigned = existing.Name;
                return existing.Node;
            }

            assigned = Claim(preferred, isFile: false);
            var node = new NameNode();
            _folders[original] = (node, assigned);
            return node;
        }

        public string ClaimFile(string name) => Claim(name, isFile: true);

        private string Claim(string name, bool isFile)
        {
            if (_used.Add(Key(name)))
            {
                return name;
            }

            int dot = isFile ? name.LastIndexOf('.') : -1;
            string stem = dot > 0 ? name[..dot] : name;
            string extension = dot > 0 ? name[dot..] : string.Empty;
            for (int n = 2; ; n++)
            {
                string candidate = $"{stem} ({n}){extension}";
                if (_used.Add(Key(candidate)))
                {
                    return candidate;
                }
            }
        }

        private static string Key(string name) => name.Normalize(NormalizationForm.FormC);
    }

    private static void TryRemove(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch
        {
            // Best effort. The staging directory is named .partial-* precisely so that a leftover is
            // obviously not a successful recovery if it cannot be removed.
        }
    }
}
