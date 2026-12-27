using System.Text.Json.Nodes;
using PXReprise.Cli;
using PXReprise.Config;
using PXReprise.Discovery;
using PXReprise.Fetch;
using UsefulProteomicsDatabases;

namespace PXReprise.Batch;

/// <summary>
/// The MassIVE source, part 4b, and jPOST's: a queued deposit that PRIDE has no record of and ProteomeXchange says one of them hosts. It takes
/// the same path as a PRIDE deposit (<see cref="ProbeAsync"/>); this file holds what is asked of that repository instead: the
/// record the screen reads, the file list, the organisms, the deposited SDRF and the fetch (<see cref="MassiveFetch"/>).
/// Decisions 0150 and 0159.
/// </summary>
public sealed partial class BatchRunner
{
    /// <summary>MassIVE's records and files; tests replace it.</summary>
    internal IMassiveFiles Massive { get; init; } = new MassiveFiles();

    /// <summary>jPOST's records and files; tests replace it.</summary>
    internal IMassiveFiles JPost { get; init; } = new JPostFiles();

    private IMassiveFiles FilesOf(RepositoryHost host) => host == RepositoryHost.JPost ? JPost : Massive;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, MassiveDataset> _massiveRecords = new(StringComparer.Ordinal);

    /// <summary>The repository <paramref name="acc"/>'s files are asked of, or null for PRIDE. Kept in the state, so a restart, and a
    /// machine that takes in a worker's pass, know it without asking ProteomeXchange again.</summary>
    private RepositoryHost? HostOf(string acc) => HostOf(Entry(acc));

    private static RepositoryHost? HostOf(JsonObject? entry) => RepositoryHost.Named(entry?["hosting_repository"]?.GetValue<string>());

    /// <summary>The repository <paramref name="acc"/> is fetched from, for the log.</summary>
    private string Host(string acc) => HostOf(acc)?.Name ?? "PRIDE";

    /// <summary>
    /// The screen of a deposit <paramref name="host"/> hosts: the words its record and file list give, or null when it is settled (no design
    /// SDRF, no <c>.raw</c> run) or the repository could not be asked, which leaves it for the next pass. The record says little of the
    /// samples, so an SDRF comes before any search (the maintainer, 2026-11-29), and before the repository is asked anything; the
    /// SDRF's arrival gives the deposit one more look (<see cref="DesignStamp"/>).
    /// </summary>
    private async Task<DepositWords?> ScreenHostedAsync(QueueEntry e, RepositoryHost host, CancellationToken ct)
    {
        string acc = e.Accession;
        Record(acc, ("hosting_repository", host.Name));
        if (_q.Designs?.For(acc) is not { } design || !File.Exists(design))
            return Park(host.DesignStatus, $"{host.Name} hosts it, and the question has no design SDRF for it; a deposit from {host.Name} is searched only with one");
        MassiveDataset? record;
        IReadOnlyList<MassiveFile> listing;
        try
        {
            record = await MassiveRecordAsync(acc, ct).ConfigureAwait(false);
            listing = record is null ? [] : await FilesOf(host).ListFilesAsync(SearchKey.Accession(acc), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (Envelope.IsUnavailable(ex)) { Log($"{acc} screen: {host.Name} unavailable ({ex.Message}); retry next pass"); return null; }
        if (record is null)
        {
            Log($"{acc} screen: ProteomeXchange names {host.Name} as its host, but {host.Name} has no record of it; retry next pass");
            return null;
        }
        var (runs, others) = MassiveFetch.Runs(listing, ".raw");
        string notRaw = others.Count == 0 ? "" : $"{others.Count} run(s) that are not single .raw files ({MassiveFetch.Kinds(others)})";
        if (runs.Count == 0)
            return Park(host.FormatStatus, $"{host.Name} ({record.MassiveAccession}) holds no .raw run: {(notRaw.Length > 0 ? notRaw : "its list names no run")}");
        Log($"{acc} screen: hosted by {host.Name} ({record.MassiveAccession}); {runs.Count} raw file(s)" + (notRaw.Length > 0 ? $"; not fetched: {notRaw}" : ""));
        return DepositWords.From(record, listing.Select(f => f.FileName));

        DepositWords? Park(string status, string why)
        {
            Log($"{acc} SCREENED OUT ({status}): {why}");
            Record(acc, ("status", status), ("detail", why), ("design_stamp", DesignStamp(acc)));
            var xr = new ExperimentRecord(acc);
            xr.Species(e.Organism, "queue");
            Experiment(acc, xr, status, why);
            return null;
        }
    }

    private async Task<MassiveDataset?> MassiveRecordAsync(string acc, CancellationToken ct)
    {
        string deposit = SearchKey.Accession(acc);
        if (_massiveRecords.TryGetValue(deposit, out var known)) return known;
        var record = await FilesOf(HostOf(acc) ?? RepositoryHost.Massive).TryGetDatasetAsync(deposit, ct).ConfigureAwait(false);
        if (record is not null) _massiveRecords[deposit] = record;
        return record;
    }

    /// <summary>
    /// Why the species of a deposit from another repository than PRIDE stop it, or null: its record names a species other than
    /// the one it is queued as. By NCBI taxon, which the record gives and its names do not settle. Stricter than PRIDE's check, because a person queued it:
    /// a deposit queued as the wrong species is caught too. A record that names no species decides nothing.
    /// </summary>
    internal static string? MassiveOrganismPark(MassiveDataset record, string organism, int? taxon, string repository = "MassIVE")
    {
        string queued = taxon?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var stated = record.Species ?? [];
        if (stated.All(s => s.TaxId == queued)) return null;
        return $"{repository}'s record names " + string.Join("; ", stated.Select(s => $"{s.ScientificName ?? s.CommonName ?? "a species"} (taxon {s.TaxId ?? "not given"})"))
               + $", and every run would be searched as {organism} (taxon {queued})";
    }

    /// <summary>The deposit's files, from the repository that hosts it.</summary>
    private async Task<List<PrideArchiveFile>> ListFilesAsync(string acc, CancellationToken ct) =>
        HostOf(acc) is { } host ? MassiveArchiveFile.From(await FilesOf(host).ListFilesAsync(SearchKey.Accession(acc), ct).ConfigureAwait(false), host)
            : await _files.ListFilesAsync(acc, ct).ConfigureAwait(false);

    /// <summary>One small file of the deposit (its SDRF), from the repository that hosts it.</summary>
    private Task<string> DownloadAsync(PrideArchiveFile file, string dir, CancellationToken ct) =>
        file is MassiveArchiveFile m ? MassiveFetch.DownloadOneAsync(FilesOf(m.Host), m.Source, dir, ct) : _files.DownloadAsync(file, dir, ct);

    /// <summary>The fetch, from the repository that hosts the deposit; both write the same folders and records.</summary>
    private Task<JsonObject> FetchAsync(FetchRequest request, CancellationToken ct, Action<string> log) =>
        HostOf(request.Accession) is { } host ? MassiveFetch.RunAsync(request, FilesOf(host), ct, log, host) : FetchStage.RunAsync(request, _files, ct, log);

    /// <summary>Another repository's file in the shape the batch reads a deposit's file list in: its name and its exact size.</summary>
    private sealed class MassiveArchiveFile : PrideArchiveFile
    {
        public required MassiveFile Source { get; init; }
        public required RepositoryHost Host { get; init; }

        /// <summary>The runs a fetch takes, and every file that is no <c>.raw</c>. A <c>.raw</c> the fetch does not take is left
        /// out, so the batch never counts it as one of the deposit's raw files.</summary>
        public static List<PrideArchiveFile> From(IReadOnlyList<MassiveFile> listing, RepositoryHost host) =>
            MassiveFetch.Runs(listing, ".raw").Fetchable.Concat(listing.Where(f => !f.FileName.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)))
                .Select(PrideArchiveFile (f) => new MassiveArchiveFile { Source = f, Host = host, FileName = f.FileName, FileSizeBytes = f.SizeBytes ?? 0 }).ToList();
    }
}
