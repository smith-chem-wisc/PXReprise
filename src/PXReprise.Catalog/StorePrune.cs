using System.Globalization;
using System.Text;
using DuckDB.NET.Data;
using PXReprise.Bundle;

namespace PXReprise.Catalog;

/// <summary>One folder of a store that a prune deletes.</summary>
/// <param name="Kind"><c>bundle</c>, or <c>run</c> for an engine's.</param>
/// <param name="Folder">The folder, under the store, with <c>/</c> between its parts.</param>
/// <param name="Why">Why nothing needs it any more.</param>
/// <param name="WrittenUtc">When its record says it was written. A folder written again after it was listed is not deleted.</param>
public sealed record PruneItem(string Kind, string Folder, string Why, string WrittenUtc, long Files, long Bytes);

/// <summary>A folder a prune did not delete, though nothing needs it, and why.</summary>
public sealed record PruneLeft(string Folder, string Why);

/// <summary>What a prune of a store deletes, and how many bundles it keeps for which reason.</summary>
/// <param name="Catalogs">The catalog files that were read to learn what is needed.</param>
/// <param name="Read">Bundles that a catalog reads.</param>
/// <param name="DatasetUnread">Bundles of a dataset that no catalog reads: excluded, split or held, and kept so that undoing
/// that needs no re-ingest.</param>
/// <param name="Newer">Bundles newer than any that a catalog reads, such as one ingested since the last publish.</param>
public sealed record PrunePlan(
    string Store, IReadOnlyList<string> Catalogs, IReadOnlyList<PruneItem> Items, IReadOnlyList<PruneLeft> Left, int Read, int DatasetUnread, int Newer);

/// <summary>What <see cref="StorePrune.Delete"/> did.</summary>
/// <param name="Records">The folder holding the list of what was deleted, and each deleted folder's own record.</param>
public sealed record PruneResult(string Records, IReadOnlyList<PruneItem> Deleted, IReadOnlyList<PruneLeft> Left);

/// <summary>Deletes what a store holds that no catalog needs (aging DATAREPO-93): bundles replaced by a newer bundle of the same
/// dataset, and the runs of an engine that no build serves.</summary>
/// <remarks>
/// <para><b>Not being read is not enough to go.</b> A bundle ingested since the last publish is read by no catalog yet. So a
/// bundle goes only when it is older than one of its dataset that a catalog reads. A dataset that no catalog reads keeps
/// all of its bundles.</para>
/// <para>What is read comes from the catalogs themselves: every catalog file in the folders given, since each can still be
/// served. One that cannot be opened stops the prune, because what it reads is then not known.</para>
/// <para>A folder is first moved aside, into <see cref="PrunedDir"/>, and then emptied. The move is one rename, which Windows
/// refuses while any file in the folder is open, so a folder in use is left whole. Its record (<c>bundle.json</c>,
/// <c>run.json</c>) stays behind, so what was deleted can always be said.</para>
/// </remarks>
public static class StorePrune
{
    /// <summary>Where the records of deleted folders stay. Its underscore keeps it out of the dataset namespace, as
    /// <c>_engine</c>'s does.</summary>
    public const string PrunedDir = "_pruned";

    /// <summary>The list of what one prune set out to delete, written before anything is.</summary>
    public const string ListName = "pruned.tsv";

    /// <summary>The files a deleted folder leaves behind.</summary>
    private static readonly IReadOnlyList<string> Kept = [BundleWriter.ManifestName, Runner.RunRecord, ListName];

    /// <summary>What a prune of <paramref name="store"/> would delete. Nothing is changed.</summary>
    /// <param name="catalogFolders">Every catalog folder that serves the store.</param>
    /// <exception cref="CatalogException">The store or a catalog folder is not there; a folder holds no catalog, or one being
    /// built, or one that cannot be read; or a catalog reads a bundle that the store does not hold.</exception>
    public static PrunePlan Plan(string store, IReadOnlyList<string> catalogFolders)
    {
        store = Path.TrimEndingDirectorySeparator(Path.GetFullPath(store));
        if (!Directory.Exists(store)) throw new CatalogException($"no store at {store}");
        if (catalogFolders.Count == 0) throw new CatalogException("a prune needs the catalog folder that serves the store: what its catalogs read is what stays");
        var catalogs = catalogFolders.SelectMany(CatalogsIn).ToList();
        var bundles = new HashSet<(string Dataset, string Bundle)>();
        var runs = new HashSet<(string Engine, string Run)>();
        foreach (var catalog in catalogs)
        {
            foreach (var (dataset, bundle) in Pairs(catalog, "SELECT dataset_id, bundle_id FROM catalog_bundles"))
            {
                if (!File.Exists(Path.Combine(store, dataset, bundle, BundleWriter.ManifestName)))
                    throw new CatalogException($"{catalog} reads bundle {dataset}/{bundle}, which is not in {store}. Either this is not the store it "
                        + "serves, or the bundle was removed: nothing is deleted until that catalog is gone or its bundle is back.");
                bundles.Add((dataset, bundle));
            }
            runs.UnionWith(Pairs(catalog, "SELECT engine, artefact_id FROM catalog_engine_artefacts"));
        }

        var items = new List<PruneItem>();
        var left = new List<PruneLeft>();
        void Add(string kind, string folder, string why, string written)
        {
            if (Measure(store, folder) is { } size) items.Add(new PruneItem(kind, folder, why, written, size.Files, size.Bytes));
            else left.Add(new PruneLeft(folder, "it holds a link to another folder, which is not followed"));
        }

        int read = 0, datasetUnread = 0, newer = 0;
        foreach (var dataset in Folders(store).Where(d => !d.StartsWith('_') && !d.StartsWith('.')))
        {
            var all = CatalogBuilder.DiscoverBundles(store, dataset);  // oldest first
            bool IsRead(BundleRef b) => bundles.Contains((b.DatasetId, b.BundleId));
            var newest = all.FindLastIndex(IsRead);
            for (var i = 0; i < all.Count; i++)
            {
                var bundle = all[i];
                if (IsRead(bundle)) read++;
                else if (newest < 0) datasetUnread++;
                else if (i > newest) newer++;
                else if (dataset != bundle.DatasetId || Path.GetFileName(bundle.Path) != bundle.BundleId)
                    left.Add(new PruneLeft($"{dataset}/{Path.GetFileName(bundle.Path)}", $"its {BundleWriter.ManifestName} names it {bundle.DatasetId}/{bundle.BundleId}"));
                else Add("bundle", $"{dataset}/{bundle.BundleId}", $"replaced by {all[newest].BundleId}", bundle.WrittenUtc);
            }
        }
        foreach (var run in Runner.RetiredEngines.SelectMany(engine => Runner.DiscoverArtefacts(store, engine)))
            if (!runs.Contains((run.Engine, run.ArtefactId)))
                Add("run", $"{Runner.EngineDir}/{run.Engine}/{Path.GetFileName(run.Path)}", "no build serves this engine's runs", WrittenUtc(run.Path));
        return new PrunePlan(store, catalogs, items, left, read, datasetUnread, newer);
    }

    /// <summary>Deletes what <paramref name="plan"/> lists.</summary>
    /// <param name="now">When, which names the folder of this prune's records.</param>
    /// <exception cref="CatalogException"><see cref="PrunedDir"/> is a link to another folder, whose files are not this store's to delete.</exception>
    public static PruneResult Delete(PrunePlan plan, DateTimeOffset now)
    {
        var pruned = Path.Combine(plan.Store, PrunedDir);
        if (IsLink(new DirectoryInfo(pruned))) throw new CatalogException($"{pruned} is a link to another folder, and nothing is deleted through one");
        var records = Path.Combine(pruned, now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(records);
        File.WriteAllText(Path.Combine(records, ListName), List(plan.Items), new UTF8Encoding(false));

        var deleted = new List<PruneItem>();
        var left = new List<PruneLeft>(plan.Left);
        foreach (var item in plan.Items)
        {
            var from = Path.Combine(plan.Store, item.Folder);
            var to = Path.Combine(records, item.Folder);
            try
            {
                if (WrittenUtc(from) != item.WrittenUtc)
                {
                    left.Add(new PruneLeft(item.Folder, "it was written again after it was listed"));
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                Directory.Move(from, to);
                deleted.Add(item);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CatalogException)
            {
                left.Add(new PruneLeft(item.Folder, $"it could not be moved aside, so something may be using it: {e.Message}"));
            }
        }
        if (Empty(pruned) is var stuck and > 0)
            left.Add(new PruneLeft(PrunedDir, $"{stuck} file(s) moved there could not be deleted; the next prune tries again"));
        return new PruneResult(records, deleted, left);
    }

    /// <summary>The catalog files of one catalog folder.</summary>
    private static IEnumerable<string> CatalogsIn(string folder)
    {
        if (!Directory.Exists(folder)) throw new CatalogException($"no catalog folder at {folder}");
        CatalogPointer.Resolve(folder);  // refuses a folder that nothing was built into
        if (Directory.EnumerateFiles(folder, ".catalog-*").FirstOrDefault() is { } staged)
            throw new CatalogException($"{folder} holds {Path.GetFileName(staged)}: a catalog is being built there, or a build was stopped. Wait for it. "
                + "If no build is running, the next one clears it.");
        return Directory.EnumerateFiles(Path.GetFullPath(folder), "catalog-*.duckdb").Order(StringComparer.Ordinal);
    }

    private static List<(string, string)> Pairs(string catalog, string sql)
    {
        try
        {
            using var con = CatalogBuilder.Open(catalog, readOnly: true);
            return CatalogBuilder.Query(con, sql).Select(r => ((string)r[0]!, (string)r[1]!)).ToList();
        }
        catch (DuckDBException e)
        {
            throw new CatalogException($"{catalog} cannot be read, so what it needs is not known, and nothing is deleted: {e.Message}");
        }
    }

    /// <summary>The names of the folders in <paramref name="root"/>, a link to another folder left out.</summary>
    private static IEnumerable<string> Folders(string root) =>
        new DirectoryInfo(root).EnumerateDirectories().Where(d => !IsLink(d))
            .Select(d => d.Name).Order(StringComparer.Ordinal);

    private static bool IsLink(DirectoryInfo folder) => folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>How many files a folder of the store holds and their bytes, or null when a link to another folder is on the way to it
    /// or in it.</summary>
    private static (long Files, long Bytes)? Measure(string store, string folder)
    {
        var top = new DirectoryInfo(Path.Combine(store, folder));
        for (var up = top.Parent; up is not null && up.FullName.Length > store.Length; up = up.Parent)
            if (IsLink(up)) return null;

        long files = 0, bytes = 0;
        var folders = new Stack<DirectoryInfo>([top]);
        while (folders.TryPop(out var next))
        {
            if (IsLink(next)) return null;
            foreach (var file in next.EnumerateFiles())
            {
                files++;
                bytes += file.Length;
            }
            foreach (var inner in next.EnumerateDirectories()) folders.Push(inner);
        }
        return (files, bytes);
    }

    /// <summary>When a bundle's or a run's record says it was written, as it stands on disk now.</summary>
    private static string WrittenUtc(string folder)
    {
        var record = Path.Combine(folder, BundleWriter.ManifestName);
        if (!File.Exists(record)) record = Path.Combine(folder, Runner.RunRecord);
        return Ingest.Sources.SourcesPy.Str(Ingest.Sources.SourcesPy.Get(CatalogBuilder.ReadJsonObject(record), "written_utc", ""));
    }

    private static string List(IReadOnlyList<PruneItem> items)
    {
        var text = new StringBuilder("kind\tfolder\twhy\twritten_utc\tfiles\tbytes\n");
        foreach (var i in items)
            text.Append(CultureInfo.InvariantCulture, $"{i.Kind}\t{i.Folder}\t{i.Why}\t{i.WrittenUtc}\t{i.Files}\t{i.Bytes}\n");
        return text.ToString();
    }

    /// <summary>Deletes every file moved aside but the records, and the folders that leaves empty. It finishes an earlier prune that
    /// was stopped, too.</summary>
    /// <returns>How many files could not be deleted.</returns>
    private static int Empty(string pruned)
    {
        var stuck = 0;
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(pruned, "*", all).ToList())
        {
            if (Kept.Contains(Path.GetFileName(file))) continue;
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                stuck++;
            }
        }
        foreach (var folder in Directory.EnumerateDirectories(pruned, "*", all).OrderByDescending(d => d.Length).ToList())
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        return stuck;
    }
}
