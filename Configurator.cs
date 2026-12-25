// Configure Mod page in the Reloaded launcher. Runs in the launcher, not in the game, so only touch Settings here.
using Reloaded.Mod.Interfaces;

namespace p4g64.nightmare;

public class Configurator : IConfiguratorV3
{
    string _modDir = "";
    Settings? _cfg;

    public void SetModDirectory(string modDirectory) => _modDir = modDirectory;
    public void SetConfigDirectory(string configDirectory) { }
    public void Migrate(string oldDirectory, string newDirectory) { }
    public void SetContext(in ConfiguratorContext context) { }
    public bool TryRunCustomConfiguration() => false;

    public IConfigurable[] GetConfigurations()
    {
        var path = Path.Combine(_modDir, "NightmareSettings.json");
        if (_cfg == null)
        {
            var cfg = Settings.Load(path);
            if (!Settings.LoadFailed) cfg.Save = () => Settings.Write(path, cfg);
            _cfg = cfg;
        }
        return new IConfigurable[] { _cfg };
    }
}
