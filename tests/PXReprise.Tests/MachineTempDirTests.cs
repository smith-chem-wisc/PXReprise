using PXReprise.Config;

namespace PXReprise.Tests;

/// <summary>
/// G191 (D115): the machine file's <c>temp_dir</c>, which <see cref="Program.Main"/> gives the engine and every program it
/// starts as TEMP, TMP and TMPDIR, so nothing lands on the system drive (the user, 2026-12-11).
/// </summary>
public class MachineTempDirTests
{
    private static string MachineFile(string dir, string keys = "") =>
        TestSupport.WriteFile(dir, $"m{Guid.NewGuid():N}.toml", $"work_root = '{dir}'\n{keys}[metamorpheus]\n\"1.1.16\" = 'x'\n");

    [Test]
    public void TheTempDirDefaultsToTheWorkRootsTempFolder()
    {
        string dir = TestSupport.TempDir();
        Assert.That(Machine.Load(MachineFile(dir)).TempDir, Is.EqualTo(Path.Combine(dir, "temp")));
    }

    [Test]
    public void TheTempDirIsReadFromTheMachineFile()
    {
        string dir = TestSupport.TempDir();
        string elsewhere = Path.Combine(dir, "scratch", "tmp");
        Assert.That(Machine.Load(MachineFile(dir, $"temp_dir = '{elsewhere}'\n")).TempDir, Is.EqualTo(elsewhere));
    }

    [Test]
    public void TheCommandLinesMachineFileGivesTheTempDir()
    {
        string dir = TestSupport.TempDir();
        string file = MachineFile(dir, $"temp_dir = '{Path.Combine(dir, "t")}'\n");
        Assert.That(Program.MachineTempDir(["fetch", "PXD000001", "--machine", file, "--out", dir]), Is.EqualTo(Path.Combine(dir, "t")));
        Assert.That(Program.MachineTempDir(["batch", "run", "q.toml", "--queue", "--machine", file]), Is.EqualTo(Path.Combine(dir, "t")),
            "a flag before --machine is not taken for its value");
        Assert.That(Program.MachineTempDir(["version"]), Is.Null, "no machine file, no change");
    }

    [Test]
    public void ACommandLineOrMachineFileThatDoesNotReadLeavesItToTheVerb()
    {
        string dir = TestSupport.TempDir();
        Assert.That(Program.MachineTempDir(["fetch", "--machine"]), Is.Null, "--machine without a value: the verb's usage error");
        Assert.That(Program.MachineTempDir(["fetch", "--machine", Path.Combine(dir, "absent.toml")]), Is.Null, "a missing file");
        string broken = TestSupport.WriteFile(dir, "broken.toml", "work_root = 1\n");
        Assert.That(Program.MachineTempDir(["fetch", "--machine", broken]), Is.Null, "a file the loader refuses");
    }

    [Test]
    public void EveryTempVariablePointsAtTheFolderWhichIsCreated()
    {
        string dir = Path.Combine(TestSupport.TempDir(), "made", "here");
        var set = new Dictionary<string, string?>(StringComparer.Ordinal);
        Program.UseTempDir(dir, (name, value) => set[name] = value);
        Assert.That(Directory.Exists(dir), Is.True);
        Assert.That(set.Keys, Is.EquivalentTo(new[] { "TEMP", "TMP", "TMPDIR" }));
        Assert.That(set.Values.Distinct(), Is.EqualTo(new[] { Path.GetFullPath(dir) }));
    }

    [Test]
    public void WithoutAMachineFileNothingIsSet()
    {
        var set = new Dictionary<string, string?>(StringComparer.Ordinal);
        Program.UseTempDir(null, (name, value) => set[name] = value);
        Assert.That(set, Is.Empty);
    }

    [Test]
    public async Task MainWithoutAMachineFileLeavesTheTempFolderAlone()
    {
        string before = Path.GetTempPath();
        Assert.That(await Program.Main(["version"]), Is.EqualTo(0));
        Assert.That(Path.GetTempPath(), Is.EqualTo(before));
    }
}
