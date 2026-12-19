namespace MedicalTrading.Application.Backup;

/// <summary>
/// Maintenance mode (plan 01 §7): while a restore runs, the API refuses other users' requests.
/// <see cref="SessionEpochUtc"/> ends every session opened before the last restore: the restored
/// database is a different point in time, so everyone signs in again.
/// </summary>
public interface IMaintenanceState
{
    bool IsActive { get; }
    /// <summary>Shown to users while <see cref="IsActive"/> is true.</summary>
    string? Message { get; }
    /// <summary>Access tokens issued before this instant are rejected.</summary>
    DateTime? SessionEpochUtc { get; }
}

public sealed class MaintenanceState(IBackupStore store) : IMaintenanceState
{
    public const string DefaultMessage =
        "The system is under maintenance (a database restore is in progress). Please wait a few minutes, then sign in again.";

    private readonly Lock _gate = new();
    private DateTime? _epoch = store.LoadSessionEpoch();

    public bool IsActive { get; private set; }

    public string? Message { get; private set; }

    public DateTime? SessionEpochUtc
    {
        get { lock (_gate) return _epoch; }
    }

    public void Enter(string message = DefaultMessage)
    {
        Message = message;
        IsActive = true;
    }

    public void Exit()
    {
        IsActive = false;
        Message = null;
    }

    public void EndAllSessions(DateTime nowUtc)
    {
        lock (_gate) _epoch = nowUtc;
        store.SaveSessionEpoch(nowUtc);
    }
}
