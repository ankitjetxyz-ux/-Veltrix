namespace Veltrix.Service.Monitoring;

internal readonly record struct ApplicationProcess(uint Id, long Started)
{
    public bool IsKnown => Id != 0 && Started > 0;
}

internal sealed class ApplicationAccessSessions
{
    private readonly Dictionary<string, HashSet<ApplicationProcess>> _unlocked = new(StringComparer.OrdinalIgnoreCase);

    public bool TryUse(string appId, ApplicationProcess process, Func<ApplicationProcess, bool> isRunning)
    {
        if (!process.IsKnown || !_unlocked.TryGetValue(appId, out var processes)) return false;
        if (processes.Contains(process) && isRunning(process)) return true;

        processes.RemoveWhere(instance => !isRunning(instance));
        if (processes.Count == 0)
        {
            _unlocked.Remove(appId);
            return false;
        }
        if (!isRunning(process)) return false;
        processes.Add(process);
        return true;
    }

    public void Grant(string appId, IEnumerable<ApplicationProcess> processes) =>
        _unlocked[appId] = processes.Where(process => process.IsKnown).ToHashSet();

    public void Revoke(string appId) => _unlocked.Remove(appId);
}
