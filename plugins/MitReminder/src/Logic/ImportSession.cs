namespace MitReminder.Logic;

internal sealed record ImportResult(string? Text, ImportPreview? Preview, string? Error);

// Only the editor thread owns the pending task. Workers take strings and never touch UI or game state.
internal sealed class ImportSession : IDisposable
{
    private CancellationTokenSource? cancellation;
    private Task<ImportResult>? pending;
    public bool Busy => pending != null;

    public Task Begin(string input, string fight, string phase,
        Func<string, CancellationToken, Task<string>>? fetch = null)
    {
        Cancel();
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        return pending = Task.Run(async () =>
        {
            string? text = null;
            try
            {
                token.ThrowIfCancellationRequested();
                text = fetch == null ? input : await fetch(input, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return new ImportResult(text, Import.Read(text, fight, phase), null);
            }
            catch (InvalidDataException ex) { return new ImportResult(text, null, ex.Message); }
            catch (OperationCanceledException) { return new ImportResult(null, null, "Import cancelled or timed out."); }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                return new ImportResult(null, null, "Could not read the paste. Try pasting the text directly.");
            }
            catch (Exception)
            {
                // A third-party exception can include a private link or the original input.
                return new ImportResult(null, null, "The preview failed. Check the format or paste a smaller section.");
            }
        });
    }

    public ImportResult? Take()
    {
        if (pending?.IsCompleted != true)
            return null;
        var result = pending.GetAwaiter().GetResult();
        pending = null;
        cancellation?.Dispose();
        cancellation = null;
        return result;
    }

    public void Cancel()
    {
        pending = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
    }

    public void Dispose() => Cancel();
}
