using System.Text;
using System.Text.Json.Nodes;
using PXReprise.Bundle;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;

namespace PXReprise.Data.Tests;

/// <summary>G158 (b), schema 0.0.18: a DIA library search ingests with LFQ's shape. Its per-run quantity sits on a
/// precursor, and every count equals the search's own. It refuses what it cannot store as what it is.</summary>
/// <remarks>
/// <para>The tables are MetaMorpheus 1.1.16's own, as it wrote them, CRLF and the <c># contaminants: assessed</c> line
/// included. They come from the engine's fixture <c>tests/PXReprise.Tests/Fixtures/mm-1.1.16-dia</c>, a two-run slice of
/// PXReprise's PXD050610 smoke search: 16 rows per run, 31 precursors, one of them (<c>LVTDLTK/2</c>) in both runs. So the
/// engine's tests and these read the same file. The task file is the engine's <c>mm-1.1.16/DiaLibrarySearchTask.toml</c>.</para>
/// <para>Only the folder around them is made here:
/// a fetch manifest naming the two runs;
/// a provenance in the form the engine's <c>DiaSearch</c> writes (<c>dia_precursors</c>, plus the library and its build
/// record as inputs);
/// and a build record.
/// The <c>dia_precursors</c> counts are the slice's, counted from it. The smoke search's results.txt counts whole runs.
/// Each refusal edits one thing in a fresh copy.</para>
/// <para>Modifications resolve against the fixture instance's short 1.1.11 list, so some stay unresolved. Those findings are
/// the fixture's, not the ingest's.</para>
/// </remarks>
[NonParallelizable]
public partial class DiaIngestTests
{
    private const string Accession = "PXD999998";
    private const string Old1 = "20200422_Eclipse_DH_150umCap_60min_BH_EXP1_old_1";
    private const string Old2 = "20200422_Eclipse_DH_150umCap_60min_BH_EXP1_old_2";
    private const string LibraryName = "fixture.target-decoy.msl";
    private static readonly string LibrarySha = new('a', 64);

    private static string EngineFixtures => Path.Combine(DataPaths.Root, "tests", "PXReprise.Tests", "Fixtures");
    private static string Tables => Path.Combine(EngineFixtures, "mm-1.1.16-dia");
    private static string TaskFile => Path.Combine(EngineFixtures, "mm-1.1.16", "DiaLibrarySearchTask.toml");
    private static string Settings => Path.Combine(DataPaths.Instance, "work_root", "mm_settings", "1.1.11");

    private readonly List<string> _roots = [];
    private IngestResult _ok = null!;

    [OneTimeSetUp]
    public void IngestTheSearch() => _ok = Ingest(Build());

    [OneTimeTearDown]
    public void RemoveScratch()
    {
        foreach (var root in _roots)
            if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>One DIA search's run folder in a scratch root, and the documents still to be written into it.</summary>
    private sealed class Folder(string root)
    {
        public string Root { get; } = root;
        public string Manifest => Path.Combine(Root, "manifest.yaml");
        public string WorkRoot => Path.Combine(Root, "work_root");
        public string Run => Path.Combine(WorkRoot, "run_dia", Accession);
        public string Search => Path.Combine(Run, "04_search");
        public string Task => Path.Combine(Search, "DiaLibrarySearchTask.toml");
        public string Results => Path.Combine(Search, "mm", "Task1DiaLibrarySearchTask");
        public string Precursors => Path.Combine(Results, Dia.PrecursorFile);
        public string Record => Path.Combine(Search, "library", LibraryName + ".json");
        public string Acquisition { get; set; } = "DIA";
        /// <summary>The entry's <c>leave_out</c> lines, as the manifest writes them.</summary>
        public string LeaveOut { get; set; } = "";
        public string ProteinGroups => Path.Combine(Results, Dia.ProteinGroupFile);
        public string HumanDatabase => Path.Combine(WorkRoot, "db", "test_human.xml");
        public string ContaminantDatabase => Path.Combine(WorkRoot, "db", "test_contaminants.xml");
        public JsonObject Fetch { get; set; } = null!;
        public JsonObject Provenance { get; set; } = null!;
        public JsonObject RecordDoc { get; set; } = null!;
        public JsonObject DiaBlock => (JsonObject)Provenance["dia_precursors"]!;
        public JsonArray Inputs => (JsonArray)Provenance["inputs"]!;
    }

    private Folder Build(Action<Folder>? edit = null)
    {
        var f = new Folder(Path.Combine(Path.GetTempPath(), "datarepo-dia-" + Guid.NewGuid().ToString("N")));
        _roots.Add(f.Root);
        foreach (var dir in new[] { f.Results, Path.GetDirectoryName(f.Record)!, Path.Combine(f.Run, "02_fetch"), Path.Combine(f.WorkRoot, "db") })
            Directory.CreateDirectory(dir);
        foreach (var file in Directory.EnumerateFiles(Tables))
            File.Copy(file, Path.Combine(f.Results, Path.GetFileName(file)));
        File.Copy(TaskFile, f.Task);
        foreach (var db in new[] { "test_human.xml", "test_contaminants.xml" })
            File.Copy(Path.Combine(DataPaths.Instance, "work_root", "db", db), Path.Combine(f.WorkRoot, "db", db));

        f.Fetch = new JsonObject
        {
            ["accession"] = Accession,
            ["rest_raw_count"] = 2,
            ["ftp_raw_count"] = 2,
            ["files"] = new JsonArray(new[] { Old1, Old2 }.Select((run, i) => (JsonNode)new JsonObject
            {
                ["file"] = $"/work/{run}.raw", ["name"] = $"{run}.raw", ["pride_size_bytes"] = 1000, ["local_size_bytes"] = 1000,
                ["pride_checksum"] = $"sha1-{i}", ["sha256"] = $"sha256-{i}", ["category"] = "RAW",
            }).ToArray()),
            ["sdrf"] = new JsonArray(),
        };
        f.RecordDoc = new JsonObject
        {
            ["schema"] = "pxreprise-dia-library-build/1",
            ["library"] = new JsonObject { ["path"] = LibraryName, ["sha256"] = LibrarySha },
        };
        var search = $"run_dia/{Accession}/04_search";
        f.Provenance = new JsonObject
        {
            ["schema"] = "aging-provenance/3",
            ["definitions"] = "pxreprise",
            ["stage"] = "search_metamorpheus",
            ["started_utc"] = "2026-11-29T20:29:54+00:00",
            ["finished_utc"] = "2026-11-29T21:09:10+00:00",
            ["pipeline"] = new JsonObject { ["repo"] = "https://github.com/smith-chem-wisc/PXReprise", ["commit"] = new string('0', 40) },
            ["tools"] = new JsonObject { ["MetaMorpheus"] = new JsonObject { ["release"] = "1.1.16" } },
            ["roots"] = new JsonObject { ["work_root"] = f.WorkRoot },
            ["inputs"] = new JsonArray(
                new JsonObject { ["path"] = $"{search}/DiaLibrarySearchTask.toml", ["root"] = "work_root" },
                new JsonObject { ["path"] = "db/test_human.xml", ["root"] = "work_root" },
                new JsonObject { ["path"] = "db/test_contaminants.xml", ["root"] = "work_root" },
                new JsonObject
                {
                    ["path"] = $"{search}/library/{LibraryName}", ["root"] = "work_root", ["sha256"] = LibrarySha,
                    ["role"] = "spectral_library", ["target_entries"] = 31, ["decoy_entries"] = 31, ["distinct_target_precursors"] = 31,
                },
                new JsonObject { ["path"] = $"{search}/library/{LibraryName}.json", ["root"] = "work_root", ["role"] = "spectral_library_build_record" }),
            ["outputs"] = new JsonArray(),
            ["dia_precursors"] = new JsonObject
            {
                ["definition"] = "pxreprise:DEF-DIA-PRECURSOR-1PCT v1",
                ["precursors"] = 31,
                ["threshold"] = 0.01,
                ["run_definition"] = "pxreprise:DEF-DIA-PRECURSOR-1PCT-RUN v1",
                ["runs"] = new JsonObject { [$"{Old1}.raw"] = 16, [$"{Old2}.raw"] = 16 },
                ["runs_skipped"] = new JsonObject(),
            },
        };

        edit?.Invoke(f);

        Write(f.Record, f.RecordDoc.ToJsonString());
        Write(Path.Combine(f.Run, "02_fetch", "fetch_manifest.json"), f.Fetch.ToJsonString());
        // Each input carries the sha256 of the file the edit left, as the engine records it, unless the edit set one.
        foreach (var input in f.Inputs.OfType<JsonObject>())
        {
            var path = Path.Combine(f.WorkRoot, (string)input["path"]!);
            if (input["sha256"] is null && File.Exists(path)) input["sha256"] = BundleWriter.Sha256File(path);
        }
        Write(Path.Combine(f.Search, "provenance.json"), f.Provenance.ToJsonString());
        Write(f.Manifest, string.Join("\n",
            "manifest_version: 1",
            "instance: test-dia",
            "work_root: work_root",
            "store: store",
            "licence: CC-BY-4.0",
            "credit: Test Working Group",
            "",
            "datasets:",
            $"  - accession: {Accession}",
            "    status: include",
            $"    run: run_dia/{Accession}",
            "    stages:",
            "      search: 04_search",
            "    search_results: 04_search/mm/Task1DiaLibrarySearchTask",
            "    files: 2",
            "    organism: NCBITaxon:9606",
            $"    acquisition: {f.Acquisition}",
            "    quant_method: label-free",
            "    metamorpheus: \"1.1.16\"",
            "    provenance_schema: aging-provenance/3",
            f.LeaveOut));
        return f;
    }

    private static void Write(string path, string text) => File.WriteAllText(path, text, new UTF8Encoding(false));

    private static IngestResult Ingest(Folder f) =>
        Ingester.Ingest(f.Manifest, Accession, Path.Combine(f.Root, "store"), mmSettings: Settings, overwrite: true);

    /// <summary>Rewrites a DIA table row by row, keeping its notes, header and CRLF line ends; a null row is dropped.</summary>
    private static void EditRows(string path, Func<List<string>, string[], string[]?> edit)
    {
        var lines = File.ReadAllText(path).Split("\r\n").ToList();
        var headerAt = lines.FindIndex(l => !l.StartsWith('#'));
        var header = lines[headerAt].Split('\t').ToList();
        var output = lines.Take(headerAt + 1).ToList();
        foreach (var line in lines.Skip(headerAt + 1))
        {
            if (line.Length == 0)
            {
                output.Add(line);
                continue;
            }
            if (edit(header, line.Split('\t')) is { } cells) output.Add(string.Join('\t', cells));
        }
        Write(path, string.Join("\r\n", output));
    }

    /// <summary>Writes a copy of the table's first row after it, with <paramref name="edit"/>'s changes.</summary>
    private static void CopyFirst(string path, Action<List<string>, string[]> edit)
    {
        var lines = File.ReadAllText(path).Split("\r\n").ToList();
        var headerAt = lines.FindIndex(l => !l.StartsWith('#'));
        var copy = lines[headerAt + 1].Split('\t');
        edit(lines[headerAt].Split('\t').ToList(), copy);
        lines.Insert(headerAt + 2, string.Join('\t', copy));
        Write(path, string.Join("\r\n", lines));
    }

    /// <summary>The roles of the bundle's sources.</summary>
    private static List<string> SourceRoles(IngestResult result) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(result.BundlePath, BundleWriter.ManifestName)))!["sources"]!.AsArray()
            .Select(s => (string)s!["role"]!).ToList();

    private static JsonNode RecordInput(Folder f) => f.Inputs.Single(i => (string?)i!["role"] == "spectral_library_build_record")!;

    /// <summary>Sets one column of the table's first row.</summary>
    private static void SetFirst(string path, string column, string value)
    {
        var done = false;
        EditRows(path, (header, cells) =>
        {
            if (!done) cells[header.IndexOf(column)] = value;
            done = true;
            return cells;
        });
    }

    private static List<Row> Table(IngestResult result, string table) =>
        ArrowTables.ReadParquet(Path.Combine(result.BundlePath, table + ".parquet")).Rows;

    private static List<string> Codes(IngestResult result) => Table(result, "findings").Select(r => (string)r["code"]!).ToList();

    private static Row Finding(IngestResult result, string code) => Table(result, "findings").Single(r => (string)r["code"]! == code);

    // --- what the search wrote, stored as it is ------------------------------------------------------------------------

    [Test]
    public void EveryCountEqualsTheSearchsOwn()
    {
        var checks = _ok.Checks.ToDictionary(c => (string)c["name"]!, c => c);
        Assert.Multiple(() =>
        {
            Assert.That(_ok.Mismatches, Is.Empty);
            Assert.That(checks["dia_precursors"]["observed"], Is.EqualTo(31.0));
            Assert.That(checks["dia_precursors"]["expected"], Is.EqualTo(31.0));
            Assert.That(checks[$"dia_precursors_run:{Old1}"]["observed"], Is.EqualTo(16.0));
            Assert.That(checks[$"dia_precursors_run:{Old2}"]["observed"], Is.EqualTo(16.0));
            Assert.That(_ok.RowCounts["precursors"], Is.EqualTo(32), "one row per run and precursor");
            Assert.That(_ok.RowCounts["quant_values"], Is.EqualTo(32), "every quantity of the slice is filled");
            Assert.That(_ok.RowCounts["runs"], Is.EqualTo(2));
            Assert.That(_ok.RowCounts["protein_groups"], Is.EqualTo(5), "AllDiaProteinGroups.tsv's five rows");
            // A bundle writes no file and lists no count for an empty table.
            Assert.That(_ok.RowCounts.GetValueOrDefault("psms"), Is.Zero, "the DIA task writes no PSMs");
            Assert.That(_ok.RowCounts.GetValueOrDefault("peptidoform_ions"), Is.Zero);
            Assert.That(_ok.RowCounts.GetValueOrDefault("ptm_stoichiometry"), Is.Zero, "occupancy comes only from MetaMorpheus's DIA writer (D79)");
        });
    }

    [Test]
    public void APrecursorIdIsReadableAndTheSameInEveryRun()
    {
        var precursors = Table(_ok, "precursors");
        var shared = precursors.Where(p => (string)p["full_sequence"]! == "LVTDLTK").ToList();
        Assert.Multiple(() =>
        {
            Assert.That(shared.Select(p => p["precursor_id"]), Is.EqualTo(new[] { $"{Accession}:LVTDLTK/2", $"{Accession}:LVTDLTK/2" }));
            Assert.That(shared.Select(p => p["run_id"]), Is.EquivalentTo(new[] { $"{Accession}:{Old1}", $"{Accession}:{Old2}" }));
            Assert.That(precursors.Select(p => (string)p["precursor_id"]!),
                Is.EqualTo(precursors.Select(p => $"{p["peptidoform_id"]}/{p["precursor_charge"]}")), "<peptidoform>/<charge>, never a hash");
            Assert.That(precursors.Select(p => p["target_decoy"]).Distinct(), Is.EquivalentTo(new[] { "target", "contaminant" }));
            Assert.That(precursors.All(p => p["q_value_global"] is double q && q <= 0.01), "the task writes only the rows that pass");
        });
    }

    [Test]
    public void EachQuantityIsItsPrecursorsInItsOwnRun()
    {
        var precursors = Table(_ok, "precursors").Select(p => ($"{p["run_id"]}:label_free", (string)p["precursor_id"]!)).ToHashSet();
        var quantities = Table(_ok, "quant_values");
        var first = quantities.Single(q => (string)q["assay_id"]! == $"{Accession}:{Old1}:label_free" && (string)q["feature_id"]! == $"{Accession}:HQTHGSLLR/3");
        Assert.Multiple(() =>
        {
            Assert.That(quantities.Select(q => q["feature_type"]).Distinct(), Is.EqualTo(new[] { "precursor" }));
            Assert.That(quantities.Select(q => q["definition_id"]).Distinct(), Is.EqualTo(new[] { Dia.QuantityDefinitionId }));
            Assert.That(quantities.Select(q => ((string)q["assay_id"]!, (string)q["feature_id"]!)), Is.SubsetOf(precursors));
            Assert.That(quantities.All(q => q["detection_type"] is null && q["pip_q_value"] is null && q["mbr_kept"] is null),
                "detection_type is an enum of DDA's kinds, and DEF-DIA-KIND's are not among them");
            Assert.That(first["value"], Is.EqualTo(1248323.818359375));
        });
    }

    [Test]
    public void TheDatasetNamesItsLibraryAndItsRule()
    {
        var dataset = Table(_ok, "datasets").Single();
        Assert.Multiple(() =>
        {
            Assert.That(dataset["spectral_library"], Is.EqualTo(LibraryName));
            Assert.That(dataset["spectral_library_sha256"], Is.EqualTo(LibrarySha));
            Assert.That(dataset["confidence_rule"], Is.EqualTo(Dia.RuleName));
            Assert.That(dataset["acquisition"], Is.EqualTo("DIA"));
            Assert.That(dataset["searches"], Is.EqualTo(new List<object?> { "dia_library" }));
            Assert.That(dataset["search_engine_version"], Is.EqualTo("1.1.16"));
            // The record names the library searched, so it is read and checked, and copied whole.
            Assert.That(Codes(_ok), Has.None.StartsWith("dia_library_record_"));
            Assert.That(Directory.EnumerateFiles(_ok.BundlePath, LibraryName + ".json", SearchOption.AllDirectories), Is.Not.Empty);
        });
    }

    [Test]
    public void APeptidoformCarriesThePeptideQWhereThePeptideTableHasOne()
    {
        var peptidoforms = Table(_ok, "peptidoforms").ToDictionary(p => (string)p["peptidoform_id"]!);
        Assert.Multiple(() =>
        {
            Assert.That(peptidoforms[$"{Accession}:AAAHLTVIEK"]["peptide_q_value"], Is.EqualTo(0.0004961301845604287));
            Assert.That(peptidoforms[$"{Accession}:HQTHGSLLR"]["peptide_q_value"], Is.Null, "a precursor with no peptide row has no peptide q");
            Assert.That(peptidoforms.ContainsKey($"{Accession}:AAAAAAALQAK"), "a peptide with no passing precursor is a peptidoform too");
            Assert.That(peptidoforms.Values.All(p => p["n_psms"] is null && p["best_q_value_notch"] is null && p["best_pep"] is null && p["best_pep_q_value"] is null),
                "the DIA task computes no PSMs, notch or PEP");
        });
    }

    [Test]
    public void TheRunsAreTheFetchManifestsAndNameTheirRepository()
    {
        var runs = Table(_ok, "runs");
        Assert.Multiple(() =>
        {
            Assert.That(runs.Select(r => r["run_id"]), Is.EquivalentTo(new[] { $"{Accession}:{Old1}", $"{Accession}:{Old2}" }));
            Assert.That(runs.Select(r => r["source_repository"]).Distinct(), Is.EqualTo(new[] { "PRIDE" }),
                "a fetch manifest that names no repository reads PRIDE (PXR-R87)");
        });
        var massive = Ingest(Build(f => f.Fetch["repository"] = "MassIVE"));
        Assert.That(Table(massive, "runs").Select(r => r["source_repository"]).Distinct(), Is.EqualTo(new[] { "MassIVE" }));
    }

    [Test]
    public void WhatTheBundleDoesNotHoldIsSaid()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Codes(_ok), Does.Contain("occupancy_not_ingested"));
            Assert.That((string)Finding(_ok, "dia_quantity_kinds_absent")["message"]!, Does.Contain("its 0 blank"));
        });
    }

    // --- what the search can say that is not a refusal ----------------------------------------------------------------

    [Test]
    public void ABlankQuantityStoresNoRowAndIsCounted()
    {
        var result = Ingest(Build(f => SetFirst(f.Precursors, "Precursor Quantity", "")));
        Assert.Multiple(() =>
        {
            Assert.That(result.RowCounts["precursors"], Is.EqualTo(32), "the precursor passed; only its quantity is blank");
            Assert.That(result.RowCounts["quant_values"], Is.EqualTo(31));
            Assert.That((string)Finding(result, "dia_quantity_kinds_absent")["message"]!, Does.Contain("its 1 blank"));
            Assert.That(result.Mismatches, Is.Empty);
        });
    }

    [Test]
    public void MzmlFileNamesNameTheSameRuns()
    {
        // A search of the runs' mzML writes `X.mzML` where a search of the raw files writes `X.raw` (PXReprise 193).
        var result = Ingest(Build(f =>
        {
            EditRows(f.Precursors, (header, cells) =>
            {
                cells[header.IndexOf("File Name")] = Path.ChangeExtension(cells[header.IndexOf("File Name")], ".mzML");
                return cells;
            });
            f.DiaBlock["runs"] = new JsonObject { [$"{Old1}.mzML"] = 16, [$"{Old2}.mzML"] = 16 };
        }));
        static IEnumerable<string> Keys(IngestResult r) => Table(r, "precursors").Select(p => $"{p["run_id"]} {p["precursor_id"]}");
        Assert.Multiple(() =>
        {
            Assert.That(result.Mismatches, Is.Empty);
            Assert.That(Keys(result), Is.EqualTo(Keys(_ok)));
            Assert.That(result.UnmatchedRuns, Is.Empty);
        });
    }

    [Test]
    public void ARunTheSearchSkippedIsKeptAndNamed()
    {
        var result = Ingest(Build(f =>
        {
            EditRows(f.Precursors, (header, cells) => cells[header.IndexOf("File Name")] == $"{Old2}.raw" ? null : cells);
            f.DiaBlock["precursors"] = 16;
            f.DiaBlock["runs"] = new JsonObject { [$"{Old1}.raw"] = 16 };
            f.DiaBlock["runs_skipped"] = new JsonObject { [$"{Old2}.raw"] = "iRT calibration found too few anchors" };
        }));
        var skipped = Finding(result, "dia_run_skipped");
        Assert.Multiple(() =>
        {
            Assert.That(result.RowCounts["runs"], Is.EqualTo(2), "a skipped run was searched, so it is kept");
            Assert.That(skipped["run_id"], Is.EqualTo($"{Accession}:{Old2}"));
            Assert.That((string)skipped["message"]!, Does.Contain("too few anchors"));
            Assert.That(result.Mismatches, Is.Empty);
        });
    }

    [Test]
    public void ARecordOfAnUnknownSchemaIsCopiedAndNotRead()
    {
        var result = Ingest(Build(f => f.RecordDoc["schema"] = "pxreprise-dia-library-merge/0"));
        Assert.Multiple(() =>
        {
            Assert.That((string)Finding(result, "dia_library_record_unread")["message"]!, Does.Contain("pxreprise-dia-library-merge/0"));
            Assert.That(Directory.EnumerateFiles(result.BundlePath, LibraryName + ".json", SearchOption.AllDirectories), Is.Not.Empty);
        });
    }

    [TestCase("no record named", "dia_library_record_missing", "names no build record")]
    [TestCase("a record not on disk", "dia_library_record_missing", "was not found with its recorded sha256")]
    [TestCase("a record that is not JSON", "dia_library_record_unread", "(none named)")]
    public void ALibraryRecordThatCannotBeReadIsSaid(string what, string code, string message)
    {
        var library = $"run_dia/{Accession}/04_search/library";
        Action<Folder> edit = what switch
        {
            "no record named" => f => f.Inputs.Remove(RecordInput(f)),
            "a record not on disk" => f => RecordInput(f)["path"] = $"{library}/gone.json",
            "a record that is not JSON" => f =>
            {
                Write(Path.Combine(f.WorkRoot, library, "notes.json"), "built by hand");
                RecordInput(f)["path"] = $"{library}/notes.json";
            },
            _ => throw new ArgumentException(what),
        };
        var result = Ingest(Build(edit));
        Assert.Multiple(() =>
        {
            Assert.That((string)Finding(result, code)["message"]!, Does.Contain(message));
            Assert.That(Table(result, "datasets").Single()["spectral_library_sha256"], Is.EqualTo(LibrarySha), "the library searched is still named");
        });
    }

    [TestCase(Dia.PeptideFile, "dia_peptides_missing")]
    [TestCase(Dia.ProteinGroupFile, "dia_protein_groups_missing")]
    public void ATableTheSearchDidNotWriteIsSaid(string file, string code)
    {
        var result = Ingest(Build(f => File.Delete(Path.Combine(f.Results, file))));
        Assert.Multiple(() =>
        {
            Assert.That(Codes(result), Does.Contain(code));
            Assert.That(result.RowCounts["precursors"], Is.EqualTo(32), "every precursor is still stored");
            Assert.That(result.Mismatches, Is.Empty);
        });
    }

    [Test]
    public void AMissingDatabaseOrTaskFileIsSaid()
    {
        var result = Ingest(Build(f =>
        {
            File.Delete(Path.Combine(f.WorkRoot, "db", "test_contaminants.xml"));
            f.Inputs.Add(new JsonObject { ["path"] = $"run_dia/{Accession}/04_search/OtherTask.toml", ["root"] = "work_root" });
        }));
        Assert.Multiple(() =>
        {
            Assert.That((string)Finding(result, "search_database_missing")["message"]!, Does.Contain("test_contaminants.xml"));
            Assert.That((string)Finding(result, "task_files_missing")["message"]!, Does.Contain("`OtherTask.toml`"));
            Assert.That(result.RowCounts["precursors"], Is.EqualTo(32));
        });
    }

    /// <summary>A row the tables cannot hold as it is: stored without what it lacks, or not stored, and counted in a finding.</summary>
    [TestCase("a row that names no protein", "dia_precursors_without_accession", "1 precursor row(s) (1 precursor(s)) name no protein", "precursors", 32)]
    [TestCase("a row with no full sequence", "dia_precursors_unparsed", "1 precursor row(s) of 1 full sequence(s) gave no ProForma", "precursors", 31)]
    [TestCase("two names of one precursor in one run", "dia_quantities_colliding", "2 precursor quantities are not stored", "quant_values", 31)]
    public void ARowTheTablesCannotHoldAsItIsIsSaid(string what, string code, string message, string table, long rows)
    {
        Action<Folder> edit = what switch
        {
            "a row that names no protein" => f => SetFirst(f.Precursors, "Protein Accession", ""),
            "a row with no full sequence" => f => SetFirst(f.Precursors, "Full Sequence", ""),
            // UNIMOD:35 under two of the search's names: one ProForma, one precursor, two quantities in one run. Neither is
            // kept, so the 33 rows store 31 quantities.
            "two names of one precursor in one run" => f =>
            {
                SetFirst(f.Precursors, "Full Sequence", "M[Common Variable:Oxidation on M]AAAK");
                SetFirst(f.Precursors, "Base Sequence", "MAAAK");
                CopyFirst(f.Precursors, (header, cells) => cells[header.IndexOf("Full Sequence")] = "M[UniProt:Methionine (R)-sulfoxide on M]AAAK");
            },
            _ => throw new ArgumentException(what),
        };
        var result = Ingest(Build(edit));
        Assert.Multiple(() =>
        {
            Assert.That((string)Finding(result, code)["message"]!, Does.Contain(message));
            Assert.That(result.RowCounts[table], Is.EqualTo(rows));
        });
    }

    [Test]
    public void TheSearchsDesignIsKeptAsASource()
    {
        var result = Ingest(Build(f =>
        {
            Write(Path.Combine(f.Search, "ExperimentalDesign.tsv"),
                $"FileName\tCondition\tBiorep\tFraction\tTechrep\n{Old1}.raw\tA\t1\t1\t1\n{Old2}.raw\tB\t1\t1\t1\n");
            f.Inputs.Add(new JsonObject { ["path"] = $"run_dia/{Accession}/04_search/ExperimentalDesign.tsv", ["root"] = "work_root", ["role"] = "experimental_design" });
        }));
        Assert.That(SourceRoles(result), Does.Contain("experimental_design"));
        Assert.That(SourceRoles(_ok), Does.Not.Contain("experimental_design"), "a search that lists none keeps none");
    }

    [Test]
    public void AnIngestOfABundleAlreadyStoredWritesNothing()
    {
        var folder = Build();
        var store = Path.Combine(folder.Root, "store");
        var first = Ingester.Ingest(folder.Manifest, Accession, store, mmSettings: Settings);
        var again = Ingester.Ingest(folder.Manifest, Accession, store, mmSettings: Settings);
        Assert.That((first.Skipped, again.Skipped, again.BundleId, again.RowCounts["precursors"]), Is.EqualTo((false, true, first.BundleId, 32L)));
    }

    // --- refusals -------------------------------------------------------------------------------------------------------

    [TestCase("a filled quantity kind", "`Quantity State` is filled")]
    [TestCase("a quantity of 0", "must be finite and above 0")]
    [TestCase("a quantity that is no number", "must be finite and above 0")]
    [TestCase("a search cut at 5%", "FilterThreshold is 0.05")]
    [TestCase("a search whose threshold is unknown", "names its FilterThreshold")]
    [TestCase("a search whose task file is gone", $"(not found: run_dia/{Accession}/04_search/DiaLibrarySearchTask.toml)")]
    [TestCase("a record of another library", "describes a library of sha256 " + "bbbb")]
    [TestCase("no library", "names no input of role spectral_library")]
    [TestCase("a skipped run with rows", "as skipped")]
    [TestCase("a run with no rows that is not skipped", $"run {Old2}.raw has no row in AllDiaPrecursors.tsv")]
    [TestCase("a File Name that is no run", "'other.raw' is not one of this dataset's runs")]
    [TestCase("a DIA search declared DDA", "A DIA search is read only as DIA")]
    [TestCase("a DIA entry with no DIA table", "holds no AllDiaPrecursors.tsv")]
    public void IsRefused(string what, string message)
    {
        Action<Folder> edit = what switch
        {
            "a filled quantity kind" => f => SetFirst(f.Precursors, "Quantity State", "Value"),
            "a quantity of 0" => f => SetFirst(f.Precursors, "Precursor Quantity", "0"),
            "a quantity that is no number" => f => SetFirst(f.Precursors, "Precursor Quantity", "NaN"),
            "a search cut at 5%" => f => Write(f.Task, File.ReadAllText(f.Task).Replace("FilterThreshold = 0.01", "FilterThreshold = 0.05")),
            "a search whose threshold is unknown" => f => Write(f.Task, File.ReadAllText(f.Task).Replace("FilterThreshold = 0.01", "")),
            "a search whose task file is gone" => f => File.Delete(f.Task),
            "a record of another library" => f => f.RecordDoc["library"]!["sha256"] = new string('b', 64),
            "no library" => f => f.Inputs.Remove(f.Inputs.Single(i => (string?)i!["role"] == "spectral_library")),
            "a skipped run with rows" => f => f.DiaBlock["runs_skipped"] = new JsonObject { [$"{Old2}.raw"] = "calibration failed" },
            "a run with no rows that is not skipped" => f =>
                EditRows(f.Precursors, (header, cells) => cells[header.IndexOf("File Name")] == $"{Old2}.raw" ? null : cells),
            "a File Name that is no run" => f => SetFirst(f.Precursors, "File Name", "other.raw"),
            "a DIA search declared DDA" => f => f.Acquisition = "DDA",
            "a DIA entry with no DIA table" => f => File.Delete(f.Precursors),
            _ => throw new ArgumentException(what),
        };
        var folder = Build(edit);
        var e = Assert.Throws<IngestException>(() => Ingest(folder), what);
        Assert.That(e!.Message, Does.Contain(message));
    }
}
