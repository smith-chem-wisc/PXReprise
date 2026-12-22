#:package DuckDB.NET.Data.Full@1.5.5
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
// PTM-annotated proteomes: each organism's reviewed UniProt proteome XML, plus the biological PTM sites
// GPTMD found across a question's catalog that UniProt does not annotate. A C# port of aging's
// results/ptm_db_2026-09-27/build_ptm_db.py (agingPTM-v1), same selection, same XML bytes (PXReprise D12: no Python).
//
// Selection (aging, 2026-09-27):
//   - catalog ptm_sites: target, best_q_value <= 0.01, best_ambiguity_level = '1';
//   - biological classes only (Bio below); deamidation, citrullination, Gla, sulfo-Y, ADP-ribosyl excluded, and since
//     agingPTM-v5 hydroxy-K, since agingPTM-v7 malonyl-K, since agingPTM-v11 dimethyl-K, dimethyl-R, succinyl-K,
//     glutaryl-K, crotonyl-K, butyryl-K and hydroxybutyryl-K; trimethyl-K only on histones (OnlyOnHistones) and,
//     since agingPTM-v11 again, hydroxy-P only before a collagen repeat's glycine (OnlyBeforeCollagenGlycine).
//     UniProt's own sites of these classes are not touched;
//   - n_psms >= --min-psms (5), summed over the organism's datasets;
//   - dropped when the accession is not in the proteome (isoforms), the residue or position disagrees, or UniProt
//     already has a 'modified residue' of the same chemistry there. mzLib loads only 'modified residue' and 'lipid
//     moiety-binding region' features, so GG and O-GlcNAc sites UniProt lists as cross-link/glycosylation are kept.
// Sites are written as mzLib's ProteinDbWriter writes GPTMD sites: <feature type="modified residue"
// description="<IdWithMotif>">, inserted before the entry's top-level <sequence length=...> line.
//
// --uniprot-sites regular (D61, D62; the maintainer, 2026-11-04: "let's stick with my principle"; agingPTM-v7 on): UniProt's
// own 'modified residue' features are kept only where a deposit NOT enriched for the site's class identifies the site
// (catalog ptm_sites: target, best_q_value <= 0.01, any ambiguity; the same accession and position, and either mzLib's
// name for the UniProt feature, "<description up to ';'> on <residue>", or the same Unimod id, so a GPTMD
// "Phosphorylation on S" at a UniProt "Phosphoserine" position counts). Enriched-for is --exclude-enriched's rows
// (declared plus measured), by class (Rules: phospho, acetylK, ...). Every other UniProt modified residue is left out of
// the written XML; no other line changes. UniProt is "already contaminated with enrichment data" (the user, 11-03), and
// a database's PTMs should mimic the sample's. Tested against entrapment, leave-one-out:
// peptides -0.6% to +0.9%, FDP equal or lower, 1-3% of UniProt-site peptides
// lost. Each UniProt site and its verdict go to --sites-out as uniprot_sites_<organism>.tsv. The default, "all", keeps
// every UniProt feature (agingPTM-v6 and earlier).
//   [--leave-out PXD...]   (repeatable) a deposit's sites do not count (the trial's leave-one-out)
//   With --from-sites, the verdicts are read back from DIR/uniprot_sites_<organism>.tsv.
//
// --blocked-cut-evidence drop (agingPTM-v11; the maintainer, 2026-12-21: "yes, drop the 284 cut-site sites from v11"; aging
// 490): a GPTMD site of a modification that blocks trypsin on K (BlockingOnK: acetyl, GG, trimethyl, as mzLib's
// CleavageBlockingModifications has them, #1119 and #1647) does not count a peptide that ENDS on the modified lysine while
// the protein goes on after it. Trypsin cannot cut there; searches without RespectCleavageBlockingModifications (label-free-dda
// before @12, MetaMorpheus 1.1.12 and earlier) still reported such peptides, and the spectral libraries already leave them out
// (LibraryCleaning). The site's target peptidoforms in its own datasets (catalog peptidoforms: the site's accession among
// theirs, the modification's Unimod id on a K, and the residues around it equal to the site's 15-residue sequence_window) are
// split into those at the cut and those inside. A site with any at the cut and fewer than --min-psms PSMs inside is dropped
// (blocked_cut_sites_<organism>.tsv, blocked_cut_isoform_sites.tsv); the check comes after every other one. A moved site
// (D91) is judged on the accession its evidence names. Needs --catalog. The default, count, counts every peptide
// (agingPTM-v10 and earlier).
//
// --peptidoform-1pct require (decision 0147, agingPTM-v12 on): a GPTMD site needs at least one target peptidoform at 1% that carries
// it, in its own datasets (catalog peptidoforms_1pct, each deposit's own 1% rule). ptm_sites' q is the site's, and a site can
// pass at 0.01 while every peptidoform behind it misses. Matching is --blocked-cut-evidence's, for every selected modification;
// a peptidoform cut at a blocked lysine does not count. Sites without one are dropped, after every other rule
// (no_1pct_peptidoform_sites_<organism>.tsv, no_1pct_peptidoform_isoform_sites.tsv). UniProt's own sites are not touched.
// Needs --catalog. The default, ignore, is agingPTM-v11 and earlier.
//
//   dotnet run BuildPtmDb.cs -- --catalog C.duckdb --out DIR --tag agingPTM-v2 --xml mouse=P.xml [--xml human=P.xml ...]
//                               [--min-psms 5] [--sites-out DIR] [--exclude-enriched data/ptm-db/enriched_ptm_exclusions_<date>.tsv]
//                               [--previous-proteome mouse=OLD.xml ...]   (D91) the proteome the earlier searches read: a
//                               site on an accession the --xml no longer has moves to its gene's current entry where the old
//                               sequence around it occurs exactly once (Relocate); each move goes to sites_moved_<organism>.tsv
//   dotnet run BuildPtmDb.cs -- --from-sites DIR ...   use DIR/sites_<organism>.tsv instead of the catalog (to prove the
//                               port: v1's site lists must rebuild v1's XMLs byte for byte)
//
// --mode isoforms: the port of aging's isoform_sites.py, for the D43 isoform XMLs
// (aging_isoforms_tier1-2_<organism>.xml). A biological site on an isoform accession (P02751-8) goes on the isoform only
// where MetaMorpheus's parsimony put it in a 1%-FDR target protein group that lists the isoform and NOT its canonical
// (aging's rule, 2026-09-27). A group listing both is ambiguous. Every site the rule assigns is written ("loose"); the
// "strict" column records the guard that the canonical is not also identified in that dataset. PSMs are summed over the
// qualifying datasets, >= --min-psms. A residue that disagrees with the isoform sequence stops the build.
//   dotnet run BuildPtmDb.cs -- --mode isoforms --catalog C.duckdb --out DIR --tag T --xml human=ISO.xml ...
//       writes isoform_site_verdicts.tsv and isoform_sites_selected.tsv to --sites-out, <xml>_<T>.xml, isoform_provenance_<T>.json
//   dotnet run BuildPtmDb.cs -- --mode isoforms --from-sites DIR ...   DIR/isoform_sites_selected.tsv instead of the catalog
// An Ensembl-only entry (<entry dataset="Ensembl">, aging D128: ENSMUSP00000292642) has no -N suffix to name its
// canonical. Its canonical is the Swiss-Prot entry of its gene in that organism's proteome: the one
// whose Ensembl gene ID matches the entry's, else the one whose primary gene name does; none or several leaves the
// entry unresolved (recorded in the provenance, no sites). The same rule then applies. Needs --proteome organism=path.
//       [--proteome mouse=UP000000589.xml ...]   the proteomes the Ensembl-only entries' canonicals are read from
//       [--accessions A,B,...]                   write sites on these accessions only (an update to some entries)
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using DuckDB.NET.Data;

var opt = Opts(args);
string outDir = Need("out"), tag = Need("tag");
int minPsms = int.Parse(opt.GetValueOrDefault("min-psms")?[0] ?? "5");
string? fromSites = opt.GetValueOrDefault("from-sites")?[0], catalog = opt.GetValueOrDefault("catalog")?[0];
if ((fromSites is null) == (catalog is null)) return Usage("give exactly one of --catalog or --from-sites");
string sitesOut = opt.GetValueOrDefault("sites-out")?[0] ?? outDir;
var xmls = (opt.GetValueOrDefault("xml") ?? new()).Select(s => s.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
if (xmls.Count == 0 || xmls.Keys.Any(k => !Orgs.Values.Contains(k))) return Usage("--xml organism=path, organism one of human, mouse, rat");
Directory.CreateDirectory(outDir);
Directory.CreateDirectory(sitesOut);
string mode = opt.GetValueOrDefault("mode")?[0] ?? "proteome";
// --exclude-enriched FILE (the maintainer, 2026-10-07): a site of a PTM class is not counted from a deposit that ENRICHES that
// class (phospho from a phospho enrichment, GG from a ubiquitin pulldown); applied to regular searches, enriched-for
// sites would flood them with false positives. FILE (declared): dataset<TAB>excluded_classes (comma-separated Bio
// classes)[<TAB>source]. To it the catalog adds MEASURED enrichment: any run whose 1% target PSMs carry phospho at
// >= --enriched-phospho-pct (5; whole proteomes run 0.1-0.3%) or GG at >= --enriched-gg-pct (2) excludes that class for
// the deposit. The list used is written to --sites-out as enriched_exclusions_used.tsv.
string? exclFile = opt.GetValueOrDefault("exclude-enriched")?[0];
double phPct = double.Parse(opt.GetValueOrDefault("enriched-phospho-pct")?[0] ?? "5", System.Globalization.CultureInfo.InvariantCulture);
double ggPct = double.Parse(opt.GetValueOrDefault("enriched-gg-pct")?[0] ?? "2", System.Globalization.CultureInfo.InvariantCulture);
var exclRows = exclFile is null ? new List<Exclusion>() : Exclusions(exclFile, catalog, phPct, ggPct);
var excluded = ModSet(exclRows);
JsonNode? exclProv = exclFile is null ? null : WriteExclusions(exclFile, catalog is not null, phPct, ggPct, sitesOut, exclRows);
var proteomes = (opt.GetValueOrDefault("proteome") ?? new()).Select(s => s.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
var only = opt.GetValueOrDefault("accessions")?[0].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
string uniprotSites = opt.GetValueOrDefault("uniprot-sites")?[0] ?? "all";
var leaveOut = (opt.GetValueOrDefault("leave-out") ?? new()).ToHashSet(StringComparer.Ordinal);
if (uniprotSites is not ("all" or "regular")) return Usage("--uniprot-sites is all (the default) or regular");
if (uniprotSites == "regular" && mode != "proteome") return Usage("--uniprot-sites regular is for --mode proteome");
if (uniprotSites == "regular" && catalog is not null && exclFile is null) return Usage("--uniprot-sites regular needs --exclude-enriched");
if (leaveOut.Count > 0 && uniprotSites != "regular") return Usage("--leave-out needs --uniprot-sites regular");
var enrichedFor = exclRows.Select(e => (e.Dataset, e.Class)).ToHashSet();
// --previous-proteome organism=path (D91, 2026-11-24): the proteome the earlier searches read. A site on an accession the
// current proteome no longer has moves to its gene's current entry (Relocate); without it, the site is dropped as before.
var previous = (opt.GetValueOrDefault("previous-proteome") ?? new()).Select(s => s.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
if (previous.Count > 0 && mode != "proteome") return Usage("--previous-proteome is for --mode proteome");
string blockedCut = opt.GetValueOrDefault("blocked-cut-evidence")?[0] ?? "count";
if (blockedCut is not ("count" or "drop")) return Usage("--blocked-cut-evidence is count (the default) or drop");
if (blockedCut == "drop" && catalog is null) return Usage("--blocked-cut-evidence drop needs --catalog: it reads the peptidoforms behind each site");
string onePercent = opt.GetValueOrDefault("peptidoform-1pct")?[0] ?? "ignore";
if (onePercent is not ("ignore" or "require")) return Usage("--peptidoform-1pct is ignore (the default) or require");
if (onePercent == "require" && catalog is null) return Usage("--peptidoform-1pct require needs --catalog: it reads the peptidoforms behind each site");
if (mode == "isoforms") return RunIsoforms(catalog, fromSites, outDir, sitesOut, tag, minPsms, xmls, proteomes, only, excluded, exclProv, blockedCut == "drop", onePercent == "require");
if (mode != "proteome") return Usage("--mode is proteome (the default) or isoforms");

var all = Stopwatch.StartNew();
var (meta, rows) = fromSites is null ? Select(catalog!, minPsms, excluded) : (null, FromSites(fromSites, xmls.Keys));
// --blocked-cut-evidence drop: each blocking site's evidence, at the cut and inside, over its own datasets.
var cutEvidence = blockedCut == "drop"
    ? BlockedCutEvidence(catalog!, rows.Where(r => BlockingOnK.ContainsKey(r.Modification)).Select(r => (r.Accession, r.Position, r.Modification, r.Datasets.Split(','))))
    : null;
// --peptidoform-1pct require: each site's peptidoforms at 1%, over its own datasets.
var support = onePercent == "require" ? PeptidoformSupport(catalog!, rows.Select(r => (r.Accession, r.Position, r.Modification, r.Datasets.Split(',')))) : null;
var prov = new JsonObject
{
    ["built_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'"),
    ["script"] = "PXReprise tools/ptm-db/BuildPtmDb.cs (C# port of aging results/ptm_db_2026-09-27/build_ptm_db.py)",
    ["tag"] = tag,
    ["catalog"] = meta,
    ["from_sites"] = fromSites,
    ["selection"] = new JsonObject
    {
        ["q_max"] = 0.01, ["ambiguity_level"] = "1", ["target_only"] = true, ["min_psms_summed"] = minPsms,
        ["modifications"] = new JsonArray(Bio.Keys.Order(StringComparer.Ordinal).Select(k => (JsonNode)k).ToArray()),
        ["only_on_histones"] = new JsonObject
        {
            ["modifications"] = new JsonArray(OnlyOnHistones.Order(StringComparer.Ordinal).Select(k => (JsonNode)k).ToArray()),
            ["histone"] = "a UniProt entry whose similarity comment starts with one of: " + string.Join("; ", HistoneFamilies),
        },
        ["only_before_a_collagen_glycine"] = new JsonObject
        {
            ["modifications"] = new JsonArray(OnlyBeforeCollagenGlycine.Order(StringComparer.Ordinal).Select(k => (JsonNode)k).ToArray()),
            ["rule"] = "the next residue is a glycine that is one of three in G-x-x-G-x-x-G, in the entry's sequence",
        },
        ["excluded_if_uniprot_modified_residue_same_class"] = true,
        ["uniprot_overlap_ignored_for"] = new JsonArray(NotLoadedByMzLib.Order(StringComparer.Ordinal).Select(k => (JsonNode)k).ToArray()),
        ["enriched_for_excluded"] = exclProv,
        ["blocked_cut_evidence"] = BlockedCutProvenance(blockedCut, minPsms),
        ["peptidoform_1pct"] = SupportProvenance(onePercent),
    },
    ["uniprot_sites"] = uniprotSites == "all" ? "all: every UniProt modified residue kept" : new JsonObject
    {
        ["mode"] = "regular",
        ["rule"] = "a UniProt modified residue is kept only where a deposit not enriched for its class identifies the site (ptm_sites target, best q <= 0.01; same accession and position; mzLib name or Unimod id) (D61, D62)",
        ["enriched_for"] = "the enriched_for_excluded rows, by class",
        ["leave_out"] = new JsonArray(leaveOut.Order(StringComparer.Ordinal).Select(a => (JsonNode)a).ToArray()),
    },
    ["note"] = "The sites come from searches of the corpus these databases then search; the PSM floor limits that feedback.",
    ["dotnet"] = Environment.Version.ToString(),
    ["organisms"] = new JsonObject(),
};
foreach (var (org, src) in xmls.OrderBy(kv => kv.Key, StringComparer.Ordinal))
{
    var t0 = Stopwatch.StartNew();
    var (ann, seq, uni, histones) = LoadUniprot(src);
    Dictionary<(string, int), (int Pos, bool Keep)>? uniKeep = null;
    JsonObject? uniProv = null;
    if (uniprotSites == "regular")
    {
        var verdicts = fromSites is null ? UniprotVerdicts(catalog!, uni, enrichedFor, leaveOut) : VerdictsFromSites(fromSites, org, uni);
        uniKeep = verdicts.ToDictionary(v => (v.Site.Acc, v.Site.Index), v => (v.Site.Pos, v.Datasets.Length > 0));
        // Only the UniProt sites the written XML keeps count as "already in UniProt" for the GPTMD sites below.
        ann = new();
        foreach (var (s, ds) in verdicts.Where(v => v.Datasets.Length > 0 && v.Site.Pos > 0))
            (ann.TryGetValue((s.Acc, s.Pos), out var set) ? set : ann[(s.Acc, s.Pos)] = new()).Add(s.Class);
        string utsv = Path.Combine(sitesOut, $"uniprot_sites_{org}.tsv");
        var ub = new StringBuilder("accession\tfeature_index\tposition\tresidue\tdescription\tclass\tkept\tdatasets\r\n");
        foreach (var (s, ds) in verdicts)
            ub.Append($"{s.Acc}\t{s.Index}\t{s.Pos}\t{s.Res}\t{s.Desc}\t{s.Class}\t{(ds.Length > 0 ? "yes" : "no")}\t{ds}\r\n");
        File.WriteAllText(utsv, ub.ToString());
        uniProv = new JsonObject
        {
            ["features"] = verdicts.Count, ["kept"] = verdicts.Count(v => v.Datasets.Length > 0),
            ["by_class_kept_of"] = new JsonObject(verdicts.GroupBy(v => v.Site.Class).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)$"{g.Count(v => v.Datasets.Length > 0)}/{g.Count()}"))),
            ["tsv"] = utsv, ["tsv_sha256"] = Sha(utsv),
        };
        Console.WriteLine($"{org}: UniProt modified residues kept {uniProv["kept"]} of {verdicts.Count}");
    }
    var drop = new SortedDictionary<string, int>(StringComparer.Ordinal);
    var kept = new List<Site>();
    // D91: the previous proteome's entries, and the current entries by gene, to move a site whose accession left.
    Dictionary<string, GeneEntry>? old = null;
    var byGene = new Dictionary<string, List<string>>(StringComparer.Ordinal);
    var moved = new List<(Site From, Site To)>();
    if (previous.TryGetValue(org, out var prevXml))
    {
        old = GeneEntries(prevXml);
        foreach (var g in GeneEntries(src).Values)
            foreach (var key in g.GeneIds.Select(i => "ens:" + i).Append(g.Gene is null ? null : "name:" + g.Gene).OfType<string>())
                (byGene.TryGetValue(key, out var l) ? l : byGene[key] = new()).Add(g.Acc);
    }
    var keptAt = new Dictionary<(string, int, string), int>();
    var cutDropped = new List<(Site Site, CutEvidence Evidence)>();
    var unsupported = new List<(Site Site, Support Support)>();
    foreach (var found in rows.Where(r => r.Organism == org))
    {
        var s = found;
        // --from-sites may read an earlier build's list, made before a class left Bio.
        if (!Bio.TryGetValue(s.Modification, out var bio)) { drop["class_not_selected"] = drop.GetValueOrDefault("class_not_selected") + 1; continue; }
        var (cls, res) = bio;
        string? why = null;
        if (old is not null && !seq.ContainsKey(s.Accession))
        {
            var (to, miss) = Relocate(s, old, byGene, seq);
            if (to is null) why = miss; else { moved.Add((s, to)); s = to; }
        }
        if (!seq.TryGetValue(s.Accession, out string? sq)) why ??= "not_in_canonical_xml";
        else if (s.Position < 1 || s.Position > sq.Length) why = "position_out_of_range";
        else if (res is null ? s.Position > 2 : sq[s.Position - 1] != res) why = res is null ? "nterm_acetyl_not_at_1_or_2" : "residue_mismatch";
        else if (OnlyOnHistones.Contains(s.Modification) && !histones.Contains(s.Accession)) why = "not_on_a_histone";
        else if (OnlyBeforeCollagenGlycine.Contains(s.Modification) && !BeforeCollagenGlycine(sq, s.Position)) why = "not_before_a_collagen_glycine";
        else if (!NotLoadedByMzLib.Contains(cls) && ann.TryGetValue((s.Accession, s.Position), out var have) && have.Contains(cls)) why = "already_in_uniprot";
        // Last, so that every other reason keeps its count: judged on the accession the evidence names (found, not a moved s).
        else if (cutEvidence is not null && cutEvidence.TryGetValue((found.Accession, found.Position, found.Modification), out var ce)
                 && ce.Cut > 0 && ce.Inside < minPsms)
        {
            why = BlockedCutReason;
            cutDropped.Add((found, ce));
        }
        else if (support is not null && support[(found.Accession, found.Position, found.Modification)] is { AtOnePercent: 0 } none)
        {
            why = NoSupportReason;
            unsupported.Add((found, none));
        }
        if (why is not null) { drop[why] = drop.GetValueOrDefault(why) + 1; continue; }
        var k = s with { Residue = sq![s.Position - 1] };
        // A moved site can land where the same site was also found on the current entry: one site, its evidence summed.
        if (keptAt.TryGetValue((k.Accession, k.Position, k.Modification), out int i))
        {
            var ds = kept[i].Datasets.Split(',').Union(k.Datasets.Split(',')).Order(StringComparer.Ordinal).ToArray();
            kept[i] = kept[i] with { NDatasets = ds.Length, NPsms = kept[i].NPsms + k.NPsms, Datasets = string.Join(",", ds) };
            continue;
        }
        keptAt[(k.Accession, k.Position, k.Modification)] = kept.Count;
        kept.Add(k);
    }
    var keep = kept.GroupBy(k => k.Accession, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
    string? movedTsv = null;
    if (old is not null)
    {
        movedTsv = Path.Combine(sitesOut, $"sites_moved_{org}.tsv");
        var mb = new StringBuilder("from_accession\tfrom_position\tto_accession\tto_position\tmodification\tn_psms\tdatasets\r\n");
        foreach (var (f, t) in moved)
            mb.Append($"{f.Accession}\t{f.Position}\t{t.Accession}\t{t.Position}\t{f.Modification}\t{f.NPsms}\t{f.Datasets}\r\n");
        File.WriteAllText(movedTsv, mb.ToString());
        Console.WriteLine($"{org}: {moved.Count} sites moved to their gene's current entry ({movedTsv})");
    }
    // A database that matches almost none of the sites is a reading failure, not a selection (agingPTM-v3's first build
    // read 0 entries from an https-namespace file and wrote 0 sites without complaint).
    int offered = rows.Count(r => r.Organism == org), absent = drop.GetValueOrDefault("not_in_canonical_xml");
    if (seq.Count == 0 || (offered > 0 && absent * 2 > offered))
    {
        Console.Error.WriteLine($"{org}: STOP. {src} gave {seq.Count} entries, and {absent} of {offered} sites' accessions are not in it.");
        return 1;
    }
    string dst = Path.Combine(outDir, Path.GetFileName(src).Replace(".xml", $"_{tag}.xml"));
    int written = Annotate(src, dst, keep, uniKeep);
    string tsv = Path.Combine(sitesOut, $"sites_{org}.tsv");
    var sb = new StringBuilder("accession\tposition\tresidue\tmodification\tsite_type\tn_datasets\tn_psms\tdatasets\r\n");
    foreach (var s in kept.OrderBy(s => s.Accession, StringComparer.Ordinal).ThenBy(s => s.Position).ThenBy(s => s.Modification, StringComparer.Ordinal))
        sb.Append($"{s.Accession}\t{s.Position}\t{s.Residue}\t{s.Modification}\t{s.SiteType}\t{s.NDatasets}\t{s.NPsms}\t{s.Datasets}\r\n");
    File.WriteAllText(tsv, sb.ToString());
    var perMod = kept.GroupBy(s => s.Modification).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal);
    JsonObject? cutProv = null;
    if (cutEvidence is not null)
    {
        string cutTsv = Path.Combine(sitesOut, $"blocked_cut_sites_{org}.tsv");
        WriteBlockedCut(cutTsv, cutDropped);
        cutProv = new JsonObject
        {
            ["dropped"] = cutDropped.Count,
            ["by_modification"] = new JsonObject(cutDropped.GroupBy(d => d.Site.Modification).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count()))),
            ["only_at_the_cut"] = cutDropped.Count(d => d.Evidence.Inside == 0),
            ["tsv"] = cutTsv, ["tsv_sha256"] = Sha(cutTsv),
        };
        Console.WriteLine($"{org}: {cutDropped.Count} sites dropped whose evidence is a peptide cut at the blocked lysine ({cutTsv})");
    }
    prov["organisms"]![org] = new JsonObject
    {
        ["blocked_cut_evidence"] = cutProv,
        ["no_1pct_peptidoform"] = support is null ? null : WriteUnsupported(Path.Combine(sitesOut, $"no_1pct_peptidoform_sites_{org}.tsv"), org, unsupported),
        ["source_xml"] = src, ["source_sha256"] = Sha(src), ["output_xml"] = dst, ["output_sha256"] = Sha(dst),
        ["sites_written"] = written, ["proteins_touched"] = kept.Select(s => s.Accession).Distinct().Count(), ["histones"] = histones.Count,
        ["sites_by_modification"] = new JsonObject(perMod.Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count()))),
        ["dropped"] = new JsonObject(drop.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
        ["sites_tsv"] = tsv, ["uniprot_sites"] = uniProv, ["wall_s"] = Math.Round(t0.Elapsed.TotalSeconds, 1),
        ["moved_to_current_entry"] = old is null ? null : new JsonObject
        {
            ["previous_proteome"] = prevXml, ["previous_sha256"] = Sha(prevXml!), ["moved"] = moved.Count, ["tsv"] = movedTsv,
            ["rule"] = "a site on an accession the proteome no longer has moves to the one current entry of its gene (Ensembl gene ID, else primary gene name) where the previous sequence around it (7 residues each side) occurs exactly once (D91)",
        },
    };
    Console.WriteLine($"{org}: {written} sites written to {dst}; dropped {JsonSerializer.Serialize(drop)}");
}
prov["wall_s"] = Math.Round(all.Elapsed.TotalSeconds, 1);
string provFile = Path.Combine(outDir, $"provenance_{tag}.json");
File.WriteAllText(provFile, prov.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"provenance: {provFile}");
return 0;

// ---------------------------------------------------------------------------------------------------------------

static (JsonObject Meta, List<Site> Rows) Select(string catalog, int minPsms, HashSet<string> excluded)
{
    using var con = new DuckDBConnection($"Data Source={catalog};ACCESS_MODE=READ_ONLY");
    con.Open();
    var meta = new JsonObject();
    using (var c = con.CreateCommand())
    {
        c.CommandText = "select catalog_id, builder_version, built_utc from catalog_meta";
        using var r = c.ExecuteReader();
        r.Read();
        meta["id"] = r.GetValue(0)?.ToString(); meta["datarepo"] = r.GetValue(1)?.ToString(); meta["built_utc"] = r.GetValue(2)?.ToString();
        meta["path"] = catalog;
    }
    string names = string.Join(",", Bio.Keys.Select(n => "'" + n.Replace("'", "''") + "'"));
    var rows = new List<Site>();
    using (var c = con.CreateCommand())
    {
        c.CommandText = $@"
          WITH org AS (SELECT dataset_id, organism_name FROM (
              SELECT dataset_id, organism_name, count(*) n FROM proteins WHERE organism IS NOT NULL GROUP BY 1,2)
            QUALIFY row_number() OVER (PARTITION BY dataset_id ORDER BY n DESC)=1)
          SELECT o.organism_name, s.protein_accession, s.position, s.modification_name, any_value(s.site_type),
                 count(DISTINCT s.dataset_id)::BIGINT, sum(s.n_psms)::BIGINT, string_agg(DISTINCT s.dataset_id, ',' ORDER BY s.dataset_id)
          FROM ptm_sites s JOIN org o USING (dataset_id)
          WHERE s.target_decoy='target' AND s.best_q_value<=0.01 AND s.best_ambiguity_level='1'
            AND s.modification_name IN ({names}){NotExcluded(excluded)}
          GROUP BY 1,2,3,4 HAVING sum(s.n_psms) >= {minPsms}";
        using var r = c.ExecuteReader();
        while (r.Read())
            if (Orgs.TryGetValue(r.GetString(0), out string? o))
                rows.Add(new Site(o, r.GetString(1), Convert.ToInt32(r.GetValue(2)), r.GetString(3), r.GetValue(4)?.ToString() ?? "",
                    Convert.ToInt32(r.GetValue(5)), Convert.ToInt64(r.GetValue(6)), r.GetString(7)));
    }
    return (meta, rows);
}

/// <summary>
/// --blocked-cut-evidence drop: for each site of a BlockingOnK modification, the PSMs of the target peptidoforms of its own
/// datasets that carry it, split into those whose modified lysine is the peptide's last residue while the protein goes on
/// after it (Cut) and the rest (Inside). A peptidoform carries a site when the site's accession is among its accessions,
/// the modification's Unimod id sits on a K, and the residues around that K (up to 7 each side, within the peptide) equal
/// the site's 15-residue sequence_window, whose '_' marks a protein end. PSMs are the peptidoforms' n_psms.
/// </summary>
static Dictionary<(string Acc, int Pos, string Mod), CutEvidence> BlockedCutEvidence(string catalog,
    IEnumerable<(string Acc, int Pos, string Mod, string[] Datasets)> sites)
{
    var datasetsOf = new Dictionary<(string Acc, int Pos, string Mod), HashSet<string>>();
    foreach (var (acc, pos, mod, ds) in sites)
    {
        if (!datasetsOf.TryGetValue((acc, pos, mod), out var set)) datasetsOf[(acc, pos, mod)] = set = new HashSet<string>(StringComparer.Ordinal);
        set.UnionWith(ds.Where(d => d.Length > 0));
    }
    var allDatasets = datasetsOf.Values.SelectMany(s => s).ToHashSet(StringComparer.Ordinal);
    var positions = datasetsOf.Keys.GroupBy(k => (k.Acc, k.Mod)).ToDictionary(g => g.Key, g => g.Select(k => k.Pos).ToList());
    var modOfId = BlockingOnK.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);

    using var con = new DuckDBConnection($"Data Source={catalog};ACCESS_MODE=READ_ONLY");
    con.Open();
    var window = new Dictionary<(string Acc, int Pos, string Mod), string>();
    using (var c = con.CreateCommand())
    {
        string names = string.Join(",", BlockingOnK.Keys.Select(n => "'" + n.Replace("'", "''") + "'"));
        c.CommandText = "SELECT protein_accession, position, modification_name, any_value(sequence_window) FROM ptm_sites " +
                        $"WHERE target_decoy='target' AND residue='K' AND modification_name IN ({names}) GROUP BY 1,2,3";
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            var key = (r.GetString(0), Convert.ToInt32(r.GetValue(1)), r.GetString(2));
            if (datasetsOf.ContainsKey(key) && r.GetValue(3) is string w) window[key] = w;
        }
    }
    var cut = new Dictionary<(string, int, string, string), long>();
    var inside = new Dictionary<(string, int, string, string), long>();
    using (var c = con.CreateCommand())
    {
        c.CommandText = "SELECT dataset_id, peptidoform, base_sequence, n_psms, protein_accessions FROM peptidoforms " +
                        $"WHERE target_decoy='target' AND regexp_matches(peptidoform, 'K\\[UNIMOD:({string.Join("|", BlockingOnK.Values)})\\]')";
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            string ds = r.GetString(0);
            if (!allDatasets.Contains(ds)) continue;
            string bare = r.GetString(2);
            long n = Convert.ToInt64(r.GetValue(3));
            var accs = r.GetValue(4) is IEnumerable<object> list ? list.Select(o => o?.ToString() ?? "").ToArray() : Array.Empty<string>();
            foreach (var (index, id) in ModifiedResidues(r.GetString(1)))
            {
                if (!modOfId.TryGetValue(id, out string? mod) || index >= bare.Length || bare[index] != 'K') continue;
                string left = bare.Substring(Math.Max(0, index - 7), Math.Min(7, index));
                string right = bare.Substring(index + 1, Math.Min(7, bare.Length - index - 1));
                foreach (string acc in accs)
                {
                    if (!positions.TryGetValue((acc, mod), out var ps)) continue;
                    foreach (int pos in ps)
                    {
                        var key = (acc, pos, mod);
                        if (!datasetsOf[key].Contains(ds) || !window.TryGetValue(key, out string? w) || w.Length != 15 || w[7] != 'K') continue;
                        if (w.Substring(7 - left.Length, left.Length) != left || w.Substring(8, right.Length) != right) continue;
                        bool atCut = index == bare.Length - 1 && w[8] != '_';
                        var into = atCut ? cut : inside;
                        into[(acc, pos, mod, ds)] = into.GetValueOrDefault((acc, pos, mod, ds)) + n;
                    }
                }
            }
        }
    }
    var result = new Dictionary<(string Acc, int Pos, string Mod), CutEvidence>();
    foreach (var (key, dss) in datasetsOf)
    {
        long c = 0, i = 0;
        var cutOnly = new List<string>();
        foreach (string ds in dss.Order(StringComparer.Ordinal))
        {
            long dc = cut.GetValueOrDefault((key.Acc, key.Pos, key.Mod, ds)), di = inside.GetValueOrDefault((key.Acc, key.Pos, key.Mod, ds));
            c += dc; i += di;
            if (dc > 0 && di == 0) cutOnly.Add(ds);
        }
        result[key] = new CutEvidence(c, i, string.Join(",", cutOnly));
    }
    return result;
}

/// <summary>The residues a ProForma peptidoform modifies, as (0-based index in the bare sequence, Unimod number). A terminal
/// tag ("[..]-" or "-[..]") is skipped; a tag after a residue belongs to that residue.</summary>
static IEnumerable<(int Index, string Id)> ModifiedResidues(string proforma)
{
    int residue = -1;
    for (int i = 0; i < proforma.Length; i++)
    {
        char ch = proforma[i];
        if (ch == '[')
        {
            int close = proforma.IndexOf(']', i);
            if (close < 0) yield break;
            string tag = proforma.Substring(i + 1, close - i - 1);
            bool terminal = (close + 1 < proforma.Length && proforma[close + 1] == '-') || (i > 0 && proforma[i - 1] == '-');
            if (!terminal && residue >= 0 && tag.StartsWith("UNIMOD:", StringComparison.OrdinalIgnoreCase)) yield return (residue, tag[7..]);
            i = close;
        }
        else if (char.IsAsciiLetterUpper(ch)) residue++;
    }
}

/// <summary>
/// --peptidoform-1pct require: how many target peptidoforms of each site's own datasets carry it, at 1% (peptidoforms_1pct) and at
/// any q. A peptidoform carries a site as in <see cref="BlockedCutEvidence"/>; for the protein N-terminus, the tag is the
/// peptide's N-terminal one, and the site is found from the window's leading padding, which ends at the protein's first residue:
/// the catalog centres most such windows on that residue whatever the site's position, and some (P01834) on the site.
/// </summary>
static Dictionary<(string Acc, int Pos, string Mod), Support> PeptidoformSupport(string catalog, IEnumerable<(string Acc, int Pos, string Mod, string[] Datasets)> sites)
{
    var datasetsOf = new Dictionary<(string Acc, int Pos, string Mod), HashSet<string>>();
    foreach (var (acc, pos, mod, ds) in sites.Where(x => Bio.ContainsKey(x.Mod)))
        (datasetsOf.TryGetValue((acc, pos, mod), out var set) ? set : datasetsOf[(acc, pos, mod)] = new(StringComparer.Ordinal)).UnionWith(ds);
    var sitesOf = datasetsOf.Keys.GroupBy(k => (k.Acc, UnimodOfClass[Bio[k.Mod].Class])).ToDictionary(g => g.Key, g => g.ToArray());
    string proteins = string.Join(",", datasetsOf.Keys.Select(k => k.Acc).Distinct().Select(a => "'" + a.Replace("'", "''") + "'"));
    DuckDBConnection Open() { var c = new DuckDBConnection($"Data Source={catalog};ACCESS_MODE=READ_ONLY"); c.Open(); return c; }

    var window = new Dictionary<(string Acc, int Pos, string Mod), string>();
    using (var con = Open())
    using (var c = con.CreateCommand())
    {
        c.CommandText = $"SELECT protein_accession, position, modification_name, any_value(sequence_window) FROM ptm_sites WHERE target_decoy='target' AND protein_accession IN ({proteins}) GROUP BY 1,2,3";
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            var key = (r.GetString(0), Convert.ToInt32(r.GetValue(1)), r.GetString(2));
            if (datasetsOf.ContainsKey(key) && r.GetValue(3) is string { Length: 15 } w) window[key] = w;
        }
    }
    Dictionary<(string Acc, int Pos, string Mod), int> Carrying(string table)
    {
        var n = new Dictionary<(string Acc, int Pos, string Mod), int>();
        using var con = Open();
        using var c = con.CreateCommand();
        c.CommandText = $"WITH p AS (SELECT dataset_id, peptidoform, base_sequence, unnest(protein_accessions) AS acc FROM {table} WHERE target_decoy='target' " +
                        $"AND regexp_matches(peptidoform, 'UNIMOD:({string.Join("|", UnimodOfClass.Values.Distinct())})\\]')) SELECT * FROM p WHERE acc IN ({proteins})";
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            string ds = r.GetString(0), proforma = r.GetString(1), bare = r.GetString(2), acc = r.GetString(3);
            var tags = ModifiedResidues(proforma).Select(m => (m.Index, m.Id, Terminal: false));
            if (NTerminalUnimod(proforma) is { } first) tags = tags.Append((0, first, true));
            foreach (var (index, id, terminal) in tags)
            {
                if (index >= bare.Length || !sitesOf.TryGetValue((acc, id), out var candidates)) continue;
                foreach (var site in candidates)
                {
                    if (terminal != (Bio[site.Mod].Residue is null) || !datasetsOf[site].Contains(ds) || !window.TryGetValue(site, out string? w)) continue;
                    int at = terminal ? w.Length - w.TrimStart('_').Length + site.Pos - 1 : 7;
                    if (at is < 7 or > 8) continue;
                    int left = Math.Min(at, index), right = Math.Min(15 - at, bare.Length - index);
                    if (string.CompareOrdinal(w, at - left, bare, index - left, left) != 0 || string.CompareOrdinal(w, at, bare, index, right) != 0) continue;
                    if (BlockingOnK.ContainsKey(site.Mod) && index == bare.Length - 1 && w[8] != '_') continue;   // cut at the blocked lysine
                    n[site] = n.GetValueOrDefault(site) + 1;
                }
            }
        }
        return n;
    }
    var both = Task.WhenAll(Task.Run(() => Carrying("peptidoforms_1pct")), Task.Run(() => Carrying("peptidoforms"))).GetAwaiter().GetResult();
    return datasetsOf.Keys.ToDictionary(k => k, k => new Support(both[0].GetValueOrDefault(k), both[1].GetValueOrDefault(k)));
}

/// <summary>The Unimod number of a ProForma peptidoform's N-terminal tag ("[UNIMOD:1]-..."), or null.</summary>
static string? NTerminalUnimod(string proforma)
{
    int close = proforma.StartsWith("[UNIMOD:", StringComparison.OrdinalIgnoreCase) ? proforma.IndexOf(']') : -1;
    return close > 0 && close + 1 < proforma.Length && proforma[close + 1] == '-' ? proforma[8..close] : null;
}

static JsonObject SupportProvenance(string mode) => new()
{
    ["mode"] = mode,
    ["rule"] = mode == "require"
        ? "a site is dropped when no target peptidoform at 1% (catalog peptidoforms_1pct) of its own datasets carries it; a peptidoform cut at a blocked lysine does not count; checked after every other rule (decision 0147)"
        : "the site's own q only (agingPTM-v11 and earlier)",
};

static JsonObject WriteUnsupported(string path, string? org, List<(Site Site, Support Support)> rows)
{
    var b = new StringBuilder("organism\taccession\tposition\tmodification\tn_psms\tpeptidoforms_at_any_q\tdatasets\r\n");
    foreach (var (s, e) in rows.OrderBy(r => r.Site.Organism, StringComparer.Ordinal).ThenBy(r => r.Site.Accession, StringComparer.Ordinal)
                 .ThenBy(r => r.Site.Position).ThenBy(r => r.Site.Modification, StringComparer.Ordinal))
        b.Append($"{s.Organism}\t{s.Accession}\t{s.Position}\t{s.Modification}\t{s.NPsms}\t{e.AtAnyQ}\t{s.Datasets}\r\n");
    File.WriteAllText(path, b.ToString());
    Console.WriteLine($"{(org is null ? "isoforms" : org)}: {rows.Count} sites dropped that no peptidoform at 1% carries, {rows.Count(r => r.Support.AtAnyQ == 0)} of them carried by none at any q ({path})");
    return new JsonObject
    {
        ["dropped"] = rows.Count, ["carried_by_none_at_any_q"] = rows.Count(r => r.Support.AtAnyQ == 0),
        ["by_modification"] = new JsonObject(rows.GroupBy(r => r.Site.Modification).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count()))),
        ["tsv"] = path, ["tsv_sha256"] = Sha(path),
    };
}

static JsonObject BlockedCutProvenance(string mode, int minPsms) => new()
{
    ["mode"] = mode,
    ["rule"] = mode == "drop"
        ? $"a site of {string.Join(", ", BlockingOnK.Keys)} is dropped when a target peptidoform of its own datasets that ends on the modified lysine, the protein going on after it, carries it and fewer than {minPsms} PSMs of the others do: trypsin cannot cut at a blocked lysine (the maintainer, 2026-12-21; aging 490); checked after every other rule"
        : "every peptide counts (agingPTM-v10 and earlier)",
    ["modifications_unimod"] = new JsonObject(BlockingOnK.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)("UNIMOD:" + kv.Value)))),
    ["matched_by"] = "catalog peptidoforms (target, any q): same dataset, the site's accession among theirs, the Unimod id on a K, the residues around it equal to ptm_sites.sequence_window",
};

static void WriteBlockedCut(string path, List<(Site Site, CutEvidence Evidence)> rows)
{
    var b = new StringBuilder("accession\tposition\tmodification\tn_psms\tpsms_at_the_cut\tpsms_inside\tdatasets_only_at_the_cut\tdatasets\r\n");
    foreach (var (s, e) in rows.OrderBy(r => r.Site.Organism, StringComparer.Ordinal).ThenBy(r => r.Site.Accession, StringComparer.Ordinal)
                 .ThenBy(r => r.Site.Position).ThenBy(r => r.Site.Modification, StringComparer.Ordinal))
        b.Append($"{s.Accession}\t{s.Position}\t{s.Modification}\t{s.NPsms}\t{e.Cut}\t{e.Inside}\t{e.CutOnlyDatasets}\t{s.Datasets}\r\n");
    File.WriteAllText(path, b.ToString());
}

// ---------------------------------------------------------------------------------------------- --mode isoforms

static int RunIsoforms(string? catalog, string? fromSites, string outDir, string sitesOut, string tag, int minPsms, Dictionary<string, string> xmls,
    Dictionary<string, string> proteomes, HashSet<string>? only, HashSet<string> excluded, JsonNode? exclProv, bool dropBlockedCut, bool requireOnePercent)
{
    var all = Stopwatch.StartNew();
    JsonObject? meta = null;
    // Ensembl-only entry -> its gene's Swiss-Prot canonical; the resolution of each goes into the provenance.
    var canon = new Dictionary<string, string>(StringComparer.Ordinal);
    var ensemblProv = new JsonObject();
    foreach (var (org, src) in xmls.OrderBy(kv => kv.Key, StringComparer.Ordinal))
    {
        var ens = EnsemblEntries(src);
        if (ens.Count == 0) continue;
        if (!proteomes.TryGetValue(org, out string? prot))
            throw new ArgumentException($"{src} has {ens.Count} Ensembl-only entr{(ens.Count == 1 ? "y" : "ies")} ({string.Join(", ", ens.Select(e => e.Acc))}): give --proteome {org}=<UniProt proteome XML> to find their canonicals");
        var genes = SwissProtGenes(prot);
        foreach (var e in ens)
        {
            var byId = e.GeneId is null ? new List<string>() : genes.Where(g => g.GeneIds.Contains(e.GeneId)).Select(g => g.Acc).Distinct().ToList();
            var byName = e.Gene is null ? new List<string>() : genes.Where(g => g.Gene == e.Gene).Select(g => g.Acc).Distinct().ToList();
            var (hit, by) = byId.Count == 1 ? (byId[0], "ensembl_gene_id") : byName.Count == 1 && byId.Count == 0 ? (byName[0], "gene_name") : ((string?)null, "unresolved");
            if (hit is not null) canon[e.Acc] = hit;
            ensemblProv[e.Acc] = new JsonObject
            {
                ["organism"] = org, ["gene"] = e.Gene, ["gene_id"] = e.GeneId, ["canonical"] = hit, ["by"] = by,
                ["matches_by_gene_id"] = new JsonArray(byId.Select(a => (JsonNode?)a).ToArray()),
                ["matches_by_gene_name"] = new JsonArray(byName.Select(a => (JsonNode?)a).ToArray()),
                ["proteome"] = prot,
            };
            Console.WriteLine($"{org} {e.Acc} ({e.Gene}, {e.GeneId}): canonical {hit ?? "NONE"} by {by}");
        }
    }
    // (organism, accession, position, residue, modification) -> (PSMs, datasets, strict)
    var selected = new SortedDictionary<(string Org, string Acc, int Pos, string Res, string Mod), (long Psms, SortedSet<string> Datasets, bool Strict)>(
        Comparer<(string, string, int, string, string)>.Create((a, b) =>
        {
            int c = string.CompareOrdinal(a.Item1, b.Item1); if (c != 0) return c;
            c = string.CompareOrdinal(a.Item2, b.Item2); if (c != 0) return c;
            c = a.Item3.CompareTo(b.Item3); if (c != 0) return c;
            c = string.CompareOrdinal(a.Item4, b.Item4); if (c != 0) return c;
            return string.CompareOrdinal(a.Item5, b.Item5);
        }));
    if (catalog is not null)
    {
        var verdicts = IsoformVerdicts(catalog, canon, out meta).Where(v => !excluded.Contains(v.Dataset + "|" + v.Mod)).ToList();
        var tsv = new StringBuilder("organism\tdataset_id\taccession\tcanonical\tposition\tresidue\tmodification\tn_psms\tn_groups\tgroup_has_canonical\tisoform_only_group\tcanonical_in_dataset\tverdict\r\n");
        foreach (var v in verdicts)
            tsv.Append($"{v.Org}\t{v.Dataset}\t{v.Acc}\t{v.Canonical}\t{v.Pos}\t{v.Res}\t{v.Mod}\t{v.Psms}\t{v.Groups}\t{Py(v.HasCanonical)}\t{Py(v.IsoformOnly)}\t{Py(v.CanonicalInDataset)}\t{v.Verdict}\r\n");
        File.WriteAllText(Path.Combine(sitesOut, "isoform_site_verdicts.tsv"), tsv.ToString());
        foreach (var g in verdicts.GroupBy(v => (v.Org, v.Verdict)).OrderBy(g => g.Key.Org, StringComparer.Ordinal).ThenBy(g => g.Key.Verdict, StringComparer.Ordinal))
            Console.WriteLine($"  {g.Key.Org} {g.Key.Verdict}: {g.Count()}");
        var loose = Rollup(verdicts, "isoform_by_parsimony", "isoform_group_but_canonical_also_identified");
        var strict = Rollup(verdicts, "isoform_by_parsimony");
        foreach (var (k, (psms, ds)) in loose.Where(kv => kv.Value.Psms >= minPsms))
            selected[k] = (psms, ds, strict.TryGetValue(k, out var s) && s.Psms >= minPsms);
        var sel = new StringBuilder("organism\taccession\tposition\tresidue\tmodification\tn_psms\tdatasets\tstrict\r\n");
        foreach (var (k, v) in selected)
            sel.Append($"{k.Org}\t{k.Acc}\t{k.Pos}\t{k.Res}\t{k.Mod}\t{v.Psms}\t{string.Join(",", v.Datasets)}\t{Py(v.Strict)}\r\n");
        File.WriteAllText(Path.Combine(sitesOut, "isoform_sites_selected.tsv"), sel.ToString());
        Console.WriteLine($"sites >= {minPsms} PSMs: rule only (loose) {selected.Count}; with the canonical-absent guard (strict) {selected.Count(kv => kv.Value.Strict)}");
    }
    else
        foreach (var p in File.ReadLines(Path.Combine(fromSites!, "isoform_sites_selected.tsv")).Skip(1).Where(l => l.Length > 0).Select(l => l.Split('\t')))
            selected[(p[0], p[1], int.Parse(p[2]), p[3], p[4])] = (long.Parse(p[5]), new SortedSet<string>(p[6].Split(','), StringComparer.Ordinal), p[7] == "True");
    if (only is not null)
    {
        foreach (var k in selected.Keys.Where(k => !only.Contains(k.Acc)).ToList()) selected.Remove(k);
        Console.WriteLine($"--accessions: {selected.Count} selected site(s) on the {only.Count} accession(s) named");
    }
    // --blocked-cut-evidence drop: as in the proteome mode, judged per isoform site over its own datasets.
    var cutEvidence = dropBlockedCut
        ? BlockedCutEvidence(catalog!, selected.Where(kv => BlockingOnK.ContainsKey(kv.Key.Mod)).Select(kv => (kv.Key.Acc, kv.Key.Pos, kv.Key.Mod, kv.Value.Datasets.ToArray())))
        : null;
    var cutDropped = new List<(Site Site, CutEvidence Evidence)>();
    var support = requireOnePercent ? PeptidoformSupport(catalog!, selected.Select(kv => (kv.Key.Acc, kv.Key.Pos, kv.Key.Mod, kv.Value.Datasets.ToArray()))) : null;
    var unsupported = new List<(Site Site, Support Support)>();

    var prov = new JsonObject
    {
        ["built_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'+00:00'"),
        ["script"] = "PXReprise tools/ptm-db/BuildPtmDb.cs --mode isoforms (C# port of aging results/ptm_db_2026-09-27/isoform_sites.py)",
        ["tag"] = tag, ["catalog"] = meta, ["from_sites"] = fromSites, ["enriched_for_excluded"] = exclProv?.DeepClone(),
        ["rule"] = "site on an isoform accession, reported in a 1%-FDR target protein group that lists the isoform and not its canonical " +
                   $"(MetaMorpheus parsimony); >= {minPsms} PSMs summed over those datasets; " +
                   $"{string.Join(", ", OnlyOnHistones.Order(StringComparer.Ordinal))} only where the canonical's --proteome entry is a histone; " +
                   $"{string.Join(", ", OnlyBeforeCollagenGlycine.Order(StringComparer.Ordinal))} only directly before a glycine that is one of three in G-x-x-G-x-x-G",
        ["dotnet"] = Environment.Version.ToString(),
        ["ensembl_only_canonicals"] = ensemblProv,
        ["only_accessions"] = only is null ? null : new JsonArray(only.Order(StringComparer.Ordinal).Select(a => (JsonNode?)a).ToArray()),
        ["blocked_cut_evidence"] = BlockedCutProvenance(dropBlockedCut ? "drop" : "count", minPsms),
        ["peptidoform_1pct"] = SupportProvenance(requireOnePercent ? "require" : "ignore"),
        ["organisms"] = new JsonObject(),
    };
    foreach (var (org, src) in xmls.OrderBy(kv => kv.Key, StringComparer.Ordinal))
    {
        var (_, seq, _, _) = LoadUniprot(src);
        var keep = new Dictionary<string, List<Site>>(StringComparer.Ordinal);
        var elsewhere = new SortedSet<string>(StringComparer.Ordinal);
        var leftOut = new SortedDictionary<string, int>(StringComparer.Ordinal);
        HashSet<string>? histones = null;   // the canonical proteome's, read only if a site needs them
        foreach (var (k, v) in selected.Where(kv => kv.Key.Org == org))
        {
            // The searches also carry other isoform databases (tier3_compartment since v1), so a site's accession may belong
            // to another XML: that one's build writes it. A residue that disagrees with this XML's own sequence is fatal.
            if (!seq.TryGetValue(k.Acc, out string? sq)) { elsewhere.Add(k.Acc); continue; }
            if (k.Pos < 1 || k.Pos > sq.Length || sq[k.Pos - 1].ToString() != k.Res)
                throw new InvalidDataException($"{k.Acc} {k.Pos}: residue {k.Res} does not match the isoform sequence in {src}");
            // --from-sites may read an earlier build's list, made before a class left Bio.
            string? why = !Bio.ContainsKey(k.Mod) ? "class_not_selected"
                : OnlyBeforeCollagenGlycine.Contains(k.Mod) && !BeforeCollagenGlycine(sq, k.Pos) ? "not_before_a_collagen_glycine" : null;
            if (why is null && OnlyOnHistones.Contains(k.Mod))
            {
                // An isoform XML carries no family comments: the canonical's entry in the proteome decides.
                histones ??= proteomes.TryGetValue(org, out string? prot) ? LoadUniprot(prot).Histones
                    : throw new ArgumentException($"{k.Mod} is selected only on histones: give --proteome {org}=<UniProt proteome XML> to know them");
                if (!histones.Contains(canon.GetValueOrDefault(k.Acc) ?? k.Acc.Split('-')[0])) why = "not_on_a_histone";
            }
            // Last, so that every other reason keeps its count.
            if (why is null && cutEvidence is not null && cutEvidence.TryGetValue((k.Acc, k.Pos, k.Mod), out var ce) && ce.Cut > 0 && ce.Inside < minPsms)
            {
                why = BlockedCutReason;
                cutDropped.Add((new Site(org, k.Acc, k.Pos, k.Mod, "", v.Datasets.Count, v.Psms, string.Join(",", v.Datasets)), ce));
            }
            if (why is null && support is not null && support[(k.Acc, k.Pos, k.Mod)] is { AtOnePercent: 0 } none)
            {
                why = NoSupportReason;
                unsupported.Add((new Site(org, k.Acc, k.Pos, k.Mod, "", v.Datasets.Count, v.Psms, string.Join(",", v.Datasets)), none));
            }
            if (why is not null) { leftOut[why] = leftOut.GetValueOrDefault(why) + 1; continue; }
            (keep.TryGetValue(k.Acc, out var l) ? l : keep[k.Acc] = new()).Add(new Site(org, k.Acc, k.Pos, k.Mod, "", v.Datasets.Count, v.Psms, string.Join(",", v.Datasets)));
        }
        string dst = Path.Combine(outDir, Path.GetFileName(src).Replace(".xml", $"_{tag}.xml"));
        int written = Annotate(src, dst, keep);
        prov["organisms"]![org] = new JsonObject
        {
            ["source_xml"] = src, ["source_sha256"] = Sha(src), ["output_xml"] = dst, ["output_sha256"] = Sha(dst), ["sites_written"] = written,
            ["sites_by_accession"] = new JsonObject(keep.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value.Count))),
            ["selected_accessions_not_in_this_xml"] = new JsonArray(elsewhere.Select(a => (JsonNode?)a).ToArray()),
            ["left_out"] = new JsonObject(leftOut.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
        };
        Console.WriteLine($"{org}: {written} isoform sites written to {dst}" + (elsewhere.Count > 0 ? $"; {elsewhere.Count} selected accession(s) not in this XML: {string.Join(", ", elsewhere)}" : ""));
    }
    if (cutEvidence is not null)
    {
        string cutTsv = Path.Combine(sitesOut, "blocked_cut_isoform_sites.tsv");
        WriteBlockedCut(cutTsv, cutDropped);
        prov["blocked_cut_dropped"] = new JsonObject
        {
            ["dropped"] = cutDropped.Count, ["only_at_the_cut"] = cutDropped.Count(d => d.Evidence.Inside == 0),
            ["by_organism_and_modification"] = new JsonObject(cutDropped.GroupBy(d => $"{d.Site.Organism} {d.Site.Modification}").OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count()))),
            ["tsv"] = cutTsv, ["tsv_sha256"] = Sha(cutTsv),
        };
        Console.WriteLine($"{cutDropped.Count} isoform sites dropped whose evidence is a peptide cut at the blocked lysine ({cutTsv})");
    }
    if (support is not null) prov["no_1pct_peptidoform"] = WriteUnsupported(Path.Combine(sitesOut, "no_1pct_peptidoform_isoform_sites.tsv"), null, unsupported);
    prov["wall_s"] = Math.Round(all.Elapsed.TotalSeconds, 1);
    string provFile = Path.Combine(outDir, $"isoform_provenance_{tag}.json");
    File.WriteAllText(provFile, prov.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"provenance: {provFile}");
    return 0;
}

/// <summary>Declared exclusions (the file) plus measured ones (the catalog's runs), one row per (dataset, class).</summary>
static List<Exclusion> Exclusions(string file, string? catalog, double phPct, double ggPct)
{
    var rows = new SortedDictionary<(string, string), string>();
    foreach (var p in File.ReadLines(file).Skip(1).Where(l => l.Trim().Length > 0).Select(l => l.Split('\t')))
        foreach (string cls in p[1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Bio.Values.Any(v => v.Class == cls)) throw new InvalidDataException($"{file}: {p[0]}: '{cls}' is not a class this builder selects");
            rows[(p[0], cls)] = p.Length > 2 && p[2].Length > 0 ? p[2] : "declared";
        }
    if (catalog is not null)
    {
        using var con = new DuckDBConnection($"Data Source={catalog};ACCESS_MODE=READ_ONLY");
        con.Open();
        using var c = con.CreateCommand();
        string psms = PsmsOnePercent(con, catalog);
        // The peptidoform spells a mod as the ingesting mzLib serialised it: phospho is UNIMOD:21 throughout; GG was
        // [Info:GG (Ubiquitination Site) on K] before mzLib #1328 and UNIMOD:121 after.
        c.CommandText = @"
          SELECT dataset_id, count(*)::BIGINT,
                 count(*) FILTER (WHERE 100.0 * ph / n >= $ph)::BIGINT, max(100.0 * ph / n)::DOUBLE,
                 count(*) FILTER (WHERE 100.0 * gg / n >= $gg)::BIGINT, max(100.0 * gg / n)::DOUBLE
          FROM (SELECT dataset_id, run_id, count(*) n,
                       count(*) FILTER (WHERE peptidoform LIKE '%UNIMOD:21]%') ph,
                       count(*) FILTER (WHERE peptidoform LIKE '%UNIMOD:121]%' OR peptidoform LIKE '%GG (Ubiquitination Site)%') gg
                FROM " + psms + @" WHERE target_decoy = 'target' GROUP BY 1, 2)
          GROUP BY 1";
        c.Parameters.Add(new DuckDBParameter("ph", phPct));
        c.Parameters.Add(new DuckDBParameter("gg", ggPct));
        using var r = c.ExecuteReader();
        while (r.Read())
            foreach (var (cls, hit, max, thr) in new[] { ("phospho", r.GetInt64(2), r.GetDouble(3), phPct), ("GG", r.GetInt64(4), r.GetDouble(5), ggPct) })
                if (hit > 0)
                {
                    string m = $"measured: {hit}/{r.GetInt64(1)} runs with {cls} >= {thr:0.##}% of 1% target PSMs, max {max:0.0}%";
                    var key = (r.GetString(0), cls);
                    rows[key] = rows.TryGetValue(key, out string? d) ? d + "; " + m : m;
                }
    }
    return rows.Select(kv => new Exclusion(kv.Key.Item1, kv.Key.Item2, kv.Value)).ToList();
}

/// <summary>
/// The 1% PSMs to measure enrichment on: the catalog's <c>psms_1pct</c> where it has one. Catalog version 13 (datarepo
/// 1.3.5+, 2026-10-19) has no PSM view; the store's bundles still hold <c>psms.parquet</c>, so the PSMs of every bundle the
/// catalog serves are read from <c>&lt;store&gt;/&lt;dataset&gt;/&lt;bundle&gt;/psms.parquet</c> (the store beside the catalogs
/// folder), at the catalog's own 1% rule (<c>peptidoforms_1pct</c>: q-value and, where set, notch q-value at most 0.01).
/// </summary>
static string PsmsOnePercent(DuckDBConnection con, string catalog)
{
    using (var t = con.CreateCommand())
    {
        t.CommandText = "select count(*) from information_schema.tables where table_name = 'psms_1pct'";
        if (Convert.ToInt64(t.ExecuteScalar()) > 0) return "psms_1pct";
    }
    string store = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(catalog))!, "..", "store"));
    var parts = new List<string>();
    using var c = con.CreateCommand();
    c.CommandText = "select distinct dataset_id, bundle_id from runs order by 1";
    using var r = c.ExecuteReader();
    while (r.Read())
    {
        string f = Path.Combine(store, r.GetString(0), r.GetString(1), "psms.parquet");
        if (!File.Exists(f)) throw new FileNotFoundException($"the catalog serves {r.GetString(0)} bundle {r.GetString(1)}, and its PSMs are not at {f}");
        parts.Add($"SELECT '{r.GetString(0)}' AS dataset_id, run_id, peptidoform, target_decoy FROM read_parquet('{f.Replace('\\', '/').Replace("'", "''")}') " +
                  "WHERE q_value <= 0.01 AND (q_value_notch IS NULL OR q_value_notch <= 0.01)");
    }
    if (parts.Count == 0) throw new InvalidDataException($"{catalog}: no runs, so no PSMs to measure enrichment on");
    Console.WriteLine($"enrichment measured on the PSMs of {parts.Count} bundles in {store} (the catalog has no psms_1pct)");
    return "(" + string.Join(" UNION ALL ", parts) + ")";
}

/// <summary>"dataset|modification name" for every Bio modification of each excluded (dataset, class).</summary>
static HashSet<string> ModSet(List<Exclusion> rows) =>
    rows.SelectMany(e => Bio.Where(kv => kv.Value.Class == e.Class).Select(kv => e.Dataset + "|" + kv.Key)).ToHashSet(StringComparer.Ordinal);

static string NotExcluded(HashSet<string> excluded) => excluded.Count == 0 ? "" :
    $"\n            AND (s.dataset_id || '|' || s.modification_name) NOT IN ({string.Join(",", excluded.Order(StringComparer.Ordinal).Select(e => "'" + e.Replace("'", "''") + "'"))})";

static JsonNode WriteExclusions(string file, bool measured, double phPct, double ggPct, string sitesOut, List<Exclusion> rows)
{
    string used = Path.Combine(sitesOut, "enriched_exclusions_used.tsv");
    File.WriteAllText(used, "dataset\texcluded_class\tsource\r\n" + string.Concat(rows.Select(e => $"{e.Dataset}\t{e.Class}\t{e.Source}\r\n")));
    return new JsonObject
    {
        ["rule"] = "a site of a PTM class is not counted from a deposit that enriches that class (user, 2026-10-07)",
        ["declared_file"] = file, ["declared_sha256"] = Sha(file),
        ["measured"] = measured ? new JsonObject { ["phospho_pct_min"] = phPct, ["gg_pct_min"] = ggPct, ["over"] = "1% target PSMs per run (the catalog's psms_1pct, else each served bundle's psms.parquet at q and notch q <= 0.01)" } : null,
        ["used_file"] = used, ["used_sha256"] = Sha(used), ["rows"] = rows.Count,
    };
}

/// <summary>One row per (dataset, isoform site): the groups it was reported in, and the verdict of aging's rule.</summary>
static List<IsoVerdict> IsoformVerdicts(string catalog, Dictionary<string, string> canon, out JsonObject meta)
{
    using var con = new DuckDBConnection($"Data Source={catalog};ACCESS_MODE=READ_ONLY");
    con.Open();
    meta = new JsonObject();
    using (var c = con.CreateCommand())
    {
        c.CommandText = "select catalog_id, builder_version, built_utc from catalog_meta";
        using var r = c.ExecuteReader();
        r.Read();
        meta["id"] = r.GetValue(0)?.ToString(); meta["datarepo"] = r.GetValue(1)?.ToString(); meta["built_utc"] = r.GetValue(2)?.ToString();
        meta["path"] = catalog;
    }
    string names = string.Join(",", Bio.Keys.Select(n => "'" + n.Replace("'", "''") + "'"));
    static string Lit(string s) => "'" + s.Replace("'", "''") + "'";
    // An Ensembl-only accession's canonical comes from its gene; an isoform's from its -N suffix.
    string canonMap = canon.Count == 0 ? "SELECT NULL::VARCHAR AS acc, NULL::VARCHAR AS canon WHERE false"
        : "SELECT * FROM (VALUES " + string.Join(", ", canon.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"({Lit(kv.Key)}, {Lit(kv.Value)})")) + ") t(acc, canon)";
    var rows = new List<IsoVerdict>();
    using (var c = con.CreateCommand())
    {
        c.CommandText = $@"
          WITH org AS (SELECT dataset_id, organism_name FROM (
              SELECT dataset_id, organism_name, count(*) n FROM proteins WHERE organism IS NOT NULL GROUP BY 1,2)
            QUALIFY row_number() OVER (PARTITION BY dataset_id ORDER BY n DESC)=1),
          canon_map AS ({canonMap}),
          site AS (
            SELECT s.*, coalesce(m.canon, split_part(s.protein_accession, '-', 1)) AS canonical
            FROM ptm_sites s LEFT JOIN canon_map m ON m.acc = s.protein_accession
            WHERE s.target_decoy='target' AND s.best_q_value<=0.01 AND s.best_ambiguity_level='1'
              AND s.modification_name IN ({names}) AND (s.protein_accession LIKE '%-%' OR m.acc IS NOT NULL)),
          grp AS (
            SELECT DISTINCT st.ptm_site_id, g.protein_group_id, g.protein_accessions
            FROM ptm_stoichiometry st JOIN protein_groups_1pct g USING (protein_group_id)
            WHERE g.target_decoy='target'),
          canon_elsewhere AS (
            SELECT DISTINCT g.dataset_id, a AS acc
            FROM protein_groups_1pct g, unnest(g.protein_accessions) t(a)
            WHERE g.target_decoy='target')
          SELECT o.organism_name, s.dataset_id, s.protein_accession, s.canonical, s.position, s.residue,
                 s.modification_name, s.n_psms::BIGINT,
                 count(gr.protein_group_id)::BIGINT AS n_groups,
                 bool_or(list_contains(gr.protein_accessions, s.canonical)) AS group_has_canonical,
                 bool_or(NOT list_contains(gr.protein_accessions, s.canonical)) AS isoform_only_group,
                 any_value(ce.acc) IS NOT NULL AS canonical_in_dataset
          FROM site s JOIN org o USING (dataset_id)
          LEFT JOIN grp gr ON gr.ptm_site_id = s.ptm_site_id
          LEFT JOIN canon_elsewhere ce ON ce.dataset_id = s.dataset_id AND ce.acc = s.canonical
          GROUP BY ALL";
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            // isoform_sites.py stopped on an organism outside the three; the isoform XMLs exist only for them.
            if (!Orgs.TryGetValue(r.GetString(0), out string? org)) continue;
            bool? B(int i) => r.IsDBNull(i) ? null : r.GetBoolean(i);
            long groups = Convert.ToInt64(r.GetValue(8));
            bool? hasCanon = B(9), isoOnly = B(10);
            bool canonIn = r.GetBoolean(11);
            string verdict = groups == 0 ? "no_1pct_group"
                : hasCanon == true ? "ambiguous_group"
                : canonIn ? "isoform_group_but_canonical_also_identified"
                : "isoform_by_parsimony";
            rows.Add(new IsoVerdict(org, r.GetString(1), r.GetString(2), r.GetString(3), Convert.ToInt32(r.GetValue(4)), r.GetValue(5)?.ToString() ?? "",
                r.GetString(6), Convert.ToInt64(r.GetValue(7)), groups, hasCanon, isoOnly, canonIn, verdict));
        }
    }
    // isoform_sites.py wrote DuckDB's row order, which no query fixes; this order is stable.
    return rows.OrderBy(v => v.Org, StringComparer.Ordinal).ThenBy(v => v.Dataset, StringComparer.Ordinal).ThenBy(v => v.Acc, StringComparer.Ordinal)
        .ThenBy(v => v.Pos).ThenBy(v => v.Mod, StringComparer.Ordinal).ToList();
}

static Dictionary<(string Org, string Acc, int Pos, string Res, string Mod), (long Psms, SortedSet<string> Datasets)> Rollup(List<IsoVerdict> rows, params string[] ok)
{
    var agg = new Dictionary<(string, string, int, string, string), (long Psms, SortedSet<string> Datasets)>();
    foreach (var r in rows.Where(r => ok.Contains(r.Verdict)))
    {
        var k = (r.Org, r.Acc, r.Pos, r.Res, r.Mod);
        var (p, d) = agg.TryGetValue(k, out var v) ? v : (0L, new SortedSet<string>(StringComparer.Ordinal));
        d.Add(r.Dataset);
        agg[k] = (p + r.Psms, d);
    }
    return agg;
}

/// <summary>Python's spelling of a nullable bool in a csv cell, so the tables read as v1's did.</summary>
static string Py(bool? b) => b switch { true => "True", false => "False", null => "" };

static List<Site> FromSites(string dir, IEnumerable<string> orgs) =>
    orgs.SelectMany(o => File.ReadLines(Path.Combine(dir, $"sites_{o}.tsv")).Skip(1).Where(l => l.Length > 0).Select(l => l.Split('\t'))
        .Select(p => new Site(o, p[0], int.Parse(p[1]), p[3], p[4], int.Parse(p[5]), long.Parse(p[6]), p[7]))).ToList();

/// <summary>(accession, position) -> chemistry classes of UniProt 'modified residue' features; accession -> sequence;
/// and every such feature in document order (its index among the entry's modified residues; position 0 when it has none);
/// and the accessions of the histones (HistoneFamilies).</summary>
static (Dictionary<(string, int), HashSet<string>> Ann, Dictionary<string, string> Seq, List<UniSite> Sites, HashSet<string> Histones) LoadUniprot(string xml)
{
    var ann = new Dictionary<(string, int), HashSet<string>>();
    var seq = new Dictionary<string, string>(StringComparer.Ordinal);
    var sites = new List<UniSite>();
    var histones = new HashSet<string>(StringComparer.Ordinal);
    using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, IgnoreWhitespace = true });
    reader.MoveToContent();
    // The document's own namespace: UniProt's REST files declare http://uniprot.org/uniprot, its FTP reference proteomes
    // https://uniprot.org/uniprot (2026_03). Hard-coding one read every FTP entry as absent (agingPTM-v3, 2026-10-08).
    XNamespace ns = reader.NamespaceURI;
    if (ns.NamespaceName is not ("http://uniprot.org/uniprot" or "https://uniprot.org/uniprot"))
        throw new InvalidDataException($"{xml}: root namespace '{ns.NamespaceName}' is not UniProt's");
    while (!reader.EOF)
    {
        if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "entry" || reader.NamespaceURI != ns.NamespaceName) { reader.Read(); continue; }
        var e = (XElement)XNode.ReadFrom(reader);
        string acc = e.Element(ns + "accession")!.Value;
        string sq = seq[acc] = string.Concat(e.Element(ns + "sequence")!.Value.Where(c => !char.IsWhiteSpace(c)));
        if (e.Elements(ns + "comment").Where(c => (string?)c.Attribute("type") == "similarity").Select(c => c.Element(ns + "text")?.Value ?? "")
            .Any(t => HistoneFamilies.Any(h => t.StartsWith(h, StringComparison.Ordinal))))
            histones.Add(acc);
        int index = 0;
        foreach (var f in e.Elements(ns + "feature").Where(f => (string?)f.Attribute("type") == "modified residue"))
        {
            string desc = (string?)f.Attribute("description") ?? "";
            string d = desc.ToLowerInvariant();
            string cls = Rules.FirstOrDefault(r => d.Contains(r.Key)).Value ?? "other";
            int pos = 0;
            if (f.Element(ns + "location")?.Element(ns + "position")?.Attribute("position")?.Value is { Length: > 0 } p)
            {
                pos = int.Parse(p);
                var key = (acc, pos);
                (ann.TryGetValue(key, out var set) ? set : ann[key] = new()).Add(cls);
            }
            sites.Add(new UniSite(acc, index++, pos, pos >= 1 && pos <= sq.Length ? sq[pos - 1] : '?', desc, cls));
        }
    }
    return (ann, seq, sites, histones);
}

/// <summary>--uniprot-sites regular: each UniProt modified residue with the deposits that vouch for it (comma-joined;
/// empty = not kept). A deposit vouches when its ptm_sites has the site (target, best q &lt;= 0.01) under mzLib's name for
/// the feature or the same Unimod id, it does not enrich the site's class, and it is not left out.</summary>
static List<(UniSite Site, string Datasets)> UniprotVerdicts(string catalog, List<UniSite> uni, HashSet<(string, string)> enrichedFor, HashSet<string> leaveOut)
{
    var at = new Dictionary<(string, int), List<UniSite>>();
    foreach (var s in uni.Where(s => s.Pos > 0))
        (at.TryGetValue((s.Acc, s.Pos), out var l) ? l : at[(s.Acc, s.Pos)] = new()).Add(s);
    var vouch = new Dictionary<UniSite, SortedSet<string>>();
    using var con = new DuckDBConnection($"Data Source={catalog};ACCESS_MODE=READ_ONLY");
    con.Open();
    using var c = con.CreateCommand();
    c.CommandText = @"SELECT DISTINCT protein_accession, position, modification_name, modification, dataset_id FROM ptm_sites
                      WHERE target_decoy = 'target' AND best_q_value <= 0.01";
    using var r = c.ExecuteReader();
    while (r.Read())
    {
        if (r.IsDBNull(0) || r.IsDBNull(1) || !at.TryGetValue((r.GetString(0), Convert.ToInt32(r.GetValue(1))), out var here)) continue;
        string name = r.IsDBNull(2) ? "" : r.GetString(2), ds = r.GetString(4);
        string? unimod = r.IsDBNull(3) ? null : r.GetString(3);
        if (leaveOut.Contains(ds)) continue;
        foreach (var s in here)
        {
            bool same = name == MzLibName(s) || (unimod is { Length: > 0 } && UniprotUnimod(s.Desc) == unimod);
            if (!same || enrichedFor.Contains((ds, s.Class))) continue;
            (vouch.TryGetValue(s, out var set) ? set : vouch[s] = new(StringComparer.Ordinal)).Add(ds);
        }
    }
    return uni.Select(s => (s, vouch.TryGetValue(s, out var set) ? string.Join(",", set) : "")).ToList();
}

/// <summary>--from-sites with --uniprot-sites regular: the verdicts of an earlier build, checked against this XML.</summary>
static List<(UniSite Site, string Datasets)> VerdictsFromSites(string dir, string org, List<UniSite> uni)
{
    var rows = File.ReadLines(Path.Combine(dir, $"uniprot_sites_{org}.tsv")).Skip(1).Where(l => l.Length > 0).Select(l => l.Split('\t'))
        .ToDictionary(p => (p[0], int.Parse(p[1])), p => (Pos: int.Parse(p[2]), Desc: p[4], Kept: p[6] == "yes", Datasets: p.Length > 7 ? p[7] : ""));
    if (rows.Count != uni.Count) throw new InvalidDataException($"{dir}: uniprot_sites_{org}.tsv has {rows.Count} features, the XML {uni.Count}");
    return uni.Select(s => rows.TryGetValue((s.Acc, s.Index), out var v) && v.Pos == s.Pos && v.Desc == s.Desc
        ? (s, v.Kept ? (v.Datasets.Length > 0 ? v.Datasets : "from-sites") : "")
        : throw new InvalidDataException($"{dir}: uniprot_sites_{org}.tsv does not match the XML at {s.Acc} feature {s.Index}")).ToList();
}

/// <summary>mzLib's id for a UniProt modified residue: the description up to its first ';', then " on " and the residue.</summary>
static string MzLibName(UniSite s) => s.Desc.Split(';')[0].Trim() + " on " + s.Res;

/// <summary>The Unimod id the catalog gives the same chemistry (results/enrichment-split_2026-11-04 uniprot_sites.cs);
/// null for a class outside the map, which then matches by name only.</summary>
static string? UniprotUnimod(string desc) => UnimodByPrefix.FirstOrDefault(p => desc.StartsWith(p.Prefix, StringComparison.Ordinal)).Id;

/// <summary>The isoform XML's Ensembl-only entries: accession, primary gene name, Ensembl gene ID (unversioned).</summary>
static List<EnsemblEntry> EnsemblEntries(string xml) =>
    UniprotEntries(xml).Where(e => (string?)e.Attribute("dataset") == "Ensembl").Select(e =>
    {
        XNamespace ns = e.Name.Namespace;
        string acc = e.Element(ns + "accession")!.Value;
        string? gene = e.Element(ns + "gene")?.Elements(ns + "name").FirstOrDefault(n => (string?)n.Attribute("type") == "primary")?.Value;
        string? id = GeneIds(e).FirstOrDefault();
        return new EnsemblEntry(acc, gene, id);
    }).ToList();

/// <summary>Every Swiss-Prot entry of a proteome XML: first accession, primary gene name, Ensembl gene IDs (unversioned).</summary>
static List<SpGene> SwissProtGenes(string xml) =>
    UniprotEntries(xml).Where(e => (string?)e.Attribute("dataset") == "Swiss-Prot").Select(e =>
    {
        XNamespace ns = e.Name.Namespace;
        string? gene = e.Element(ns + "gene")?.Elements(ns + "name").FirstOrDefault(n => (string?)n.Attribute("type") == "primary")?.Value;
        return new SpGene(e.Element(ns + "accession")!.Value, gene, GeneIds(e).ToHashSet(StringComparer.Ordinal));
    }).ToList();

/// <summary>Every entry of a proteome XML: first accession, sequence, primary gene name, Ensembl gene IDs (unversioned).</summary>
static Dictionary<string, GeneEntry> GeneEntries(string xml) =>
    UniprotEntries(xml).Select(e =>
    {
        XNamespace ns = e.Name.Namespace;
        string? gene = e.Element(ns + "gene")?.Elements(ns + "name").FirstOrDefault(n => (string?)n.Attribute("type") == "primary")?.Value;
        return new GeneEntry(e.Element(ns + "accession")!.Value, string.Concat(e.Element(ns + "sequence")!.Value.Where(c => !char.IsWhiteSpace(c))),
            gene, GeneIds(e).ToHashSet(StringComparer.Ordinal));
    }).ToDictionary(g => g.Acc, StringComparer.Ordinal);

/// <summary>D91: a site found on an accession the current proteome no longer has (UniProt chose another entry for the
/// gene), moved to that gene's current entry. The gene is the old entry's Ensembl gene IDs, else its primary gene name, and
/// must name exactly one current entry. The old sequence around the site, 7 residues each side (fewer at an end), must
/// occur exactly once in the new sequence; the site keeps its offset in it. Returns the moved site, or why not.</summary>
static (Site? To, string Why) Relocate(Site s, Dictionary<string, GeneEntry> old, Dictionary<string, List<string>> byGene, Dictionary<string, string> seq)
{
    if (!old.TryGetValue(s.Accession, out var o)) return (null, "not_in_canonical_xml");
    var to = o.GeneIds.SelectMany(g => byGene.GetValueOrDefault("ens:" + g) ?? new()).Distinct(StringComparer.Ordinal).ToList();
    if (to.Count == 0 && o.Gene is not null) to = byGene.GetValueOrDefault("name:" + o.Gene) ?? new();
    if (to.Count != 1) return (null, to.Count == 0 ? "replaced_no_current_entry_for_its_gene" : "replaced_gene_names_several_entries");
    if (s.Position < 1 || s.Position > o.Seq.Length) return (null, "position_out_of_range");
    const int flank = 7;
    int from = Math.Max(0, s.Position - 1 - flank), end = Math.Min(o.Seq.Length, s.Position + flank);
    string window = o.Seq[from..end], target = seq[to[0]];
    int at = target.IndexOf(window, StringComparison.Ordinal);
    if (at < 0) return (null, "replaced_sequence_around_site_not_found");
    if (target.IndexOf(window, at + 1, StringComparison.Ordinal) >= 0) return (null, "replaced_sequence_around_site_found_twice");
    return (s with { Accession = to[0], Position = at + (s.Position - 1 - from) + 1 }, "");
}

static IEnumerable<string> GeneIds(XElement e) =>
    e.Elements(e.Name.Namespace + "dbReference").Where(d => (string?)d.Attribute("type") == "Ensembl")
        .SelectMany(d => d.Elements(e.Name.Namespace + "property")).Where(p => (string?)p.Attribute("type") == "gene ID")
        .Select(p => ((string?)p.Attribute("value") ?? "").Split('.')[0]).Where(v => v.Length > 0).Distinct();

/// <summary>Streams a UniProt XML's top-level entries (either of UniProt's two namespaces, as <see cref="LoadUniprot"/>).</summary>
static IEnumerable<XElement> UniprotEntries(string xml)
{
    using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, IgnoreWhitespace = true });
    reader.MoveToContent();
    string ns = reader.NamespaceURI;
    if (ns is not ("http://uniprot.org/uniprot" or "https://uniprot.org/uniprot"))
        throw new InvalidDataException($"{xml}: root namespace '{ns}' is not UniProt's");
    while (!reader.EOF)
    {
        if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "entry" || reader.NamespaceURI != ns) { reader.Read(); continue; }
        yield return (XElement)XNode.ReadFrom(reader);
    }
}

/// <summary>Streams the XML line by line (LF out, as v1 wrote), inserting each accession's sites before the entry's
/// top-level &lt;sequence length=...&gt;. Every accession must reach an insertion point, or nothing is written.
/// With <paramref name="uniKeep"/> (--uniprot-sites regular), each of the source's UniProt modified-residue feature blocks
/// is copied only when its (accession, index) is kept; its position must agree with the verdict's, and every feature must
/// have a verdict, or nothing is written.</summary>
static int Annotate(string src, string dst, Dictionary<string, List<Site>> keep, Dictionary<(string, int), (int Pos, bool Keep)>? uniKeep = null)
{
    var left = keep.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    string tmp = dst + ".partial";
    int written = 0, featIndex = 0, seenFeatures = 0;
    string? acc = null;
    bool inEntry = false;
    using (var fi = new StreamReader(src, new UTF8Encoding(false)))
    using (var fo = new StreamWriter(tmp, false, new UTF8Encoding(false)) { NewLine = "\n" })
    {
        bool endsWithNewline = EndsWithNewline(src);
        string? line = fi.ReadLine();
        while (line is not null)
        {
            string next = fi.ReadLine()!;
            string st = line.TrimStart();
            if (uniKeep is not null && inEntry && acc is not null && st.StartsWith("<feature type=\"modified residue\"", StringComparison.Ordinal))
            {
                var block = new List<string> { line };
                bool closed = st.TrimEnd().EndsWith("/>", StringComparison.Ordinal);
                while (!closed)
                {
                    line = next ?? throw new InvalidDataException($"{src}: {acc}: a modified residue feature never ends");
                    next = fi.ReadLine()!;
                    block.Add(line);
                    closed = line.TrimStart().StartsWith("</feature>", StringComparison.Ordinal);
                }
                if (!uniKeep.TryGetValue((acc, featIndex), out var v))
                    throw new InvalidDataException($"{src}: {acc} modified residue {featIndex} has no verdict");
                string? p = block.Select(b => System.Text.RegularExpressions.Regex.Match(b, "<position position=\"(\\d+)\"")).FirstOrDefault(m => m.Success)?.Groups[1].Value;
                if ((p is null ? 0 : int.Parse(p)) != v.Pos)
                    throw new InvalidDataException($"{src}: {acc} modified residue {featIndex} is at {p ?? "no position"}, its verdict at {v.Pos}");
                if (v.Keep) foreach (var b in block) fo.Write(b + "\n");
                featIndex++;
                seenFeatures++;
                line = next;
                continue;
            }
            if (st.StartsWith("<entry ", StringComparison.Ordinal)) { inEntry = true; acc = null; featIndex = 0; }
            else if (inEntry && acc is null && st.StartsWith("<accession>", StringComparison.Ordinal))
                acc = st["<accession>".Length..st.IndexOf("</accession>", StringComparison.Ordinal)];
            else if (inEntry && st.StartsWith("<sequence length=", StringComparison.Ordinal) && acc is not null && left.TryGetValue(acc, out var sites))
            {
                string ind = line[..(line.Length - st.Length)];
                foreach (var s in sites.OrderBy(s => s.Position).ThenBy(s => s.Modification, StringComparer.Ordinal))
                {
                    fo.Write($"{ind}<feature type=\"modified residue\" description=\"{s.Modification}\">\n{ind}  <location>\n" +
                             $"{ind}    <position position=\"{s.Position}\"/>\n{ind}  </location>\n{ind}</feature>\n");
                    written++;
                }
                left.Remove(acc);
            }
            else if (st.StartsWith("</entry>", StringComparison.Ordinal)) inEntry = false;
            fo.Write(line);
            if (next is not null || endsWithNewline) fo.Write('\n');
            line = next;
        }
    }
    if (left.Count > 0)
    {
        File.Delete(tmp);
        throw new InvalidDataException($"{src}: {left.Count} accessions never reached an insertion point");
    }
    if (uniKeep is not null && seenFeatures != uniKeep.Count)
    {
        File.Delete(tmp);
        throw new InvalidDataException($"{src}: {seenFeatures} modified residue features streamed, {uniKeep.Count} read by the XML reader");
    }
    File.Move(tmp, dst, overwrite: true);
    return written;
}

static bool EndsWithNewline(string path)
{
    using var fs = File.OpenRead(path);
    if (fs.Length == 0) return false;
    fs.Seek(-1, SeekOrigin.End);
    return fs.ReadByte() == '\n';
}

static string Sha(string path)
{
    using var s = File.OpenRead(path);
    return Convert.ToHexStringLower(SHA256.HashData(s));
}

Dictionary<string, List<string>> Opts(string[] a)
{
    var d = new Dictionary<string, List<string>>(StringComparer.Ordinal);
    for (int i = 0; i + 1 < a.Length; i += 2)
        if (a[i].StartsWith("--", StringComparison.Ordinal)) (d.TryGetValue(a[i][2..], out var l) ? l : d[a[i][2..]] = new()).Add(a[i + 1]);
    return d;
}

string Need(string k) => opt.GetValueOrDefault(k)?[0] ?? throw new ArgumentException($"--{k} is required");

static int Usage(string why) { Console.Error.WriteLine($"usage error: {why} (see the header of BuildPtmDb.cs)"); return 2; }

record Site(string Organism, string Accession, int Position, string Modification, string SiteType, int NDatasets, long NPsms, string Datasets)
{
    public char Residue { get; init; }
}

record Exclusion(string Dataset, string Class, string Source);

/// <summary>--blocked-cut-evidence: a site's PSMs from peptides cut at its blocked lysine, the rest, and the datasets whose
/// only evidence was at the cut.</summary>
record CutEvidence(long Cut, long Inside, string CutOnlyDatasets);

/// <summary>--peptidoform-1pct: how many peptidoforms of a site's own datasets carry it, at 1% and at any q.</summary>
record Support(int AtOnePercent, int AtAnyQ);

record UniSite(string Acc, int Index, int Pos, char Res, string Desc, string Class);

record EnsemblEntry(string Acc, string? Gene, string? GeneId);

record SpGene(string Acc, string? Gene, HashSet<string> GeneIds);

record GeneEntry(string Acc, string Seq, string? Gene, HashSet<string> GeneIds);

record IsoVerdict(string Org, string Dataset, string Acc, string Canonical, int Pos, string Res, string Mod, long Psms, long Groups,
    bool? HasCanonical, bool? IsoformOnly, bool CanonicalInDataset, string Verdict);

static partial class Program
{
    static readonly Dictionary<string, string> Orgs = new() { ["Homo sapiens"] = "human", ["Mus musculus"] = "mouse", ["Rattus norvegicus"] = "rat" };
    static readonly HashSet<string> NotLoadedByMzLib = new(StringComparer.Ordinal) { "GG", "oglcnac" };

    /// <summary>GPTMD IdWithMotif -> (chemistry class, residue; null = protein N-terminus).</summary>
    static readonly Dictionary<string, (string Class, char? Residue)> Bio = new(StringComparer.Ordinal)
    {
        ["Phosphorylation on S"] = ("phospho", 'S'), ["Phosphorylation on T"] = ("phospho", 'T'), ["Phosphorylation on Y"] = ("phospho", 'Y'),
        ["Acetylation on K"] = ("acetylK", 'K'), ["Acetylation on X"] = ("acetylNterm", null),
        ["Methylation on K"] = ("me1K", 'K'), ["Trimethylation on K"] = ("me3K", 'K'), ["Methylation on R"] = ("me1R", 'R'),
        // agingPTM-v11 (the maintainer, 2026-12-08: "i agree with your recommendations for what to remove from the xml"):
        // Dimethylation on K and Dimethylation on R are not selected, and Trimethylation on K only on histones
        // (OnlyOnHistones; the maintainer, same day: "lets keep the ones on histones. if we every want to extend
        // identification to more cases, we'll need more data on real trimethylations"). Each keeps the residue's charge,
        // so a real one hardly moves its peptide's elution against the unmodified form (UniProt's sites: 1-2% of the
        // gradient), yet GPTMD's sites of these three move 9-12%, and more matches per site do not make them agree.
        // UniProt's own sites of the three are kept or left out as before (--uniprot-sites). The comparison rests on few
        // UniProt peptides (3, 13 and 20), so put them back if a larger reference disagrees.
        // agingPTM-v5 (the maintainer, 2026-10-26/27: "clean the databases and keep them clean until other PRs produce clean
        // databases"): Hydroxylation on P and K are not selected. GPTMD's sites of both carry the misplaced Met/Trp
        // oxidation fingerprint. Put them back once GPTMD's own filters make them clean.
        // agingPTM-v11 (the maintainer, 2026-12-08: "yes"): Hydroxylation on P is selected again, but only directly
        // before a collagen repeat's glycine (OnlyBeforeCollagenGlycine). 94% of those elute where UniProt's
        // hydroxyprolines do, against at most 50% of the rest. Hydroxylation on K stays out.
        ["Hydroxylation on P"] = ("hydroxyP", 'P'),
        // agingPTM-v7: Malonylation on K is not selected either. Its GPTMD sites run 10.1% on entrapment partners under
        // label-free-dda@12, and @13 takes it out of GPTMD's list.
        // agingPTM-v11 (the maintainer, same "yes"): Succinylation, Glutarylation, Crotonylation, Butyrylation and
        // Hydroxybutyrylation on K are not selected either. Real ones elute 17-33% of the gradient after the unmodified
        // peptide (about 50 synthetic peptides each, ProteomeTools' PTM TrainKit), while GPTMD's hardly move: at most 3-29%
        // elute where real ones do. UniProt's own sites of the five are kept or left out as before.
        ["HexNAc on S"] = ("oglcnac", 'S'), ["HexNAc on T"] = ("oglcnac", 'T'),
        ["GG (Ubiquitination Site) on K"] = ("GG", 'K'),
    };

    /// <summary>Bio modifications selected only on a histone (agingPTM-v11): H1, H2A, H2B, H3 and H4, variants included,
    /// as UniProt's similarity comment places the entry (HistoneFamilies). An isoform's canonical decides.</summary>
    static readonly HashSet<string> OnlyOnHistones = new(StringComparer.Ordinal) { "Trimethylation on K" };

    /// <summary>The Bio modifications on K that block trypsin (mzLib's CleavageBlockingModifications: acyl-K and GG since
    /// #1119, trimethyl-K since #1647; mono- and dimethyl-K do not block), with the Unimod number the catalog's
    /// peptidoforms write them as (--blocked-cut-evidence).</summary>
    static readonly Dictionary<string, string> BlockingOnK = new(StringComparer.Ordinal)
    {
        ["Acetylation on K"] = "1", ["GG (Ubiquitination Site) on K"] = "121", ["Trimethylation on K"] = "37",
    };

    /// <summary>The drop reason --blocked-cut-evidence drop writes.</summary>
    const string BlockedCutReason = "evidence_only_from_peptides_cut_at_the_blocked_lysine";

    /// <summary>The drop reason --peptidoform-1pct require writes.</summary>
    const string NoSupportReason = "no_peptidoform_at_1pct";

    /// <summary>A Bio class -> the Unimod number the catalog's peptidoforms write it as (--peptidoform-1pct).</summary>
    static readonly Dictionary<string, string> UnimodOfClass = new(StringComparer.Ordinal)
    {
        ["phospho"] = "21", ["acetylK"] = "1", ["acetylNterm"] = "1", ["me1K"] = "34", ["me3K"] = "37", ["me1R"] = "34", ["hydroxyP"] = "35", ["oglcnac"] = "43", ["GG"] = "121",
    };

    /// <summary>The starts of UniProt's similarity comments that make an entry a histone (not "histone deacetylase",
    /// not "histone-like Alba").</summary>
    static readonly string[] HistoneFamilies =
    {
        "Belongs to the histone H1/H5 family", "Belongs to the histone H2A family", "Belongs to the histone H2B family",
        "Belongs to the histone H3 family", "Belongs to the histone H4 family",
    };

    /// <summary>Bio modifications selected only directly before a collagen repeat's glycine (agingPTM-v11; see
    /// BeforeCollagenGlycine).</summary>
    static readonly HashSet<string> OnlyBeforeCollagenGlycine = new(StringComparer.Ordinal) { "Hydroxylation on P" };

    /// <summary>Whether the residue at 1-based <paramref name="pos"/> sits directly before a glycine that is one of three
    /// in G-x-x-G-x-x-G in <paramref name="sq"/>. It is judged by the sequence, not the protein's name, so collagen-like
    /// proteins count.</summary>
    static bool BeforeCollagenGlycine(string sq, int pos)
    {
        int g = pos;   // 0-based index of the next residue
        if (g < 1 || g >= sq.Length || sq[g] != 'G') return false;
        for (int first = g - 6; first <= g; first += 3)
            if (first >= 0 && first + 6 < sq.Length && sq[first] == 'G' && sq[first + 3] == 'G' && sq[first + 6] == 'G') return true;
        return false;
    }

    /// <summary>UniProt 'modified residue' description prefix -> the Unimod id the catalog's ptm_sites gives the same
    /// chemistry (from results/enrichment-split_2026-11-04 uniprot_sites.cs); the first match wins.</summary>
    static readonly (string Prefix, string Id)[] UnimodByPrefix =
    {
        ("Phosphoserine", "UNIMOD:21"), ("Phosphothreonine", "UNIMOD:21"), ("Phosphotyrosine", "UNIMOD:21"),
        ("N6-acetyllysine", "UNIMOD:1"), ("N-acetyl", "UNIMOD:1"), ("O-acetyl", "UNIMOD:1"),
        ("N6-succinyllysine", "UNIMOD:64"), ("N6-malonyllysine", "UNIMOD:747"), ("N6-glutaryllysine", "UNIMOD:1848"),
        ("N6-crotonyllysine", "UNIMOD:1363"), ("N6-butyryllysine", "UNIMOD:1289"), ("N6-(2-hydroxyisobutyryl)lysine", "UNIMOD:1849"),
        ("N6-methyllysine", "UNIMOD:34"), ("Omega-N-methylarginine", "UNIMOD:34"), ("N6,N6-dimethyllysine", "UNIMOD:36"),
        ("Asymmetric dimethylarginine", "UNIMOD:36"), ("Symmetric dimethylarginine", "UNIMOD:36"), ("Dimethylated arginine", "UNIMOD:36"),
        ("N6,N6,N6-trimethyllysine", "UNIMOD:37"), ("Citrulline", "UNIMOD:7"), ("Hydroxyproline", "UNIMOD:35"),
        ("4-hydroxyproline", "UNIMOD:35"), ("3-hydroxyproline", "UNIMOD:35"), ("5-hydroxylysine", "UNIMOD:35"),
        ("Pyrrolidone carboxylic acid", "UNIMOD:28"), ("Cysteine sulfenic acid", "UNIMOD:35"), ("Sulfotyrosine", "UNIMOD:40"),
        ("S-nitrosocysteine", "UNIMOD:275"), ("Nitrated tyrosine", "UNIMOD:354"), ("N6-lactoyllysine", "UNIMOD:2114"),
    };

    /// <summary>UniProt 'modified residue' description (lower case) -> chemistry class; the first match wins, in this order.</summary>
    static readonly KeyValuePair<string, string>[] Rules =
    {
        new("phospho", "phospho"), new("n6-acetyllysine", "acetylK"), new("n-acetyl", "acetylNterm"),
        new("n6,n6,n6-trimethyl", "me3K"), new("n6,n6-dimethyl", "me2K"), new("n6-methyllysine", "me1K"),
        new("dimethylarginine", "me2R"), new("omega-n-methylarginine", "me1R"),
        new("hydroxyproline", "hydroxyP"), new("hydroxylysine", "hydroxyK"),
        new("succinyl", "succinyl"), new("glutaryl", "glutaryl"), new("malonyl", "malonyl"), new("crotonyl", "crotonyl"),
        new("hydroxyisobutyryl", "hydroxybutyryl"), new("hydroxybutyryl", "hydroxybutyryl"), new("butyryl", "butyryl"),
    };
}
