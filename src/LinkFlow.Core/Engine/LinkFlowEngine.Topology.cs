namespace LinkFlow.Core;

public sealed partial class LinkFlowEngine
{
    private void MigrateHubKeys(IReadOnlyList<ConnectedSubDevice> devices)
    {
        if (_hub is not IMultiHubSource { DiscoveryComplete: true }) return;
        var aliases = devices.Where(d => d.HubId != null).GroupBy(d => string.IsNullOrWhiteSpace(d.DeviceId) ? $"ch{d.PhysicalChannel ?? d.Channel}" : d.DeviceId)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => FanState.KeyFor(g.Single()), StringComparer.Ordinal);
        ControlConfig current;
        lock (_configLock) current = _config;
        bool needsMigration = current.Fans.Keys.Concat(current.Profiles.SelectMany(p => p.Fans.Keys)).Any(aliases.ContainsKey);
        if (!needsMigration) return;
        UpdateConfig(c =>
        {
            static void Migrate(Dictionary<string, FanOverride> values, IReadOnlyDictionary<string, string> names)
            {
                foreach (var (oldKey, newKey) in names)
                    if (values.Remove(oldKey, out var value) && !values.ContainsKey(newKey)) values[newKey] = value;
            }
            Migrate(c.Fans, aliases);
            foreach (var profile in c.Profiles) Migrate(profile.Fans, aliases);
        });
        Log.Info("Identidades LINK migradas para endereços por controlador; ajustes e perfis preservados.");
    }
}
