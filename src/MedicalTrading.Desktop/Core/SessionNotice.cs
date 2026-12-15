namespace MedicalTrading.Desktop.Core;

/// <summary>
/// A message to show instead of the generic "session ended" text the next time the session ends,
/// e.g. after a restore the administrator started: success ends every session on purpose.
/// </summary>
public sealed class SessionNotice
{
    private string? _message;

    public void Set(string? message) => _message = message;

    /// <summary>Returns the pending message (if any) and clears it.</summary>
    public string? Take() => Interlocked.Exchange(ref _message, null);
}
