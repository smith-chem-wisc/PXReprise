namespace PXReprise.Batch;

/// <summary>
/// A write to a file others read while the batch runs (<c>state.json</c>, <c>batch.log</c>, the manifest), tried again while
/// someone has it open. Windows refuses to append to a file opened without write sharing, and to rename over one opened
/// without delete sharing, which is how many programs read (Python's <c>open</c>, <c>File.ReadAllText</c>). Such a read lasts
/// milliseconds, but the refusal ended the driver, and with it the searches under way.
/// </summary>
internal static class PastReaders
{
    /// <summary>How long a write waits. What is still refused then is thrown.</summary>
    internal static TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(30);

    internal static void Do(Action write)
    {
        for (var until = DateTime.UtcNow + Patience; ; Thread.Sleep(50))
        {
            try { write(); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && DateTime.UtcNow < until) { }
        }
    }
}
