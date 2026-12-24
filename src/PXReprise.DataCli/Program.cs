using System.Globalization;
using System.Text.Json;
using PXReprise.Bundle;
using PXReprise.DataCli;
using PXReprise.Ingest;
using PXReprise.Study;

// The `datarepo` command line (C# port of cli.py, D41). Exit codes are meant for the pipeline that calls
// it: 0 success, 1 a refusal or failure the operator must act on, 2 bad usage, 70 an unexpected error (a defect in
// datarepo; the last line on stderr names it).
//
//   datarepo doctor                              is this machine able to ingest?
//   datarepo manifest <manifest.yaml>            what does the producing instance offer?
//   datarepo ingest <manifest.yaml> <PXD...>     build the bundle(s)
//   datarepo study <study.yaml>                  write a study layer's delivered rows as a bundle
//   datarepo inspect <bundle-dir>                what is in a bundle, and did it reconcile?
//   datarepo mcp --catalog <catalog.duckdb>      serve one catalog to an agent over stdio
//   datarepo site <catalog.duckdb> --out <dir>   write the public static site for one catalog
//
//   datarepo build <manifest.yaml> <PXD...>      load bundles into one DuckDB catalog
//   datarepo catalog <catalog.duckdb>            what is in a catalog, and did it check out?
//   datarepo query <catalog.duckdb> <sql>        run one read-only query against a catalog
//   datarepo publish <manifest.yaml> --site <d>  build, then site
//
//   datarepo push <s3://...> --store <dir>       copy bundles to the shared store, each written once
//   datarepo pull <s3://...> --store <dir>       copy bundles from it
//   datarepo prune --store <dir> --catalogs <d>  list, and with --delete remove, what no catalog needs
//
//   datarepo run <engine> <PXD...> --store ...   run a released engine on stored data
//
// Every command of the Python release is here (D41).
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
return Cli.Run(args);

namespace PXReprise.DataCli
{
    internal static class Cli
    {
        private const string Prog = "datarepo";

        private static readonly string[] Commands = ["ingest", "study", "manifest", "inspect", "verify", "build", "catalog", "query", "site", "publish", "push", "pull", "prune", "run", "pride", "mcp", "doctor"];
        private static readonly string[] Pending = [];

        /// <summary>Each command's one line, as <c>datarepo -h</c> lists it and as its own <c>-h</c> prints it
        /// under the usage line. docs/cli.md is generated from that output, so this is its only source.</summary>
        internal static readonly IReadOnlyDictionary<string, string> Summaries = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ingest"] = "build a Parquet bundle for one or more datasets",
            ["study"] = "write a study layer's delivered rows as a study bundle",
            ["manifest"] = "show what the producing instance offers, and check its run_enrichment maps, excluded_runs and candidates census",
            ["inspect"] = "summarise a written bundle",
            ["verify"] = "re-hash bundles' table files and copied sources against what each bundle.json recorded",
            ["build"] = "load bundles into one DuckDB catalog",
            ["catalog"] = "summarise a built catalog",
            ["query"] = "run one read-only SQL query against a catalog",
            ["site"] = PXReprise.Site.SiteCommand.Summary,
            ["publish"] = "build the catalog from every ingested dataset, then write the static site",
            ["push"] = "copy bundles from this machine's store to a shared one (a folder or S3), each written once",
            ["pull"] = "copy bundles from a shared store (a folder or S3) to this machine's store",
            ["prune"] = "list what a store holds that no catalog needs, and with --delete, delete it",
            ["run"] = "run a released engine on stored data (the instance operator's step)",
            ["pride"] = "fetch each deposit's PRIDE record into the store, beside its bundles (the instance operator's step)",
            ["mcp"] = PXReprise.Mcp.McpCommand.Summary,
            ["doctor"] = "report this build's version, schema and components, and any registered MCP servers",
        };

        /// <summary>The top-level usage line.</summary>
        private static string TopUsage => $"usage: {Prog} [-h] [--version] {{{string.Join(",", Commands.Concat(Pending))}}} ...";

        /// <summary>What <c>datarepo -h</c> prints, in argparse's shape.</summary>
        internal static string TopHelp()
        {
            var lines = new List<string>
            {
                TopUsage, "",
                "Reanalysed public proteomics data as one repository: ingest, build, publish and serve.", "",
                "commands:",
            };
            foreach (var command in Commands) lines.Add($"  {command,-10} {Summaries[command]}");
            lines.Add("");
            lines.Add($"`{Prog} <command> -h` describes one command.");
            lines.Add("");
            lines.Add("options:");
            lines.Add($"  {"-h, --help",-10} show this help message and exit");
            lines.Add($"  {"--version",-10} show program's version number and exit");
            return string.Join("\n", lines);
        }

        public static int Run(string[] argv)
        {
            if (argv.Length == 0 || argv[0] is "-h" or "--help")
            {
                if (argv.Length == 0)
                {
                    Console.Error.WriteLine(TopUsage);
                    Console.Error.WriteLine($"{Prog}: error: the following arguments are required: command");
                    return 2;
                }
                Console.WriteLine(TopHelp());
                return 0;
            }
            if (argv[0] == "--version")
            {
                Console.WriteLine($"{Prog} {BundleWriter.PackageVersion}");
                return 0;
            }
            var command = argv[0];
            var rest = argv[1..];
            try
            {
                return command switch
                {
                    "ingest" => Ingest(rest),
                    "study" => StudyCommand(rest),
                    "manifest" => ManifestCommand(rest),
                    "inspect" => Inspect(rest),
                    "verify" => Verify(rest, Console.Out),
                    "build" => CatalogCommands.Build(rest),
                    "catalog" => CatalogCommands.CatalogSummary(rest),
                    "query" => CatalogCommands.Query(rest),
                    "publish" => CatalogCommands.Publish(rest),
                    "push" => StoreCommands.Push(rest),
                    "pull" => StoreCommands.Pull(rest),
                    "prune" => StoreCommands.Prune(rest, Console.Out),
                    "run" => RunCommand.Run(rest),
                    "pride" => Pride(rest, Console.Out),
                    "mcp" => PXReprise.Mcp.McpCommand.Run(rest, Console.Out, Console.Error),
                    "site" => PXReprise.Site.SiteCommand.Run(rest, Console.Out, Console.Error),
                    "doctor" => Doctor(rest),
                    _ when Pending.Contains(command) => NotYet(command),
                    _ => Invalid(command),
                };
            }
            catch (Args.UsageException e)
            {
                Console.Error.WriteLine(e.Usage);
                Console.Error.WriteLine($"{Prog} {command}: error: {e.Message}");
                return 2;
            }
            catch (DataRepoException e)
            {
                Console.Error.WriteLine($"{Prog}: {e.Message}");
                return 1;
            }
            catch (Exception e)
            {
                // A defect of ours. The stack first and the message LAST: a log that keeps only the tail lost the
                // message twice.
                Console.Error.WriteLine(e);
                Console.Error.WriteLine($"{Prog} {command}: unexpected {e.GetType().FullName}: {e.Message.ReplaceLineEndings(" ")}");
                return 70;
            }
        }

        private static int Invalid(string command)
        {
            Console.Error.WriteLine(TopUsage);
            Console.Error.WriteLine(
                $"{Prog}: error: argument command: invalid choice: '{command}' (choose from {string.Join(", ", Commands.Concat(Pending).Select(c => $"'{c}'"))})");
            return 2;
        }

        private static int NotYet(string command)
        {
            Console.Error.WriteLine(
                $"{Prog}: '{command}' is not in the C# port yet (design/CSHARP_PORT.md); use the Python release meanwhile");
            return 1;
        }

        private static string N(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

        private static string G(object? value) => value is null ? "None" : PyFormat.FormatG(value);

        private static void PrintResult(IngestResult result, bool verbose, TextWriter output)
        {
            output.WriteLine($"  bundle   {result.BundlePath}");
            if (result.Skipped)
                output.WriteLine("  unchanged: inputs and ingester match the bundle already written; --overwrite to rebuild");
            output.WriteLine($"  tables   {string.Join(", ", result.RowCounts.Select(kv => $"{kv.Key} {N(kv.Value)}"))}");
            foreach (var check in result.Checks)
            {
                if (check["ok"] is false)
                    output.WriteLine($"  MISMATCH {check["name"]}: bundle {G(check["observed"])} vs producer {G(check["expected"])} ({check["source"]})");
                else if (verbose && check["observed"] is not null)
                    output.WriteLine($"  ok       {check["name"]}: {G(check["observed"])}");
            }
            if (result.UnresolvedModifications.Count > 0)
                output.WriteLine($"  WARN     {result.UnresolvedModifications.Count} unresolved modification(s): {string.Join(", ", result.UnresolvedModifications.Keys.Order(StringComparer.Ordinal))}");
            if (result.UnmatchedRuns.Count > 0)
                output.WriteLine($"  WARN     run names with no deposited file: {string.Join(", ", result.UnmatchedRuns.Keys.Order(StringComparer.Ordinal))}");
            var warnings = result.Findings.Where(f => f["severity"] is "warning" or "error").ToList();
            if (warnings.Count > 0)
                output.WriteLine($"  findings {warnings.Count} open warning(s): {string.Join(", ", warnings.Select(f => (string)f["code"]!).Distinct().Order(StringComparer.Ordinal))}");
        }

        private static int Ingest(string[] argv)
        {
            var args = new Args.Spec($"{Prog} ingest", Summaries["ingest"])
                .Positional("manifest", "the producing instance's manifest.yaml")
                .Positional("accession", "datasets to ingest; default is every 'include'", "*")
                .Option("--store", Args.Kind.Value, "where to write bundles; default is the manifest's store")
                .Option("--mm-settings", Args.Kind.Value, "MetaMorpheus install to read modification definitions from")
                .Option("--overwrite", Args.Kind.Flag, "rebuild a bundle that already exists")
                .Option("--verbose", Args.Kind.Flag, "show every reconciliation check", shortName: "-v")
                .Option("--json", Args.Kind.Flag, "print one JSON envelope on stdout; the human report goes to stderr")
                .Parse(argv);
            var json = args.Flag("--json");
            // A calling pipeline reads one envelope on stdout and the exit code; everything for a
            // human goes to stderr, so the envelope is the only thing on stdout.
            var human = json ? Console.Error : Console.Out;
            var datasets = new List<Dictionary<string, object?>>();
            int Finish(int code, List<string>? reasons = null)
            {
                if (json)
                    Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object?>
                    {
                        ["datarepo"] = BundleWriter.PackageVersion,
                        ["ok"] = code == 0,
                        ["exit_code"] = code,
                        ["reasons"] = reasons ?? [],
                        ["datasets"] = datasets,
                    }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                return code;
            }
            Manifest manifest;
            try { manifest = Manifest.Load(args.Positional("manifest")); }
            catch (DataRepoException e) when (json)
            {
                Console.Error.WriteLine($"{Prog}: {e.Message}");
                return Finish(1, [e.Message]);
            }
            var accessions = args.Positionals("accession").Count > 0
                ? args.Positionals("accession").ToList()
                : manifest.IngestableEntries().Select(e => e.Accession).ToList();
            if (accessions.Count == 0)
            {
                Console.Error.WriteLine($"{manifest.Path}: no dataset has status 'include'");
                return Finish(1, [$"{manifest.Path}: no dataset has status 'include'"]);
            }
            var failures = 0;
            foreach (var accession in accessions)
            {
                human.WriteLine(accession);
                IngestResult result;
                try
                {
                    var entry = manifest.Dataset(accession);
                    result = Ingester.IngestDataset(manifest, entry, args.Value("--store"), args.Value("--mm-settings"), args.Flag("--overwrite"));
                }
                catch (DatasetExcludedException e)
                {
                    human.WriteLine($"  refused  {e.Message}");
                    datasets.Add(new() { ["accession"] = accession, ["status"] = "excluded", ["reasons"] = new List<string> { e.Message } });
                    failures++;
                    continue;
                }
                catch (DataRepoException e)
                {
                    Console.Error.WriteLine($"  failed   {e.Message}");
                    datasets.Add(new() { ["accession"] = accession, ["status"] = "refused", ["reasons"] = new List<string> { e.Message } });
                    failures++;
                    continue;
                }
                catch (Exception e) when (json)
                {
                    // A crash still owes the caller its envelope; the stack trace is for a human.
                    Console.Error.WriteLine($"  error    {e}");
                    datasets.Add(new() { ["accession"] = accession, ["status"] = "error", ["reasons"] = new List<string> { $"{e.GetType().Name}: {e.Message}" } });
                    failures++;
                    continue;
                }
                PrintResult(result, args.Flag("--verbose"), human);
                datasets.Add(Envelope(result));
            }
            return Finish(failures > 0 ? 1 : 0);
        }

        /// <summary>One dataset's entry in <c>ingest --json</c>'s envelope.</summary>
        private static Dictionary<string, object?> Envelope(IngestResult result) => new()
        {
            ["accession"] = result.DatasetId,
            ["status"] = result.Skipped ? "unchanged" : "ingested",
            ["bundle_id"] = result.BundleId,
            ["bundle_path"] = result.BundlePath,
            ["tables"] = result.RowCounts,
            ["checks"] = result.Checks.Select(c => new Dictionary<string, object?>
            {
                ["name"] = c["name"], ["ok"] = c["ok"], ["observed"] = c["observed"], ["expected"] = c["expected"], ["source"] = c["source"],
            }).ToList(),
            ["mismatches"] = result.Mismatches.Count(),
            ["unresolved_modifications"] = result.UnresolvedModifications,
            ["unmatched_runs"] = result.UnmatchedRuns,
            ["findings"] = result.Findings.Where(f => f["severity"] is "warning" or "error")
                .Select(f => (string)f["code"]!).Distinct().Order(StringComparer.Ordinal).ToList(),
            ["reasons"] = new List<string>(),
        };

        private static int StudyCommand(string[] argv)
        {
            var args = new Args.Spec($"{Prog} study", Summaries["study"])
                .Positional("manifest", "the study delivery's study.yaml")
                .Option("--store", Args.Kind.Value, "where to write the bundle; default is the manifest's store")
                .Option("--overwrite", Args.Kind.Flag, "rewrite a delivery already written")
                .Parse(argv);
            var manifest = StudyWriter.LoadStudyManifest(args.Positional("manifest"));
            var result = StudyWriter.WriteStudyBundle(manifest, args.Value("--store"), args.Flag("--overwrite"));
            var delivery = manifest.Delivery is null or "" ? "unlabelled" : PyFormat.Str(manifest.Delivery);
            Console.WriteLine($"{result.Layer}  (study layer, delivery {delivery})");
            Console.WriteLine($"  bundle   {result.BundlePath}");
            if (result.Skipped)
                Console.WriteLine("  unchanged: these files are already delivered; --overwrite to rewrite");
            var counts = string.Join(", ", result.RowCounts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} {N(kv.Value)}"));
            Console.WriteLine($"  tables   {(counts.Length > 0 ? counts : "(none)")}");
            var empty = result.RowCounts.Where(kv => kv.Value == 0).Select(kv => kv.Key).Order(StringComparer.Ordinal).ToList();
            if (empty.Count > 0) Console.WriteLine($"  note     delivered with no rows: {string.Join(", ", empty)}");
            Console.WriteLine($"  load it  datarepo build <manifest.yaml> --study {result.Layer}={result.BundleId}");
            return 0;
        }

        private static int ManifestCommand(string[] argv)
        {
            var args = new Args.Spec($"{Prog} manifest", Summaries["manifest"]).Positional("manifest", "the producing instance's manifest.yaml").Parse(argv);
            var manifest = Manifest.Load(args.Positional("manifest"));
            Console.WriteLine($"instance   {manifest.Instance} (manifest v{manifest.ManifestVersion})");
            Console.WriteLine($"work root  {manifest.WorkRoot}");
            Console.WriteLine($"store      {manifest.Store}");
            if (manifest.Licence is not null && PyFormat.Str(manifest.Licence).Length > 0)
                Console.WriteLine($"licence    {PyFormat.Str(manifest.Licence)} - {(manifest.Credit is null ? "no credit line" : PyFormat.Str(manifest.Credit))}");
            Console.WriteLine();
            var refused = 0;
            var unmatched = 0;
            foreach (var entry in manifest.Datasets.Values)
            {
                var mark = entry.Ingestable ? "+" : "-";
                var axes = string.Join(" ", new[] { entry.Organism, entry.Acquisition, entry.QuantMethod }
                    .Where(v => v is not null && PyFormat.Str(v).Length > 0).Select(v => PyFormat.Str(v!)));
                Console.WriteLine($" {mark} {entry.Accession,-12} {entry.Status,-8} {axes}");
                if (entry.Run.Length > 0)
                    Console.WriteLine($"     run    {entry.Run}  ({(entry.Files is null ? "?" : PyFormat.Str(entry.Files))} files, MetaMorpheus {(entry.Metamorpheus is null ? "?" : PyFormat.Str(entry.Metamorpheus))})");
                if (entry.Flags.Count > 0) Console.WriteLine($"     flags  {string.Join(", ", entry.Flags)}");
                if (entry.Reason is not null && PyFormat.Str(entry.Reason).Length > 0)
                    Console.WriteLine($"     reason {string.Join(" ", PyFormat.Str(entry.Reason).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}");
                // A run map ingest would refuse is refused here too, so a wrong map is found
                // before a re-ingest. The runs are read where the run folder is reachable.
                if (entry.RunEnrichment.Count > 0)
                {
                    var (problems, runsRead) = Ingester.RunEnrichmentProblems(manifest, entry);
                    foreach (var problem in problems) Console.WriteLine($"     REFUSED {problem}");
                    if (problems.Count == 0)
                        Console.WriteLine(runsRead
                            ? $"     run_enrichment  ok against the runs ({entry.RunEnrichment.Count} mapped)"
                            : "     run_enrichment  values ok; runs not readable here, so coverage was not checked");
                    refused += problems.Count > 0 ? 1 : 0;
                }
                // G85: runs excluded from analysis. Ingest does not read the field (it is not content); `build` refuses
                // an exclusion that matches no run of the bundle, and this is where the operator finds out first.
                if (entry.ExcludedRuns.Count > 0)
                {
                    foreach (var (run, reason) in entry.ExcludedRuns)
                        Console.WriteLine($"     excluded {run}: {string.Join(" ", reason.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}");
                    var (problems, runsRead) = Ingester.ExcludedRunProblems(manifest, entry);
                    foreach (var problem in problems) Console.WriteLine($"     UNMATCHED {problem}");
                    if (problems.Count == 0)
                        Console.WriteLine(runsRead
                            ? $"     excluded_runs  ok against the runs ({entry.ExcludedRuns.Count} excluded from analysis)"
                            : "     excluded_runs  runs not readable here, so the names were not checked; build checks them against the bundle");
                    unmatched += problems.Count > 0 ? 1 : 0;
                }
                // Uses the whole dataset is unfit for. An unknown use was already refused when the
                // manifest loaded, so each one listed here is a key `build` will serve.
                foreach (var (use, reason) in entry.Restrictions)
                    Console.WriteLine($"     restricted {use}: {string.Join(" ", reason.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}");
                // Parts of a DIA search's output left out of its bundle. An unknown part was already refused on load.
                foreach (var (part, reason) in entry.LeaveOut)
                    Console.WriteLine($"     left out {part}: {string.Join(" ", reason.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}");
                // One part of a deposit searched in parts. An unknown reason was already refused on load.
                var deposit = Usi.DepositAccession(entry.Accession);
                if (deposit != entry.Accession)
                    Console.WriteLine($"     split  part of {deposit}, {(entry.SplitReason is { } why ? $"split by {why}" : "no split_reason stated")}");
            }
            // `build` refuses a deposit served whole beside its parts, since every count would be counted twice. A
            // whole entry still `include` beside an `include` part is that mistake, found here before a build.
            var wholeBesideParts = manifest.Datasets.Values.Where(e => e.Ingestable)
                .GroupBy(e => Usi.DepositAccession(e.Accession), StringComparer.Ordinal)
                .Where(g => g.Any(e => e.Accession == g.Key) && g.Any(e => e.Accession != g.Key))
                .OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            if (wholeBesideParts.Count > 0) Console.WriteLine();
            foreach (var g in wholeBesideParts)
                Console.WriteLine($"WHOLE AND PARTS {g.Key} is include beside "
                    + string.Join(", ", g.Where(e => e.Accession != g.Key).Select(e => e.Accession).Order(StringComparer.Ordinal))
                    + $"; retire it (status: superseded) in the write that adds its parts");
            // The discovery census (dataset_candidates): read here exactly as `build` reads it, so a malformed file is
            // found before a build refuses it. Ingest never reads it.
            var censusRefused = false;
            if (manifest.CandidatesPath is not null)
            {
                Console.WriteLine();
                try
                {
                    var census = manifest.Candidates()!;
                    var included = census.Rows.Count(r => r.Included);
                    var versions = census.Rows.Select(r => r.CensusVersion).Distinct().Order(StringComparer.Ordinal).ToList();
                    Console.WriteLine($"candidates {census.Path}");
                    Console.WriteLine($"     {census.Rows.Count} accession(s) screened: {included} included, {census.Rows.Count - included} not"
                        + (versions.Count > 0 ? $" (census {string.Join(", ", versions)})" : ""));
                }
                catch (ManifestException e)
                {
                    Console.WriteLine($"candidates {manifest.CandidatesPath}");
                    Console.WriteLine($"     REFUSED {e.Message}");
                    censusRefused = true;
                }
            }
            var checksRefused = false;
            try
            {
                if (manifest.Checks() is { } fitness)
                {
                    Console.WriteLine();
                    Console.WriteLine($"checks   {string.Join(", ", fitness.Kinds.Select(k => k.Name))}");
                    Console.WriteLine($"     {fitness.Rows.Count} result(s) for {fitness.Rows.Select(r => r.DatasetId).Distinct().Count()} dataset(s) in {fitness.Path ?? "no file"}");
                }
            }
            catch (ManifestException e)
            {
                Console.WriteLine();
                Console.WriteLine($"checks   REFUSED {e.Message}");
                checksRefused = true;
            }
            if (refused > 0)
                Console.Error.WriteLine($"{manifest.Path}: {refused} dataset(s) have a run_enrichment map ingest would refuse");
            if (unmatched > 0)
                Console.Error.WriteLine($"{manifest.Path}: {unmatched} dataset(s) have excluded_runs that are not runs of the dataset; build would refuse them");
            if (censusRefused)
                Console.Error.WriteLine($"{manifest.Path}: the candidates census is malformed; build would refuse it");
            if (checksRefused)
                Console.Error.WriteLine($"{manifest.Path}: dataset_checks is malformed; build would refuse it");
            if (wholeBesideParts.Count > 0)
                Console.Error.WriteLine($"{manifest.Path}: {wholeBesideParts.Count} deposit(s) are include both whole and in parts; build would refuse them served together");
            return refused > 0 || unmatched > 0 || censusRefused || checksRefused || wholeBesideParts.Count > 0 ? 1 : 0;
        }

        /// <summary><c>datarepo verify</c> (D61, 1.5.0): each bundle's table files and copied sources against the sha256
        /// its <c>bundle.json</c> recorded.</summary>
        /// <returns>1 when any file is changed, missing or extra; 0 otherwise, including bundles with no table checksums
        /// (written before 1.5.0), which are listed and counted as not verified, never as passed.</returns>
        internal static int Verify(string[] argv, TextWriter output)
        {
            var args = new Args.Spec($"{Prog} verify", Summaries["verify"])
                .Positional("bundle", "bundle directories to check", "*")
                .Option("--store", Args.Kind.Value, "check every bundle in this store (<store>/<dataset>/<bundle id>)")
                .Parse(argv);
            var folders = args.Positionals("bundle").ToList();
            if (args.Value("--store") is { } store) folders.AddRange(BundleVerifier.BundlesIn(store));
            if (folders.Count == 0)
                throw new Args.UsageException($"usage: {Prog} verify [-h] [--store STORE] [bundle ...]", "name bundle directories or --store");
            int ok = 0, unrecorded = 0, failed = 0;
            foreach (var folder in folders)
            {
                var result = BundleVerifier.Verify(folder);
                var name = $"{result.DatasetId ?? "?",-12} {result.BundleId ?? System.IO.Path.GetFileName(folder.TrimEnd('/', '\\'))}";
                if (!result.Ok)
                {
                    failed++;
                    output.WriteLine($"{name}  {result.Problems.Count} problem(s)");
                    foreach (var p in result.Problems)
                        output.WriteLine($"    {p.Kind,-8} {p.File}{(p.Detail.Length > 0 ? "  " + p.Detail : "")}");
                }
                else if (!result.TablesRecorded)
                {
                    unrecorded++;
                    output.WriteLine($"{name}  no table checksums (written before datarepo 1.5.0): tables NOT verified; {result.SourcesChecked} copied source(s) match");
                }
                else
                {
                    ok++;
                    output.WriteLine($"{name}  ok: {result.TablesChecked} table(s), {result.SourcesChecked} copied source(s)");
                }
            }
            output.WriteLine($"verified {folders.Count} bundle(s): {ok} ok, {unrecorded} without table checksums (not verified), {failed} with problems");
            return failed > 0 ? 1 : 0;
        }

        /// <summary><c>datarepo pride</c> (1.5.0 item 12; U20): each deposit's PRIDE record, fetched through mzLib's
        /// <c>PrideArchiveClient</c> and kept beside the bundles (<see cref="PXReprise.Catalog.PrideRecords"/>). The only
        /// command that reaches PRIDE; <c>build</c> reads what it kept.</summary>
        /// <param name="fetch">The record for an accession; mzLib's client when null. Tests pass a stand-in.</param>
        /// <returns>1 when any fetch failed (the rest are still kept); 0 otherwise.</returns>
        internal static int Pride(string[] argv, TextWriter output, Func<string, OrderedDictionary<string, object?>>? fetch = null)
        {
            const string usage = $"usage: {Prog} pride [-h] --store STORE [accession ...]";
            var args = new Args.Spec($"{Prog} pride", Summaries["pride"])
                .Positional("accession", "deposits to fetch; default is every deposit with a bundle in the store", "*")
                .Option("--store", Args.Kind.Value, "the store to keep the records in, under <store>/_companion/pride/<accession>/")
                .Parse(argv);
            var store = args.Value("--store") ?? throw new Args.UsageException(usage, "--store is required");
            var accessions = args.Positionals("accession").ToList();
            if (accessions.Count == 0) accessions = PXReprise.Catalog.PrideRecords.StoreAccessions(store);
            if (accessions.Count == 0) throw new Args.UsageException(usage, $"{store} holds no bundle; name the accessions to fetch");
            using var client = new UsefulProteomicsDatabases.PrideArchiveClient();
            var results = PXReprise.Catalog.PrideRecords.Fetch(store, accessions, fetch ?? PXReprise.Catalog.PrideRecords.Client(client));
            foreach (var r in results)
                output.WriteLine(r.Outcome switch
                {
                    "failed" => $"  failed     {r.Accession}  {r.Detail}",
                    _ => $"  {r.Outcome,-10} {r.Accession}  {(r.Found == false ? "PRIDE has no record of it" : "record")} {r.Detail}",
                });
            var failed = results.Count(r => r.Outcome == "failed");
            output.WriteLine($"fetched {results.Count} deposit(s): {results.Count(r => r.Outcome == "written")} written, "
                + $"{results.Count(r => r.Outcome == "unchanged")} unchanged, {failed} failed; kept under "
                + BundleWriter.PathText(Path.Combine(store, PXReprise.Catalog.PrideRecords.CompanionDir, PXReprise.Catalog.PrideRecords.Kind)));
            return failed > 0 ? 1 : 0;
        }

        private static int Inspect(string[] argv)
        {
            var args = new Args.Spec($"{Prog} inspect", Summaries["inspect"])
                .Positional("bundle", "bundle directory or its bundle.json")
                .Option("--json", Args.Kind.Flag, "print the manifest verbatim")
                .Parse(argv);
            var path = args.Positional("bundle");
            string manifestPath;
            if (Directory.Exists(path))
            {
                // A study bundle has a different manifest; an operator should not have to know which they hold.
                manifestPath = Path.Combine(path, BundleWriter.ManifestName);
                if (!File.Exists(manifestPath) && File.Exists(Path.Combine(path, StudyWriter.StudyBundleManifest)))
                    manifestPath = Path.Combine(path, StudyWriter.StudyBundleManifest);
            }
            else manifestPath = path;
            if (!File.Exists(manifestPath))
            {
                Console.Error.WriteLine($"no {BundleWriter.ManifestName} or {StudyWriter.StudyBundleManifest} at {path}");
                return 1;
            }
            var text = File.ReadAllText(manifestPath);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (args.Flag("--json"))
            {
                Console.WriteLine(JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";
            if (S(root, "kind") == "study")
            {
                var ing = root.GetProperty("ingester");
                Console.WriteLine($"{S(root, "layer")}  study bundle {S(root, "bundle_id")}  (layer {S(root, "layer_version")})");
                Console.WriteLine($"  written  {S(root, "written_utc")} by {S(ing, "name")} {S(ing, "version")} (study path {S(ing, "study_ingest_path")})");
                Console.WriteLine($"  schema   {S(root, "schema_version")}");
                var instance = S(root, "instance");
                var delivery = S(root, "delivery");
                Console.WriteLine($"  from     {(instance.Length > 0 ? instance : "unknown instance")}, delivery {(delivery.Length > 0 ? delivery : "unlabelled")}");
                if (root.TryGetProperty("tables", out var st))
                    foreach (var t in st.EnumerateObject()) Console.WriteLine($"    {t.Name,-24} {N(t.Value.GetInt64()),10}");
                return 0;
            }
            var ingester = root.GetProperty("ingester");
            Console.WriteLine($"{S(root, "dataset_id")}  bundle {S(root, "bundle_id")}");
            Console.WriteLine($"  written  {S(root, "written_utc")} by {S(ingester, "name")} {S(ingester, "version")}");
            Console.WriteLine($"  schema   {S(root, "schema_version")}  qpx {S(root, "qpx_version")}");
            if (root.TryGetProperty("tables", out var tables))
                foreach (var t in tables.EnumerateObject()) Console.WriteLine($"    {t.Name,-24} {N(t.Value.GetInt64()),10}");
            var checks = root.TryGetProperty("reconciliation", out var r) ? r.EnumerateArray().ToList() : [];
            var mismatches = checks.Where(c => c.GetProperty("ok").ValueKind == JsonValueKind.False).ToList();
            Console.WriteLine($"  checks   {checks.Count} run, {mismatches.Count} mismatched");
            foreach (var c in mismatches)
                Console.WriteLine($"    MISMATCH {S(c, "name")}: {PyFormat.FormatG(c.GetProperty("observed").GetDouble())} vs {PyFormat.FormatG(c.GetProperty("expected").GetDouble())}");
            return 0;
        }

        private static int Doctor(string[] argv)
        {
            new Args.Spec($"{Prog} doctor", Summaries["doctor"]).Parse(argv);
            Console.WriteLine($"datarepo {BundleWriter.PackageVersion}  schema {SchemaContract.Version}");
            Console.WriteLine($"  runtime          .NET {Environment.Version}");
            Console.WriteLine($"  mzLib            {typeof(Readers.FileReader).Assembly.GetName().Version}");
            Console.WriteLine($"  parquet          ParquetSharp {typeof(ParquetSharp.ParquetFileReader).Assembly.GetName().Version}");
            // The MCP half. Neither line can make `doctor` fail: a machine that ingests but does not serve is a
            // normal machine (D8 -- aging hosts, we ship).
            Console.WriteLine($"  mcp SDK          ModelContextProtocol {typeof(ModelContextProtocol.Server.McpServer).Assembly.GetName().Version}");
            var entries = PXReprise.Mcp.Mcp.InstalledEntries();
            if (entries.Count > 0)
            {
                foreach (var (name, entry) in entries.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    var args = (entry.GetValueOrDefault("args") as List<object?> ?? []).Select(a => a?.ToString() ?? "").ToList();
                    var at = args.IndexOf("--catalog");
                    var catalog = at >= 0 && at + 1 < args.Count ? args[at + 1] : "?";
                    Console.WriteLine($"  mcp registered   {name} -> {catalog}{(File.Exists(catalog) ? "" : "  (MISSING)")}");
                }
            }
            else
            {
                Console.WriteLine("  mcp registered   no (`datarepo mcp --catalog <path> --install`)");
                Console.WriteLine($"                   config would be {PXReprise.Mcp.Mcp.ClaudeConfigPath()}");
            }
            Console.WriteLine("ready");
            return 0;
        }
    }
}
