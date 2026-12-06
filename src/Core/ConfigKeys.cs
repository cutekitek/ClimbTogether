using BepInEx.Configuration;

namespace ClimbTogether
{
    public static class ConfigKeys
    {
        public const string General = "General";
        public const string Network = "Network";
        public const string Rules = "Rules";
        public const string Respawn = "Respawn";
        public const string Economy = "Economy";
        public const string Items = "Items";
        public const string Players = "Players";
        public const string Voice = "Voice";
        public const string Ui = "UI";
        public const string Keys = "Keys";
        public const string Debug = "Debug";

        private static ConfigFile _file;

        internal static void Use(ConfigFile file) => _file = file;

        public static ConfigEntry<T> Bind<T>(string section, string key, T defaultValue, string description) =>
            Bind(section, key, defaultValue, new ConfigDescription(description));

        public static ConfigEntry<T> Bind<T>(string section, string key, T defaultValue, ConfigDescription description)
        {
            if (_file == null) return null;
            var definition = new ConfigDefinition(section, key);
            bool stored = ConfigMigration.IsStored(_file, definition);
            var entry = _file.Bind(definition, defaultValue, description);
            ConfigMigration.CarryOver(_file, entry, stored);
            return entry;
        }
    }
}
