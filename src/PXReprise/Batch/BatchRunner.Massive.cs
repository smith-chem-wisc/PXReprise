using System.Text.Json.Nodes;
using PXReprise.Cli;
using PXReprise.Config;
using PXReprise.Discovery;
using PXReprise.Fetch;
using UsefulProteomicsDatabases;

namespace PXReprise.Batch;

/// <summary>
/// The MassIVE source, part 4b: a queued deposit that PRIDE has no record of and ProteomeXchange says MassIVE hosts. It takes
/// the same path as a PRIDE deposit (<see cref="ProbeAsync"/>); this file holds what is asked of MassIVE instead: the
/// record the screen reads, the file list, the organisms, the deposited SDRF and the fetch (<see cref="MassiveFetch"/>).
/// Decision 0150.
/// </summary>
public sealed partial class BatchRunner
{
    /// <summary>A deposit MassIVE hosts that the question has no design SDRF for. MassIVE's record says little of the samples, so
    /// an SDRF comes before any search (the maintainer, 2026-11-29). Settled before MassIVE is asked anything; the SDRF's
    /// arrival gives the deposit one more look (<see cref="DesignStamp"/>).</summary>
    internal const string MassiveDesignStatus = "waiting_massive_sdrf";

    /// <summary>A deposit MassIVE hosts with no single-file <c>.raw</c> run: another vendor's, folder runs or peak lists.</summary>
    internal const string MassiveFormatStatus = "waiting_massive_format";

    /// <summary>MassIVE's records and files; tests replace it.</summary>
    internal IMassiveFiles Massive { get; init; } = new MassiveFiles();

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, MassiveDataset> _massiveRecords = new(StringComparer.Ordinal);

    /// <summary>Whether <paramref name="acc"/>'s files are asked of MassIVE. Kept in the state, so a restart, and a machine that
    /// takes in a worker's pass, know it without asking ProteomeXchange again.</summary>
    private bool OnMassive(string acc) => HostedByMassive(Entry(acc));

    private static bool HostedByMassive(JsonObject? entry) => entry?["hosting_repository"]?.GetValue<string>() == MassiveFetch.Repository;

    /// <summary>The repository <paramref name="acc"/> is fetched from, for the log.</summary>
    private string Host(string acc) => OnMassive(acc) ? MassiveFetch.Repository : "PRIDE";

    /// <summary>
    /// The screen of a deposit MassIVE hosts: the words its record and file list give, or null when it is settled (no design
    /// SDRF, no <c>.raw</c> run) or MassIVE could not be asked, which leaves it for the next pass.
    /// </summary>
    private async Task<DepositWords?> ScreenMassiveAsync(QueueEntry e, CancellationToken ct)
    {
        string acc = e.Accession;
        Record(acc, ("hosting_repository", MassiveFetch.Repository));
        if (_q.Designs?.For(acc) is not { } design || !File.Exists(design))
            return Park(MassiveDesignStatus, "MassIVE hosts it, and the question has no design SDRF for it; a deposit from MassIVE is searched only with one");
        MassiveDataset? record;
        IReadOnlyList<MassiveFile> listing;
        try
        {
            record = await MassiveRecordAsync(acc, ct).ConfigureAwait(false);
            listing = record is null ? [] : await Massive.ListFilesAsync(SearchKey.Accession(acc), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (Envelope.IsUnavailable(ex)) { Log($"{acc} screen: MassIVE unavailable ({ex.Message}); retry next pass"); return null; }
        if (record is null)
        {
            Log($"{acc} screen: ProteomeXchange names MassIVE as its host, but MassIVE has no record of it; retry next pass");
            return null;
        }
        var (runs, others) = MassiveFetch.Runs(listing, ".raw");
        string notRaw = others.Count == 0 ? "" : $"{others.Count} run(s) that are not single .raw files ({MassiveFetch.Kinds(others)})";
        if (runs.Count == 0)
            return Park(MassiveFormatStatus, $"MassIVE ({record.MassiveAccession}) holds no .raw run: {(notRaw.Length > 0 ? notRaw : "its list names no run")}");
        Log($"{acc} screen: hosted by MassIVE ({record.MassiveAccession}); {runs.Count} raw file(s)" + (notRaw.Length > 0 ? $"; not fetched: {notRaw}" : ""));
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
        var record = await Massive.TryGetDatasetAsync(deposit, ct).ConfigureAwait(false);
        if (record is not null) _massiveRecords[deposit] = record;
        return record;
    }

    /// <summary>
    /// Why a MassIVE deposit's species stop it, or null: its record names a species other than the one it is queued as. By
    /// NCBI taxon, which MassIVE gives and its names do not settle. Stricter than PRIDE's check, because a person queued it:
    /// a deposit queued as the wrong species is caught too. A record that names no species decides nothing.
    /// </summary>
    internal static string? MassiveOrganismPark(MassiveDataset record, string organism, int? taxon)
    {
        string queued = taxon?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var stated = record.Species ?? [];
        if (stated.All(s => s.TaxId == queued)) return null;
        return "MassIVE's record names " + string.Join("; ", stated.Select(s => $"{s.ScientificName ?? s.CommonName ?? "a species"} (taxon {s.TaxId ?? "not given"})"))
               + $", and every run would be searched as {organism} (taxon {queued})";
    }

    /// <summary>The deposit's files, from the repository that hosts it.</summary>
    private async Task<List<PrideArchiveFile>> ListFilesAsync(string acc, CancellationToken ct) =>
        OnMassive(acc) ? MassiveArchiveFile.From(await Massive.ListFilesAsync(SearchKey.Accession(acc), ct).ConfigureAwait(false))
            : await _files.ListFilesAsync(acc, ct).ConfigureAwait(false);

    /// <summary>One small file of the deposit (its SDRF), from the repository that hosts it.</summary>
    private Task<string> DownloadAsync(PrideArchiveFile file, string dir, CancellationToken ct) =>
        file is MassiveArchiveFile m ? MassiveFetch.DownloadOneAsync(Massive, m.Source, dir, ct) : _files.DownloadAsync(file, dir, ct);

    /// <summary>The fetch, from the repository that hosts the deposit; both write the same folders and records.</summary>
    private Task<JsonObject> FetchAsync(FetchRequest request, CancellationToken ct, Action<string> log) =>
        OnMassive(request.Accession) ? MassiveFetch.RunAsync(request, Massive, ct, log) : FetchStage.RunAsync(request, _files, ct, log);

    /// <summary>A MassIVE file in the shape the batch reads a deposit's file list in: its name and its exact size.</summary>
    private sealed class MassiveArchiveFile : PrideArchiveFile
    {
        public required MassiveFile Source { get; init; }

        /// <summary>The runs a fetch takes, and every file that is no <c>.raw</c>. A <c>.raw</c> the fetch does not take is left
        /// out, so the batch never counts it as one of the deposit's raw files.</summary>
        public static List<PrideArchiveFile> From(IReadOnlyList<MassiveFile> listing) =>
            MassiveFetch.Runs(listing, ".raw").Fetchable.Concat(listing.Where(f => !f.FileName.EndsWith(".raw", StringComparison.OrdinalIgnoreCase)))
                .Select(PrideArchiveFile (f) => new MassiveArchiveFile { Source = f, FileName = f.FileName, FileSizeBytes = f.SizeBytes ?? 0 }).ToList();
    }
}
