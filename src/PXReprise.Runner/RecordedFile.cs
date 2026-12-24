using PXReprise.Bundle;

namespace PXReprise.Runner;

/// <summary>A file that a bundle recorded, checked before an engine reads it.</summary>
internal static class RecordedFile
{
    /// <summary>What the operator puts between a run folder's name and the time when a new search replaces it.</summary>
    private const string Superseded = ".superseded-";

    /// <summary>The file is on disk and hashes to what the bundle recorded.</summary>
    /// <exception cref="RunnerException">It is not, saying so when the file is in a run folder that a new search replaced.</exception>
    public static void Require(string path, string recorded, string what, string whose)
    {
        var actual = File.Exists(path) ? BundleWriter.Sha256File(path) : null;
        if (actual == recorded) return;
        if (InSupersededFolder(path, recorded) is { } kept)
            throw new RunnerException(
                $"{path} ({what} of {whose}) {(actual is null ? "is not on disk" : $"now hashes to {actual}")}, because its run folder was superseded: the file "
                + $"the bundle recorded is at {kept}. The dataset is being searched again, or has been. Ingest the new search when it is done, and run this on that bundle.");
        throw new RunnerException(actual is null
            ? $"{path} ({what} of {whose}) is not on disk. The runner fetches nothing: restore the file the bundle recorded."
            : $"{path} now hashes to {actual}, and {whose} recorded {recorded}. It is not the file the search read, so "
              + "annotating it would describe some other search.");
    }

    /// <summary>The recorded file, by its hash, in a folder beside one of its own parents that is named <c>&lt;parent&gt;.superseded-*</c>;
    /// null when there is none.</summary>
    private static string? InSupersededFolder(string path, string recorded)
    {
        var full = Path.GetFullPath(path);
        for (var folder = Path.GetDirectoryName(full); Path.GetDirectoryName(folder) is { } parent; folder = parent)
        {
            if (!Directory.Exists(parent)) continue;
            foreach (var old in Directory.EnumerateDirectories(parent, Path.GetFileName(folder) + Superseded + "*").Order(StringComparer.Ordinal))
            {
                var file = Path.Combine(old, Path.GetRelativePath(folder!, full));
                if (File.Exists(file) && BundleWriter.Sha256File(file) == recorded) return file;
            }
        }
        return null;
    }
}
