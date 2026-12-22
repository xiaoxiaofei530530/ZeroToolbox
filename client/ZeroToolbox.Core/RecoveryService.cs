namespace ZeroToolbox.Core;

public static class RecoveryService
{
    /// <summary>
    /// Idempotent startup recovery. A pending transaction whose target is already
    /// current means power/process loss occurred between pointer switch and commit.
    /// </summary>
    public static bool RecoverPending(InstallLayout layout)
    {
        var pending = layout.ReadPending();
        if (pending is null) return false;
        var current = layout.ReadCurrent();
        if (current is null || current.Version == pending.ToVersion)
            return TryRollbackPending(layout, "startup_recovery");

        // Pointer never switched (or already went back). Discard only the marker.
        TryDeleteMarker(layout);
        InstallLog.Write(layout, $"update_pending_discarded txn={pending.TransactionId} current={current.Version}");
        return false;
    }

    public static bool TryRollbackPending(InstallLayout layout, string reason)
    {
        var pending = layout.ReadPending();
        if (pending is null) return true;
        try
        {
            if (!SemVer.TryParse(pending.FromVersion, out _)) return false;
            // current.previous now points at the version we are restoring. The
            // pointer to put back is the one that was current.previous before
            // this transaction started, carried by the pending record.
            var previous = pending.FromPrevious ?? string.Empty;
            if (!string.IsNullOrEmpty(previous) &&
                (!SemVer.TryParse(previous, out _) || previous == pending.FromVersion))
                previous = string.Empty;
            layout.WriteCurrent(new CurrentPointer(pending.FromVersion, previous,
                Path.Combine("versions", pending.FromVersion)));
            layout.WriteHealthy(new HealthyPointer(pending.FromVersion, DateTimeOffset.UtcNow.ToString("O")));
            File.Delete(layout.PendingPath);
            InstallLog.Write(layout, $"update_rolled_back txn={pending.TransactionId} from={pending.ToVersion} to={pending.FromVersion} reason={reason}");
            return true;
        }
        catch (Exception ex)
        {
            InstallLog.Write(layout, $"update_rollback_failed txn={pending.TransactionId} reason={reason} error={ex.GetType().Name}");
            return false;
        }
    }

    private static void TryDeleteMarker(InstallLayout layout)
    {
        try { File.Delete(layout.PendingPath); } catch { }
    }
}
