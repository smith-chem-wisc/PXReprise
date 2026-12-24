using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest.Sources;
using PXReprise.Mcp;

namespace PXReprise.Data.Tests;

/// <summary>The C# MCP tools answer every call in the corpus with the bytes the Python 0.32.0 server sends.</summary>
/// <remarks>
/// <para>Expected answers are Python's own: each call went through <c>mcp.CatalogServer</c> as <c>bound_tools</c>
/// sends it and was rendered as the Python SDK renders it for the agent (<c>pydantic_core.to_json(result,
/// fallback=str, indent=2)</c>); see <c>Fixtures/mcp/PROVENANCE.md</c>. Both sides read the same catalog file.</para>
/// <para>Normalised, and nothing else: <c>elapsed_seconds</c> (a wall clock), <c>served_by</c> (the serving
/// package's version) and the catalog's path as each side was given it.</para>
/// </remarks>
[NonParallelizable]
public class McpParityTests
{
    // Every expectation here was written by Python 0.32.0, on schema 0.0.13.
    private IDisposable? _schema;
    [SetUp] public void PinPythonSchema() => _schema = SchemaContract.Python0320();
    [TearDown] public void UnpinPythonSchema() => _schema?.Dispose();

    private static string Fixtures => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures");
    private const string RealCatalog = "F:/aging_data/repo/catalog.duckdb";

    private string _scratch = "";

    [OneTimeSetUp]
    public void Scratch()
    {
        _scratch = Path.Combine(Path.GetTempPath(), "datarepo-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_scratch);
        // The Python answered on a machine in America/Chicago, and a TIMESTAMP WITH TIME ZONE is rendered in the
        // session's zone, so these tests answer in that zone on any machine.
        Sandbox.TimeZoneOverride = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    }

    [OneTimeTearDown]
    public void RemoveScratch()
    {
        Sandbox.TimeZoneOverride = null;
        if (Directory.Exists(_scratch)) Directory.Delete(_scratch, true);
    }

    private string Gunzip(string gz, string name)
    {
        var path = Path.Combine(_scratch, name);
        if (File.Exists(path)) return path;
        using var input = new GZipStream(File.OpenRead(gz), CompressionMode.Decompress);
        using var output = File.Create(path);
        input.CopyTo(output);
        return path;
    }

    private static JsonElement ReadExpected(string path)
    {
        using var stream = path.EndsWith(".gz", StringComparison.Ordinal)
            ? (Stream)new GZipStream(File.OpenRead(path), CompressionMode.Decompress)
            : File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.Clone();
    }

    [Test]
    public void OnTheSiteFixtureCatalogEveryAnswerIsPythons()
    {
        var catalog = Gunzip(Path.Combine(Fixtures, "site", "catalog.duckdb.gz"), "fixture.duckdb");
        AssertParity(catalog, ReadExpected(Path.Combine(Fixtures, "mcp", "expected_fixture.json.gz")));
    }

    [Test]
    public void OnTheStudyFixtureCatalogEveryAnswerIsPythons()
    {
        var catalog = Gunzip(Path.Combine(Fixtures, "mcp", "catalog_study.duckdb.gz"), "study.duckdb");
        AssertParity(catalog, ReadExpected(Path.Combine(Fixtures, "mcp", "expected_study.json.gz")));
    }

    /// <summary>aging's serving catalog, read only. Needs <c>DATAREPO_MCP_PARITY_DIR</c> holding <c>real.json</c>,
    /// the Python's answers on that file (<c>mcp_parity.py F:/aging_data/repo/catalog.duckdb real.json --real</c>).
    /// Inconclusive, not failed, when the catalog has been rebuilt since.</summary>
    [Test, Category("RealData")]
    public void OnTheRealCatalogEveryAnswerIsPythons()
    {
        var dir = Environment.GetEnvironmentVariable("DATAREPO_MCP_PARITY_DIR");
        if (!File.Exists(RealCatalog) || string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, "real.json")))
            Assert.Ignore($"needs {RealCatalog} and DATAREPO_MCP_PARITY_DIR/real.json");
        var expected = ReadExpected(Path.Combine(dir!, "real.json"));
        var pythonId = expected.GetProperty("_about").GetProperty("catalog_id").GetString();
        using (var server = new CatalogServer(RealCatalog))
            if (PyValues.Str(server.Identity.CatalogId) != pythonId)
                Assert.Inconclusive($"the catalog has been rebuilt since real.json was written from {pythonId}");
        AssertParity(RealCatalog, expected);
    }

    private void AssertParity(string catalog, JsonElement expected)
    {
        var differences = Compare(catalog, expected, out var compared);
        TestContext.Out.WriteLine($"{compared} calls compared, {differences.Count} differ");
        if (differences.Count > 0)
        {
            var report = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"mcp-differences-{TestContext.CurrentContext.Test.Name}.txt");
            File.WriteAllText(report, string.Join("\n\n", differences));
            TestContext.AddTestAttachment(report);
        }
        Assert.That(differences, Is.Empty, string.Join("\n\n", differences.Take(5)));
        Assert.That(compared, Is.GreaterThanOrEqualTo(150));
    }

    /// <summary>Every call of <paramref name="expected"/> answered by the C# server; each difference as a report.</summary>
    public static List<string> Compare(string catalog, JsonElement expected, out int compared)
    {
        var about = expected.GetProperty("_about");
        var pythonPath = SourcesPy.PathStr(about.GetProperty("catalog").GetString()!);
        var differences = new List<string>();
        compared = 0;
        CatalogServer? server = null;
        string? serverKey = null;
        try
        {
            foreach (var call in expected.GetProperty("calls").EnumerateArray())
            {
                var key = call.GetProperty("server").GetRawText();
                if (key != serverKey)
                {
                    server?.Dispose();
                    server = NewServer(catalog, call.GetProperty("server"));
                    serverKey = key;
                }
                var id = call.GetProperty("id").GetString();
                var tool = call.GetProperty("tool").GetString()!;
                var args = call.GetProperty("args");
                // Aging layer 0.8.0 has no FitRefusal: a refusal's reason is an open status now (DATAREPO-92). Python described the
                // enum, and this server says it knows none of that name, so there is no answer to compare.
                if (tool == "describe" && args.TryGetProperty("target", out var named) && named.ValueKind == JsonValueKind.String && named.GetString() == "FitRefusal")
                {
                    if (SchemaDocs.StudyEnums["aging"].ContainsKey("FitRefusal")) differences.Add($"call {id}: FitRefusal is back, so compare it");
                    continue;
                }
                string actual;
                try
                {
                    actual = PydanticJson.Serialize(Invoke(server!, tool, args));
                }
                catch (Exception exc) when (exc is not DataRepoException)
                {
                    actual = $"<exception {exc.GetType().Name}: {exc.Message}>";
                }
                string wanted = call.TryGetProperty("text", out var text)
                    ? text.GetString()!
                    : $"<exception {call.GetProperty("exception").GetString()}: {call.GetProperty("message").GetString()}>";
                if (!call.TryGetProperty("text", out _) && actual.StartsWith("<exception ", StringComparison.Ordinal))
                {
                    // Python raised something that is not a DataRepoError (the SDK reports it as a tool error):
                    // the C# must raise too. The type names are each language's own.
                    actual = wanted;
                }
                compared++;
                var a = Normalise(actual, SourcesPy.PathStr(catalog));
                var w = Normalise(wanted, pythonPath);
                if (a != w && Unordered(a) != Unordered(w))
                    differences.Add($"call {id} {tool}({args.GetRawText()}):\n{FirstDifference(w, a)}");
            }
        }
        finally
        {
            server?.Dispose();
        }
        return differences;
    }

    private static CatalogServer NewServer(string catalog, JsonElement kwargs)
    {
        var timeout = kwargs.TryGetProperty("timeout_seconds", out var t) ? t.GetDouble() : Sandbox.TimeoutSecondsDefault;
        var rows = kwargs.TryGetProperty("row_cap", out var r) ? r.GetInt32() : Sandbox.RowCap;
        var chars = kwargs.TryGetProperty("char_cap", out var c) ? c.GetInt32() : Sandbox.CharCap;
        return new CatalogServer(catalog, timeout, rows, chars);
    }

    private static Dictionary<string, object?> Invoke(CatalogServer server, string tool, JsonElement args)
    {
        string? Str(string name) => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        long? Int(string name) => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;
        return tool switch
        {
            "describe" => Mcp.Mcp.Call(server, "describe", target: Str("target"), detail: Str("detail") ?? "concise"),
            "search" => Mcp.Mcp.Call(server, "search", query: Str("query"), kind: Str("kind"), limit: Int("limit") ?? CatalogServer.SearchLimit),
            _ => Mcp.Mcp.Call(server, "sql", query: Str("query"), maxRows: Int("max_rows")),
        };
    }

    private static readonly Regex Elapsed = new("\"elapsed_seconds\": [^,\\n]+", RegexOptions.CultureInvariant);
    private static readonly Regex ServedBy = new("\"served_by\": \"datarepo [^\"]*\"", RegexOptions.CultureInvariant);

    /// <summary>DuckDB's <c>threads</c> setting is the machine's core count (64 where the fixtures were made, 4 on a
    /// CI runner): environment, not output. Found by CI on Linux, 2026-10-04.</summary>
    private static readonly Regex Threads = new("(\"threads\",\\s*)\"\\d+\"", RegexOptions.CultureInvariant);

    /// <summary>The descriptions schema 0.0.14 rewrote (G76's two columns; covered_zero in the occupancy state and
    /// floor) and schema 0.0.15 (G87: <c>runs.instrument_model</c> and <c>runs.acquisition_datetime</c>),
    /// by their opening words in 0.0.13 (Python's answers) and in the current schema (this server's). The server describes
    /// a column with the schema it was built against, so these, and only these, are expected to differ; a JSON
    /// string cannot hold a bare quote, so each mask ends where its string does, however the answer cut it.</summary>
    private static readonly (Regex Pattern, string Mask)[] SchemaDelta =
    [
        .. new[]
        {
            ("is_unique", "PARSIMONY-unique: `protein_accessions` holds"),
            ("is_unique", "GENE-unique, from the SEARCHED sequences"),
            ("is_isoform_specific", "NOT POPULATED: NULL on every row. The ingester does not compute it yet"),
            ("is_isoform_specific", "SEQUENCE-unique, from the searched sequences"),
            ("occupancy_state", "quantified, floor, count_only or intensity_unassigned (DEF-OCC-COUNTONLY)"),
            ("occupancy_state", "quantified, floor, covered_zero, count_only or intensity_unassigned"),
            ("intensity_is_floor", "True for `occupancy_state = floor`: a fraction of 0 whose numerator"),
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + "[^\"]*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten in schema 0.0.14>")),
        // Schema 0.0.15 (G87): the run's instrument and start time, now read per run from the QC report.
        .. new[]
        {
            ("instrument_model", "Instrument model from the raw file header."),
            ("instrument_model", "Instrument model name. From the producer's spectra QC report"),
            ("acquisition_datetime", "From the raw file header (J14 batch/date checks, H4)."),
            ("acquisition_datetime", "When acquisition started, in UTC. Filled ONLY when"),
            // The new text contains the old one, so it is masked first.
            ("provenance_schema", "The record's own `schema` value, e.g. aging-provenance/2."),
            ("provenance_schema", "e.g. aging-provenance/2."),
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + "[^\"]*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten in schema 0.0.15>")),
        // GO-D7 (go 023): protein_localizations' qualifiers are per accession. Descriptions only, no column changed.
        .. new[]
        {
            // The new text contains the old one, so it is masked first.
            ("evidence", "Evidence code or note from the source. For go's rows"),
            ("evidence", "Evidence code or note from the source."),
            ("inherited", "go's `inherited`: the term reached this accession"),
            ("inherited", "True when THIS accession is in go's `accession_inherited`"),
            ("propagated", "go's `propagated`: the term was reached by ancestor propagation"),
            ("propagated", "True when THIS accession is not in go's `accession_direct`"),
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + "[^\"]*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten for GO-D7>")),
        // PXR-R21 (1.3.3): a modification name can hold ':'. Description only, no column changed.
        .. new[]
        {
            ("ptm_site_id", "<dataset_id>:<accession>:<residue><position>:<modification_name>, with '@<site_type>' appended ONLY"),
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + "[^\"]*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten for PXR-R21>")),
        // DATAREPO-80 (aging layer 0.6.0): curated_sample_characteristics.name takes any SDRF header. Description only.
        .. new[]
        {
            ("name", "The characteristic, written the way an SDRF column header is"),
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + "[^\"]*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten for DATAREPO-80>")),
        // D48 step 2 (catalog format 13): PSMs stay in the bundles, so their two counts are the bundle's own. Descriptions only.
        .. new[]
        {
            ("n_psms_1pct", "PSMs passing the producer's acceptance rule (`psms_1pct`)."),
            ("n_psms_1pct", "Target PSMs passing the producer's acceptance rule, as the ingest counted them"),
            ("n_psms_all", "Every PSM row, decoys and above-threshold matches included."),
            ("n_psms_all", "Every PSM row the dataset's bundle holds"),
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + "[^\"]*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten for D48 step 2>")),
        // Schema 0.0.16 (1.4.0): pooled assays (PXR-R23), split-search dataset ids (G95), sdrf's new source word (G104 a).
        // Where the new text contains the old one, it is masked first.
        .. new[]
        {
            ("assays", "One (run, channel) measurement of one sample. Label-free"),
            ("assays", "The unit every quantity attaches to (D5). Of two kinds"),
            ("assay_id", "`<run_id>:<channel>` for a run's assay"),
            ("assay_id", "<run_id>:<channel>"),
            ("sample_id", "Sample measured in this assay: the SDRF sample"),
            ("sample_id", "Sample measured in this assay."),
            ("run_id", "Raw file this assay belongs to. NULL exactly when"),
            // 0.0.13's text for assays.run_id is also psms' and runs-keyed tables', unchanged there and masked alike.
            ("run_id", "Raw file this row belongs to."),
            ("assay_id", "Assay (run x channel) this value was measured in."),
            ("assay_id", "The assay this value was measured in: a run's"),
            ("assay_id", "The run's (or sample group's) assay."),
            ("assay_id", "The run's or the sample group's assay."),
            ("dataset_id", "ProteomeXchange accession, e.g. PXD036557. One deposit searched in several parts"),
            ("dataset_id", "ProteomeXchange accession, e.g. PXD036557."),
            ("source", "Where this value came from, per the SDRF's own"),
            ("fraction_source", "Where the SDRF's fraction came from"),
            // DATAREPO-84: source_db names a non-UniProt entry's own source (1.4.0's text, then 0.0.13's).
            ("source_db", "Where the entry came from: `uniprot` for a Swiss-Prot"),
            ("source_db", "uniprot, or the custom database that supplied it"),
            // These texts hold escaped quotes (`\"label_free\"`), so the mask runs to the string's real end.
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + @"(?:[^""\\]|\\.)*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten in schema 0.0.16>")),
        // 1.4.1 (AGING-R1): what unique and shared mean depends on the MetaMorpheus release. Descriptions only; the new
        // text contains the old, so it is masked first.
        .. new[]
        {
            ("unique_peptides", "Number of peptides unique to this group, as the producing search counted them"),
            ("unique_peptides", "Number of peptides unique to this group."),
            ("shared_peptides", "Number of peptides shared with other groups, as the producing search counted them"),
            ("shared_peptides", "Number of peptides shared with other groups."),
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + "[^\"]*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten for AGING-R1>")),
        // 1.4.0 gives dataset_overview.n_quant_values a description it never had (pooled values count too), so the
        // Python answer has nothing to mask it to: it is removed, from the column line and from the detailed answer.
        (new Regex(@" -- Rows in `quant_values` for this dataset: (?:(?! \[\d)[^""\\]|\\.)*", RegexOptions.CultureInvariant), ""),
        (new Regex(@",\s*""means"": ""Rows in `quant_values` for this dataset: (?:[^""\\]|\\.)*""", RegexOptions.CultureInvariant), ""),
        // 1.4.2 (PXReprise 082, PXR-R44) rewrites psms' two matched-ion descriptions: the columns were never filled, and
        // the old text claimed a verbatim fragment list. Each exact text, old and new, masks to one placeholder per column;
        // nothing around them is consumed, so the rest of each line (the NULL notice) is still compared.
        .. new[]
        {
            ("matched_ion_series", "Producer's annotated fragment list, verbatim (F7; full evidence is R14)."),
            ("matched_ion_series", "Reserved for the producer's annotated fragment list (F7; full evidence is R14). NOT FILLED: no ingest has ever written it, so it is null in every row of every bundle; null here never means that no fragment ion matched (PXReprise 082, PXR-R44)."),
            ("matched_ion_count", "Number of matched fragment ions."),
            ("matched_ion_count", "Reserved for the number of matched fragment ions. NOT FILLED: null in every row of every bundle, as `matched_ion_series` says; never read a null as zero matched ions."),
        }.Select(d => (new Regex(Regex.Escape(d.Item2), RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten for PXR-R44>")),
        // 1.5.0 (D56, schema 0.0.17) removes those two columns from the schema. A parity catalog still holds them (Python
        // wrote them, SchemaContract.RemovedColumns), but the schema has no description left to give, so only the
        // placeholder above is removed from the Python answer, from the column line and from the detailed answer; the
        // columns themselves and their NULL notices are still compared.
        (new Regex(@" -- <matched_ion_(?:series|count): rewritten for PXR-R44>", RegexOptions.CultureInvariant), ""),
        (new Regex(@",\s*""means"": ""<matched_ion_(?:series|count): rewritten for PXR-R44>""", RegexOptions.CultureInvariant), ""),
        // 1.5.0 (logs 034/035, D59, schema 0.0.17, mzLib 1.0.598) makes every gene-resolution run v2: definition_id's
        // description, the table's producer sentence and ensembl_xref_sha256's last sentence are rewritten. Each old and new
        // text masks to one placeholder; everything around them is still compared.
        .. new[]
        {
            "`logs:DEF-GENE-RESOLUTION v1`. A run without Ensembl's xref is not v1 and is refused by the runner (logs 017 section 3).",
            SchemaColumn("gene_resolutions", "definition_id"),
        }.Select(text => (new Regex(Regex.Escape(text), RegexOptions.CultureInvariant), "<definition_id: rewritten for logs 034>")),
        .. new[]
        {
            "Producer: logs (the method, `logs:DEF-GENE-RESOLUTION v1`); the rows' inputs are the operator's.",
            "Producer: logs (the method, `logs:DEF-GENE-RESOLUTION v2` from datarepo 1.5.0, v1 before; `definition_id` says which); the rows' inputs are the operator's.",
        }.Select(text => (new Regex(Regex.Escape(text), RegexOptions.CultureInvariant), "<gene_resolutions producer: rewritten for logs 034>")),
        .. new[]
        {
            "Always present: v1 requires the xref.",
            "Always present: v1 and v2 both require the xref.",
        }.Select(text => (new Regex(Regex.Escape(text), RegexOptions.CultureInvariant), "<ensembl_xref_sha256: rewritten for logs 034>")),
        // 1.5.0 (G127, schema 0.0.17) rewrites samples.condition's description: it holds only the disease's name. The old and
        // the new text each mask to one placeholder; the column line around them is still compared.
        .. new[]
        {
            "Free-text condition, e.g. HGPS, caloric restriction (B7, I4).",
            "The disease's name as the SDRF's `characteristics[disease]` gives it, without its ontology term (that is `disease`). Nothing else is read into this column: a treatment, diet or other intervention is never here, whatever the column's name suggests. Look for those in `sample_characteristics` (e.g. `name = 'characteristics[treatment]'`). NULL when the SDRF read gives no disease (B7, I4; G127).",
        }.Select(text => (new Regex(Regex.Escape(text), RegexOptions.CultureInvariant), "<condition: rewritten for G127>")),
        // Schema 0.0.18 (the DIA ingest, G158 (b)) says what three DDA texts mean in a DIA dataset. Each new text holds the old
        // one, so it is masked first; old and new mask to one placeholder, and the line around them is still compared.
        .. new[]
        {
            (SchemaTable("ptm_sites"), "ptm_sites"),
            ("One modified residue on one protein in one dataset, from PSM evidence.", "ptm_sites"),
            (SchemaColumn("peptidoforms", "n_psms"), "n_psms"),
            ("Number of PSMs supporting this row.", "n_psms"),
            (SchemaColumn("quant_values", "detection_type"), "detection_type"),
            ("How the value was obtained: MS/MS or match-between-runs.", "detection_type"),
        }.Select(d => (new Regex(Regex.Escape(d.Item1), RegexOptions.CultureInvariant), $"<{d.Item2}: rewritten in schema 0.0.18>")),
        // Schema 0.0.19 (QuantProject v3.44, OCCZERO-Q1) says a covered-zero's 0 is a bound. Two descriptions gain a sentence;
        // old and new mask to one placeholder each (occupancy_state and intensity_is_floor are masked since 0.0.14).
        .. new[] { "modified_fraction_count", "modified_fraction_intensity" }
            .SelectMany(c => new[] { SchemaColumn("ptm_stoichiometry", c), FrozenColumn("0.0.13", "datarepo.yaml", "PtmStoichiometry", c) }.Select(text => (c, text)))
            .Select(d => (new Regex(Regex.Escape(d.text), RegexOptions.CultureInvariant), $"<{d.c}: rewritten in schema 0.0.19>")),
        .. new[]
        {
            "One row per (site, run) where a MODIFIED form was seen; a site seen only unmodified has no row, and absence is NA, never 0 (DEF-OCC-ABSENT).",
            "One row per (site, run or sample group) with an entry: a modified form was seen there, or the site was covered and none was (`occupancy_state` `covered_zero`, which only MetaMorpheus 1.1.13 on writes). A site with no entry has no row, and absence is NA, never 0 (DEF-OCC-ABSENT).",
        }.Select(text => (new Regex(Regex.Escape(text), RegexOptions.CultureInvariant), "<ptm_stoichiometry's rows: rewritten in schema 0.0.19>")),
        // Catalog format 19 (PXR-R98) says what a NULL protein-group count means. Each description gains a sentence at its end, which is
        // removed, so the text both answers share is still compared.
        (new Regex(" " + Regex.Escape(CatalogBuilder.NoProteinGroupsDoc), RegexOptions.CultureInvariant), ""),
        (new Regex(Regex.Escape(" A dataset whose protein groups are not included has no rows here, which is not ") + @"\\""no protein\\"""
            + Regex.Escape(": its `dataset_overview.n_protein_groups_1pct` is NULL."), RegexOptions.CultureInvariant), ""),
        // Format 19 also leaves a flag about the machine out of n_open_findings, and says so.
        (new Regex(Regex.Escape(CatalogBuilder.LowCoreUseDoc), RegexOptions.CultureInvariant), ""),
        (new Regex(Regex.Escape(CatalogBuilder.ReagentSitesDoc), RegexOptions.CultureInvariant), ""),
        // Format 20 says which spectra peptidoforms_1pct.n_psms counts, where Python said nothing: the whole text is removed.
        (new Regex(" -- " + Regex.Escape(CatalogBuilder.EverySpectrumDoc), RegexOptions.CultureInvariant), ""),
        (new Regex(@",\s*""means"": """ + Regex.Escape(CatalogBuilder.EverySpectrumDoc) + @"""", RegexOptions.CultureInvariant), ""),
        // Schema 0.0.19 says whose q-value each one is: the peptide's, or a spectrum's. Both were called the supporting PSMs'.
        .. new[]
        {
            SchemaColumn("peptidoforms", "best_q_value"), SchemaColumn("peptidoforms", "best_q_value_notch"), SchemaColumn("ptm_sites", "best_q_value"),
            "Lowest q-value among the supporting PSMs.", "Lowest notch q-value among the supporting PSMs.",
        }.Select(text => (new Regex(Regex.Escape(text), RegexOptions.CultureInvariant), "<a best q-value: rewritten in schema 0.0.19>")),
        (new Regex(Regex.Escape(" No dataset in the instance populates this table today: the three ingested SDRFs carry only organism and biological replicate."),
            RegexOptions.CultureInvariant), ""),
        // Schema 0.0.19 (G178) says that a decoy can have quantities. quant_values' description gains the sentences at its end, which are
        // removed, so the text both answers share is still compared.
        (new Regex(Regex.Escape(" A decoy can have quantities too: a DDA search's decoy protein groups do, and so do the decoy precursors a DIA search "
            + "lists. Before summing or averaging, join the feature (`protein_groups`, `precursors`) and leave out `target_decoy = 'decoy'`, or join a "
            + "`_1pct` view, which holds no decoy."), RegexOptions.CultureInvariant), ""),
        // 1.5.0 also adds sdrf's word `community sdrf` to sample_characteristics.source and runs.fraction_source. Both
        // descriptions are already masked whole since schema 0.0.16 (above), so no mask is added for it.
        // 1.4.5 (PXR-R32, catalog format 16): the indexes count DEPOSITS, so their dataset columns are reworded; old and new
        // texts mask to one placeholder per column. dataset_overview gains one sentence, and peptide_index.n_datasets a
        // description Python never had: only those are removed, so the text both answers share is still compared.
        .. new[]
        {
            ("n_datasets", "Datasets whose search DATABASE held this accession."),
            ("n_datasets", "DEPOSITS (ProteomeXchange accessions, `dataset_overview.accession`) whose search"),
            ("n_datasets_1pct", "Datasets where the accession has evidence that passed acceptance"),
            ("n_datasets_1pct", "DEPOSITS where the accession has evidence that passed acceptance"),
            ("n_datasets_contaminant", "Datasets in which this accession is labelled a contaminant."),
            ("n_datasets_contaminant", "Deposits in which this accession is labelled a contaminant, in any"),
            ("dataset_ids_1pct", "The datasets `n_datasets_1pct` counted, same caveat."),
            ("dataset_ids_1pct", "The datasets (searches) behind `n_datasets_1pct`, same caveat."),
            ("dataset_ids", "Every dataset whose database held it, same caveat as `n_datasets`."),
            ("dataset_ids", "Every dataset (search) whose database held it, same caveat as `n_datasets`."),
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + @"(?:[^""\\]|\\.)*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten for PXR-R32>")),
        (new Regex(@" A dataset is one SEARCH: a deposit searched in parts(?:[^""\\]|\\.)*?never by counting rows\.", RegexOptions.CultureInvariant), ""),
        (new Regex(@" -- DEPOSITS \(`dataset_overview\.accession`\) with an accepted peptidoform(?:(?! \[\d)[^""\\]|\\.)*", RegexOptions.CultureInvariant), ""),
        (new Regex(@",\s*""means"": ""DEPOSITS \(`dataset_overview\.accession`\) with an accepted peptidoform(?:[^""\\]|\\.)*""", RegexOptions.CultureInvariant), ""),
        // 1.5.0 (D55, catalog format 17): peptidoforms_1pct follows each search's confidence rule. Its description, old and
        // new, masks to one placeholder. dataset_overview gains one sentence, and n_peptidoforms_1pct a description Python
        // never gave it: only those are removed, so the text both answers share is still compared.
        .. new[]
        {
            "`peptidoforms` with the acceptance rule applied: target, `best_q_value <= 0.01` and `best_q_value_notch <= 0.01` "
            + "where there is one. **No notch-resolution clause** -- that is a PSM rule, and applying it here cost exactly 3 "
            + "rows on each of aging's two larger datasets and produced a `count_mismatch` against a dataset that matched "
            + "the producer perfectly (fixed in ingester 0.8.0).",
            CatalogDescription("peptidoforms_1pct"),
        }.Select(text => (new Regex(Regex.Escape(text), RegexOptions.CultureInvariant), "<peptidoforms_1pct: rewritten for D55>")),
        (new Regex(Regex.Escape(" " + CatalogBuilder.OverviewPeptidoformException.TrimEnd()), RegexOptions.CultureInvariant), ""),
        (new Regex(" -- " + Regex.Escape(CatalogBuilder.OverviewPeptidoformsDoc), RegexOptions.CultureInvariant), ""),
        (new Regex(@",\s*""means"": """ + Regex.Escape(CatalogBuilder.OverviewPeptidoformsDoc) + @"""", RegexOptions.CultureInvariant), ""),
    ];

    /// <summary>Aging layer 0.7.0 (1.5.0 item 14 c, DEF-AGE-EFFECT-META v1.4): <c>age_effect_meta</c>'s description is
    /// rewritten (from its opening words, old and new, to the string's end).</summary>
    private static readonly (Regex Pattern, string Mask)[] AgingLayer070 =
    [
        (new Regex(Regex.Escape("The pooled age effect for one feature ACROSS datasets. Content is `aging:DEF-AGE-EFFECT-META v1")
            + @"(?:[^""\\]|\\.)*", RegexOptions.CultureInvariant), "<age_effect_meta: rewritten in aging layer 0.7.0>"),
        // age_effect_meta.quant_method left the layer at 0.7.0 (method_scope took its place), so the C# server, describing a
        // Python catalog that still has the column, has no prose for it: only Python's description is removed.
        (new Regex(Regex.Escape(" -- Part of the key, and a hard stratification: label-free and TMT are never pooled. One of: label_free, isobaric, metabolic, none."),
            RegexOptions.CultureInvariant), ""),
        (new Regex(@",\s*""means"": ""Part of the key, and a hard stratification: label-free and TMT are never pooled\.(?:[^""\\]|\\.)*""",
            RegexOptions.CultureInvariant), ""),
        .. new[]
        {
            "`aging:DEF-AGE-EFFECT-META v1.2` (v1.2 added `organism` to the key and the never-pool-across-organism rule).",
            StudyColumn("aging", "age_effect_meta", "definition_id"),
        }.Select(text => (new Regex(Regex.Escape(text), RegexOptions.CultureInvariant), "<age_effect_meta.definition_id: rewritten in aging layer 0.7.0>")),
    ];

    /// <summary>Aging layer 0.8.0 (DATAREPO-92, -104, DEF-AGE-EFFECT v4): the two age-effect tables' descriptions and several columns'
    /// are rewritten, each old and new text masking to one placeholder. <c>age_effect_refusals.fit_refused</c> left the layer, so
    /// the C# server, describing a Python catalog that still has it, has no prose and no values for it: only Python's are removed.</summary>
    private static readonly (Regex Pattern, string Mask)[] AgingLayer080 =
    [
        .. new[]
        {
            ("age_effects", "The estimated change in one measured quantity, for one feature, per DECADE"),
            ("age_effects", "One age effect: how one measured quantity of one feature differs with donor age"),
            ("age_effect_refusals", "One fit that was NOT performed, and why."),
        }.Select(d => (new Regex(Regex.Escape(d.Item2) + @"(?:[^""\\]|\\.)*", RegexOptions.CultureInvariant), $"<{d.Item1}: rewritten in aging layer 0.8.0>")),
        .. new[]
        {
            ("age_effects", "AgeEffect", "age_centre_years"), ("age_effects", "AgeEffect", "model_form"), ("age_effects", "AgeEffect", "stratum"),
            ("age_effects", "AgeEffect", "beta"), ("age_effects", "AgeEffect", "q_value"), ("age_effects", "AgeEffect", "definition_id"),
            ("age_effect_refusals", "AgeEffectRefusal", "model_form"), ("age_effect_refusals", "AgeEffectRefusal", "definition_id"),
            ("age_effect_meta", "AgeEffectMeta", "beta_meta"), ("age_effect_meta", "AgeEffectMeta", "n_datasets"), ("age_effect_meta", "AgeEffectMeta", "dataset_ids"),
            ("age_effect_meta", "AgeEffectMeta", "i_squared"), ("age_effect_meta", "AgeEffectMeta", "tau2"), ("age_effect_meta", "AgeEffectMeta", "n_direction_agree"),
            ("age_effect_meta", "AgeEffectMeta", "n_direction_disagree"), ("age_effect_meta", "AgeEffectMeta", "leave_one_out_max_delta"),
        }.SelectMany(d => new[] { StudyColumn("aging", d.Item1, d.Item3), FrozenColumn("0.0.14", "study/aging.yaml", d.Item2, d.Item3) }
            .Select(text => (new Regex(Regex.Escape(text), RegexOptions.CultureInvariant), $"<{d.Item1}.{d.Item3}: rewritten in aging layer 0.8.0>"))),
        (new Regex(Regex.Escape(" -- Why. Closed list from the definition's section 5. One of: ") + "[a-z_, ]+\\.", RegexOptions.CultureInvariant), ""),
    ];

    /// <summary>A column's description in a frozen schema: the text Python 0.32.0 answered with.</summary>
    private static string FrozenColumn(string version, string file, string cls, string column)
    {
        var yaml = new YamlDotNet.RepresentationModel.YamlStream();
        yaml.Load(new StringReader(File.ReadAllText(Path.Combine(DataPaths.Root, "schemas", "datarepo", "releases", version, file))));
        YamlDotNet.RepresentationModel.YamlNode node = yaml.Documents[0].RootNode;
        foreach (var key in new[] { "classes", cls, "attributes", column, "description" }) node = node[key];
        return ((YamlDotNet.RepresentationModel.YamlScalarNode)node).Value!;
    }

    private static string StudyColumn(string layer, string table, string column) =>
        SchemaDocs.StudyTables[layer][table].Columns.Single(c => c.Name == column).Description;

    private static string CatalogDescription(string table) => CatalogBuilder.DerivedDocs[table].Description;

    private static string SchemaTable(string table) => SchemaDocs.Tables[table].Description!;

    private static string SchemaColumn(string table, string column) =>
        SchemaDocs.Tables[table].Columns.Single(c => c.Name == column).Description;

    public static string Normalise(string text, string catalogPath)
    {
        foreach (var (pattern, mask) in SchemaDelta) text = pattern.Replace(text, mask);
        foreach (var (pattern, mask) in AgingLayer070) text = pattern.Replace(text, mask);
        foreach (var (pattern, mask) in AgingLayer080) text = pattern.Replace(text, mask);
        text = Threads.Replace(text, "$1\"<cores>\"");
        text = Elapsed.Replace(text, "\"elapsed_seconds\": \"<elapsed>\"");
        text = ServedBy.Replace(text, "\"served_by\": \"datarepo <version>\"");
        var escaped = PydanticJson.Serialize(catalogPath);
        return text.Replace(escaped[1..^1], "<catalog>");
    }

    /// <summary>The lists whose order the Python leaves to DuckDB: their <c>ORDER BY</c> is not total (findings by
    /// count, ptm_sites by site count, sample characteristics by sample count, metrics by dataset and name,
    /// localizations by protein count, peptides by dataset count), so DuckDB's parallel aggregation returns tied
    /// rows in a different order from one call to the next -- in the Python itself (calls 000-006 of the fixture
    /// corpus give four orders of one query). They are compared as multisets; every other list in order.</summary>
    private static readonly string[][] UnorderedPaths =
    [
        ["open_findings"],
        ["hits", "modification"], ["hits", "sample"], ["hits", "definition"], ["hits", "localization"], ["hits", "peptide"],
    ];

    /// <summary>The answer with the lists in <see cref="UnorderedPaths"/> sorted, or the text itself when it is not
    /// an object (an exception).</summary>
    private static string Unordered(string text)
    {
        if (!text.StartsWith('{')) return text;
        var node = System.Text.Json.Nodes.JsonNode.Parse(QuoteNonFinite(text))!;
        foreach (var path in UnorderedPaths)
        {
            System.Text.Json.Nodes.JsonNode? cursor = node;
            foreach (var step in path[..^1]) cursor = (cursor as System.Text.Json.Nodes.JsonObject)?[step];
            if (cursor is not System.Text.Json.Nodes.JsonObject parent || parent[path[^1]] is not System.Text.Json.Nodes.JsonArray list) continue;
            var sorted = list.Select(e => e?.ToJsonString() ?? "null").Order(StringComparer.Ordinal).ToList();
            parent[path[^1]] = new System.Text.Json.Nodes.JsonArray(sorted.Select(s => System.Text.Json.Nodes.JsonNode.Parse(s)).ToArray());
        }
        return node.ToJsonString();
    }

    /// <summary>pydantic writes NaN and the infinities as bare tokens; quote them so the text parses.</summary>
    private static string QuoteNonFinite(string text)
    {
        var sb = new StringBuilder(text.Length);
        var inString = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                sb.Append(c);
                if (c == '\\') sb.Append(text[++i]);
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') { inString = true; sb.Append(c); continue; }
            foreach (var token in new[] { "-Infinity", "Infinity", "NaN" })
            {
                if (string.CompareOrdinal(text, i, token, 0, token.Length) != 0) continue;
                sb.Append('"').Append(token).Append('"');
                i += token.Length - 1;
                goto next;
            }
            sb.Append(c);
            next:;
        }
        return sb.ToString();
    }

    private static string FirstDifference(string expected, string actual)
    {
        var e = expected.Split('\n');
        var a = actual.Split('\n');
        for (var i = 0; i < Math.Max(e.Length, a.Length); i++)
        {
            var el = i < e.Length ? e[i] : "<end>";
            var al = i < a.Length ? a[i] : "<end>";
            if (el == al) continue;
            var sb = new StringBuilder();
            sb.AppendLine($"  line {i + 1}");
            sb.AppendLine($"  python: {Clip(el)}");
            sb.Append($"  c#:     {Clip(al)}");
            return sb.ToString();
        }
        return "  (equal line by line; differ in line endings)";
    }

    private static string Clip(string s) => s.Length > 400 ? s[..400] + "..." : s;
}
