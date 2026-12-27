using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace DiskWriteGuard.Core
{
    public static class SettingsStore
    {
        public static string GetDefaultPath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "DiskWriteGuard", "settings.json");
        }

        public static AppSettings Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return new AppSettings();
            }

            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new AppSettings();
                }

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 2 * 1024 * 1024;

                int rawSchemaVersion = ReadSchemaVersion(serializer, json);
                AppSettings loaded = serializer.Deserialize<AppSettings>(json);
                if (loaded == null)
                {
                    return new AppSettings();
                }

                if (loaded.ExtraWatchPaths == null)
                {
                    loaded.ExtraWatchPaths = new List<string>();
                }
                if (loaded.IgnoredProcesses == null)
                {
                    loaded.IgnoredProcesses = AppSettings.CreateDefaultIgnoredProcesses();
                }

                if (rawSchemaVersion < 2 || loaded.SettingsSchemaVersion < 2)
                {
                    // Migración v1 -> v2: nuevos defaults anti-spam preservando preferencias del usuario.
                    loaded.SettingsSchemaVersion = 2;
                    loaded.ProcessThresholdMbPerSec = 8.0;
                    loaded.SustainedSeconds = 120;
                    loaded.WindowMbThreshold5Min = 1500.0;
                    loaded.DriveThresholdMbPerSec = 50.0;
                    loaded.AlertCooldownSeconds = 600;
                    loaded.NotifyOnlyHighAndCritical = true;
                    loaded.IgnoredProcesses = AppSettings.CreateDefaultIgnoredProcesses();

                    EnsureSafeBounds(loaded);

                    if (IsSamePath(path, GetDefaultPath()))
                    {
                        Save(loaded, path);
                    }
                    return loaded;
                }

                EnsureSafeBounds(loaded);
                return loaded;
            }
            catch
            {
                return new AppSettings();
            }
        }

        private static int ReadSchemaVersion(JavaScriptSerializer serializer, string json)
        {
            try
            {
                Dictionary<string, object> raw = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if (raw == null)
                {
                    return 0;
                }

                foreach (KeyValuePair<string, object> kv in raw)
                {
                    if (string.Equals(kv.Key, "SettingsSchemaVersion", StringComparison.OrdinalIgnoreCase))
                    {
                        if (kv.Value == null)
                        {
                            return 0;
                        }
                        int parsed;
                        if (int.TryParse(kv.Value.ToString(), out parsed))
                        {
                            return parsed;
                        }
                        return 0;
                    }
                }
                return 0;
            }
            catch
            {
                return 0;
            }
        }

        private static void EnsureSafeBounds(AppSettings loaded)
        {
            if (loaded.ExtraWatchPaths == null)
            {
                loaded.ExtraWatchPaths = new List<string>();
            }
            if (loaded.IgnoredProcesses == null)
            {
                loaded.IgnoredProcesses = new List<string>();
            }
            if (loaded.ProcessThresholdMbPerSec <= 0.0)
            {
                loaded.ProcessThresholdMbPerSec = 8.0;
            }
            if (loaded.SustainedSeconds < 1)
            {
                loaded.SustainedSeconds = 120;
            }
            if (loaded.WindowMbThreshold5Min <= 0.0)
            {
                loaded.WindowMbThreshold5Min = 1500.0;
            }
            if (loaded.DriveThresholdMbPerSec <= 0.0)
            {
                loaded.DriveThresholdMbPerSec = 50.0;
            }
            if (loaded.AlertCooldownSeconds < 5)
            {
                loaded.AlertCooldownSeconds = 600;
            }
            if (loaded.PollIntervalMs < 250)
            {
                loaded.PollIntervalMs = 1000;
            }
            if (loaded.SummaryLogIntervalMinutes < 5)
            {
                loaded.SummaryLogIntervalMinutes = 15;
            }
            if (loaded.MaxLogRetentionDays < 1)
            {
                loaded.MaxLogRetentionDays = 30;
            }
        }

        private static bool IsSamePath(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            {
                return false;
            }
            try
            {
                return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static AppSettings LoadDefault()
        {
            return Load(GetDefaultPath());
        }

        public static ActionResult Save(AppSettings settings, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return new ActionResult(false, "La ruta del archivo de configuración está vacía.");
            }

            try
            {
                AppSettings toSave = settings != null ? settings.Clone() : new AppSettings();
                if (toSave.ExtraWatchPaths == null)
                {
                    toSave.ExtraWatchPaths = new List<string>();
                }

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 2 * 1024 * 1024;
                string json = serializer.Serialize(toSave);
                File.WriteAllText(path, json, new UTF8Encoding(false));

                return new ActionResult(true, string.Format("Configuración guardada en {0}.", path));
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("Error al guardar la configuración: {0}", ex.Message));
            }
        }

        public static ActionResult SaveDefault(AppSettings settings)
        {
            return Save(settings, GetDefaultPath());
        }
    }
}
