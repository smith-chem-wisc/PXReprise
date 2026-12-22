using System.Globalization;
using System.Text.Json.Nodes;
using PXReprise.Config;

namespace PXReprise.Search;

/// <summary>A DIA library this machine has, from its file's <c>[dia_libraries.&lt;organism&gt;]</c>: the organism, the normalized
/// collision energy its spectra were predicted at, and the <c>.msl</c>.</summary>
public sealed record DiaLibraryFile(string Organism, int Energy, string Path);

/// <summary>The library a DIA deposit is searched against, or (when there is none) why it waits.</summary>
public sealed record DiaLibraryDecision(DiaLibraryFile? Library, string Reason);

/// <summary>
/// Decision 0151: which of the machine's DIA libraries fits a deposit. A library's spectra are predicted at one collision
/// energy, so the deposit's own energy, read from its scan filters by QC, decides.
/// <list type="bullet">
/// <item>The energy that predicts a run best is about 7 above the instrument's setting (dia's rule, from a QE HF and an
/// HF-X run). A stepped energy counts as the mean the scan filter states.</item>
/// <item>The nearest library is taken when it lies within 2 of that. The curve is flat there: 35 and 37 predict a run set to
/// 30 equally well (dia 062).</item>
/// <item>Every run must take the same library: a deposit is one search, and a search reads one.</item>
/// </list>
/// </summary>
public static class DiaLibraryChoice
{
    /// <summary>The park of a DIA deposit none of the machine's libraries fits. A new library gives it another look.</summary>
    public const string WaitingStatus = "waiting_dia_library";

    /// <summary>What a prediction's energy adds to the instrument's setting.</summary>
    public const double InstrumentOffset = 7;

    /// <summary>How far a library's energy may lie from the one wanted.</summary>
    public const double MaxDistance = 2;

    /// <summary>The key of a run's energy in its QC report entry.</summary>
    public const string ReportKey = "hcd_energy";

    /// <summary>The energy of each run a QC report passes. Null: QC could not read it.</summary>
    public static IReadOnlyDictionary<string, double?> Energies(JsonObject qcReport) => qcReport
        .Where(kv => kv.Value!["pass"]!.GetValue<bool>())
        .ToDictionary(kv => kv.Key, kv => kv.Value![ReportKey]?.GetValue<double>(), StringComparer.Ordinal);

    public static DiaLibraryDecision Choose(IReadOnlyList<DiaLibraryFile>? libraries, string organism, IReadOnlyDictionary<string, double?> energies)
    {
        var unread = energies.Where(kv => kv.Value is null).Select(kv => kv.Key).Order(StringComparer.Ordinal).ToList();
        if (energies.Count == 0 || unread.Count > 0)
            return new(null, $"the collision energy could not be read from {(unread.Count == 0 ? "any run" : string.Join(", ", unread))}, so no library can be chosen");
        var mine = (libraries ?? []).Where(l => l.Organism == organism).OrderBy(l => l.Energy).ToList();
        string have = mine.Count == 0 ? $"this machine names no DIA library for {organism}"
            : $"this machine's {organism} libraries are at {string.Join(", ", mine.Select(l => l.Energy))}";
        var taken = new HashSet<DiaLibraryFile>();
        foreach (double energy in energies.Values.Select(v => v!.Value).Distinct().Order())
        {
            double wanted = energy + InstrumentOffset;
            var nearest = mine.OrderBy(l => Math.Abs(l.Energy - wanted)).FirstOrDefault();
            if (nearest is null || Math.Abs(nearest.Energy - wanted) > MaxDistance)
                return new(null, $"its runs are set to {N(energy)}, which wants a library at about {N(wanted)}; {have}");
            taken.Add(nearest);
        }
        string settings = string.Join(", ", energies.Values.Select(v => v!.Value).Distinct().Order().Select(N));
        return taken.Count == 1
            ? new(taken.Single(), $"runs set to {settings}, library at {taken.Single().Energy}")
            : new(null, $"its runs are set to {settings} and want different libraries ({string.Join(", ", taken.Select(l => l.Energy).Order())}); one search reads one library, so the deposit has to be split");
    }

    private static string N(double x) => x.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The machine file's <c>[dia_libraries]</c>: a table for each organism, each key an energy and each value the
    /// <c>.msl</c> of a <c>library dia</c> build at it.</summary>
    internal static IReadOnlyList<DiaLibraryFile> Load(TomlSection? table)
    {
        var all = new List<DiaLibraryFile>();
        if (table is null) return all;
        foreach (string organism in table.Keys.ToList())
        {
            var energies = table.RequiredTable(organism);
            foreach (string key in energies.Keys.ToList())
            {
                string name = $"'dia_libraries.{organism}.{key}'", path = energies.RequiredString(key);
                if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int energy) || energy is < 10 or > 60)
                    throw new ConfigException(table.File, $"{name}: the key is the library's normalized collision energy, a whole number from 10 to 60");
                if (!Path.IsPathRooted(path) || !path.EndsWith(".msl", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                    throw new ConfigException(table.File, $"{name} = '{path}' must be the full path of a .msl library that exists");
                all.Add(new(organism, energy, path));
            }
            energies.RefuseUnknownKeys();
        }
        table.RefuseUnknownKeys();
        return all;
    }
}
