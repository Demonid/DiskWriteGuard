using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace DiskWriteGuard.Core
{
    public class CulpritDatabase
    {
        public List<CulpritRule> Rules { get; private set; }
        public string LoadedFromPath { get; private set; }
        public string Version { get; private set; }
        public string UpdatedAt { get; private set; }

        public CulpritDatabase(List<CulpritRule> rules, string loadedFromPath, string version, string updatedAt)
        {
            Rules = rules != null ? NormalizeRules(rules) : new List<CulpritRule>();
            LoadedFromPath = loadedFromPath ?? string.Empty;
            Version = version ?? "1.0";
            UpdatedAt = updatedAt ?? string.Empty;
        }

        public static CulpritDatabase LoadDefault(string baseDir)
        {
            List<string> candidates = new List<string>();
            AddCandidate(candidates, baseDir, "data\\known_culprits.json");
            AddCandidate(candidates, baseDir, "..\\data\\known_culprits.json");
            AddCandidate(candidates, baseDir, "..\\..\\data\\known_culprits.json");
            AddCandidate(candidates, Environment.CurrentDirectory, "data\\known_culprits.json");
            AddCandidate(candidates, AppDomain.CurrentDomain.BaseDirectory, "data\\known_culprits.json");
            AddCandidate(candidates, AppDomain.CurrentDomain.BaseDirectory, "..\\data\\known_culprits.json");

            for (int i = 0; i < candidates.Count; i++)
            {
                string path = candidates[i];
                if (!File.Exists(path))
                {
                    continue;
                }

                try
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    serializer.MaxJsonLength = 8 * 1024 * 1024;
                    CulpritRuleFile fileObj = serializer.Deserialize<CulpritRuleFile>(json);
                    if (fileObj != null && fileObj.Rules != null && fileObj.Rules.Count > 0)
                    {
                        return new CulpritDatabase(fileObj.Rules, path, fileObj.Version, fileObj.UpdatedAt);
                    }
                }
                catch
                {
                    // Intentar siguiente candidato o fallback embebido.
                }
            }

            return new CulpritDatabase(BuildFallbackRules(), "fallback-embebido", "1.0-fallback", "2026-12-26");
        }

        private static void AddCandidate(List<string> candidates, string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            try
            {
                string full = Path.GetFullPath(Path.Combine(root, relative));
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (string.Equals(candidates[i], full, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }
                candidates.Add(full);
            }
            catch
            {
                // Ignorar rutas inválidas.
            }
        }

        private static List<CulpritRule> NormalizeRules(List<CulpritRule> rawRules)
        {
            List<CulpritRule> result = new List<CulpritRule>();
            for (int i = 0; i < rawRules.Count; i++)
            {
                CulpritRule r = rawRules[i];
                if (r == null)
                {
                    continue;
                }

                CulpritRule clean = new CulpritRule();
                clean.Id = r.Id ?? string.Empty;
                clean.Name = r.Name ?? string.Empty;
                clean.Category = string.IsNullOrWhiteSpace(r.Category) ? "Windows" : r.Category;
                clean.Severity = string.IsNullOrWhiteSpace(r.Severity) ? "Medio" : r.Severity;
                clean.ProcessNames = r.ProcessNames != null ? new List<string>(r.ProcessNames) : new List<string>();
                clean.PathPatterns = r.PathPatterns != null ? new List<string>(r.PathPatterns) : new List<string>();
                clean.Summary = r.Summary ?? string.Empty;
                clean.TypicalRate = r.TypicalRate ?? string.Empty;
                clean.RootCause = r.RootCause ?? string.Empty;
                clean.RemediationSteps = r.RemediationSteps != null ? new List<string>(r.RemediationSteps) : new List<string>();
                clean.ServiceName = r.ServiceName ?? string.Empty;
                clean.QuickActionHint = r.QuickActionHint ?? string.Empty;
                clean.Sources = r.Sources != null ? new List<string>(r.Sources) : new List<string>();
                result.Add(clean);
            }
            return result;
        }

        public CulpritRule MatchProcess(string processName, string exePath, string hotspotPath)
        {
            string normProc = NormalizeProcessName(processName);
            List<CulpritRule> procMatches = new List<CulpritRule>();

            if (!string.IsNullOrEmpty(normProc))
            {
                for (int i = 0; i < Rules.Count; i++)
                {
                    CulpritRule rule = Rules[i];
                    if (MatchesAnyProcessName(rule, normProc))
                    {
                        procMatches.Add(rule);
                    }
                }
            }

            if (procMatches.Count == 1)
            {
                return procMatches[0];
            }

            if (procMatches.Count > 1)
            {
                CulpritRule bestByHotspot = FindBestPathMatch(procMatches, hotspotPath);
                if (bestByHotspot != null)
                {
                    return bestByHotspot;
                }

                CulpritRule bestByExe = FindBestPathMatch(procMatches, exePath);
                if (bestByExe != null)
                {
                    return bestByExe;
                }

                return procMatches[0];
            }

            CulpritRule pathMatch = MatchPath(hotspotPath);
            if (pathMatch != null)
            {
                return pathMatch;
            }

            return MatchPath(exePath);
        }

        public CulpritRule MatchPath(string path)
        {
            return FindBestPathMatch(Rules, path);
        }

        public List<CulpritRule> Filter(string category, string query)
        {
            List<CulpritRule> filtered = new List<CulpritRule>();
            bool allCategories = string.IsNullOrWhiteSpace(category) ||
                                 string.Equals(category.Trim(), "Todas", StringComparison.OrdinalIgnoreCase);
            string normQuery = query != null ? query.Trim() : string.Empty;

            for (int i = 0; i < Rules.Count; i++)
            {
                CulpritRule rule = Rules[i];
                if (!allCategories && !string.Equals(rule.Category, category.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(normQuery) && !RuleMatchesQuery(rule, normQuery))
                {
                    continue;
                }

                filtered.Add(rule);
            }

            return filtered;
        }

        private static bool MatchesAnyProcessName(CulpritRule rule, string normProc)
        {
            for (int i = 0; i < rule.ProcessNames.Count; i++)
            {
                string candidate = NormalizeProcessName(rule.ProcessNames[i]);
                if (string.IsNullOrEmpty(candidate))
                {
                    continue;
                }

                if (string.Equals(normProc, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static CulpritRule FindBestPathMatch(List<CulpritRule> pool, string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || pool == null || pool.Count == 0)
            {
                return null;
            }

            string normPath = rawPath.Replace('/', '\\');
            CulpritRule bestRule = null;
            int bestLen = -1;

            for (int i = 0; i < pool.Count; i++)
            {
                CulpritRule rule = pool[i];
                for (int j = 0; j < rule.PathPatterns.Count; j++)
                {
                    string rawPattern = rule.PathPatterns[j];
                    if (string.IsNullOrWhiteSpace(rawPattern))
                    {
                        continue;
                    }

                    string normPattern = rawPattern.Replace('/', '\\').Trim();
                    string trimmedPattern = normPattern.TrimEnd('\\');
                    if (string.IsNullOrEmpty(trimmedPattern))
                    {
                        continue;
                    }

                    bool matched = normPath.IndexOf(normPattern, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   normPath.IndexOf(trimmedPattern, StringComparison.OrdinalIgnoreCase) >= 0;

                    if (matched && trimmedPattern.Length > bestLen)
                    {
                        bestLen = trimmedPattern.Length;
                        bestRule = rule;
                    }
                }
            }

            return bestRule;
        }

        private static bool RuleMatchesQuery(CulpritRule rule, string query)
        {
            if (ContainsIgnoreCase(rule.Id, query) ||
                ContainsIgnoreCase(rule.Name, query) ||
                ContainsIgnoreCase(rule.Category, query) ||
                ContainsIgnoreCase(rule.Severity, query) ||
                ContainsIgnoreCase(rule.Summary, query) ||
                ContainsIgnoreCase(rule.TypicalRate, query) ||
                ContainsIgnoreCase(rule.RootCause, query) ||
                ContainsIgnoreCase(rule.ServiceName, query) ||
                ContainsIgnoreCase(rule.QuickActionHint, query))
            {
                return true;
            }

            for (int i = 0; i < rule.ProcessNames.Count; i++)
            {
                if (ContainsIgnoreCase(rule.ProcessNames[i], query))
                {
                    return true;
                }
            }

            for (int i = 0; i < rule.PathPatterns.Count; i++)
            {
                if (ContainsIgnoreCase(rule.PathPatterns[i], query))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsIgnoreCase(string source, string query)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(query))
            {
                return false;
            }
            return source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string NormalizeProcessName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            string clean = name.Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean.Substring(0, clean.Length - 4);
            }
            return clean;
        }

        private static List<CulpritRule> BuildFallbackRules()
        {
            List<CulpritRule> list = new List<CulpritRule>();

            CulpritRule r1 = new CulpritRule();
            r1.Id = "nvidia-instant-replay";
            r1.Name = "NVIDIA App / GeForce Experience (Instant Replay)";
            r1.Category = "NVIDIA";
            r1.Severity = "Alto";
            r1.ProcessNames.Add("NVIDIA Share");
            r1.ProcessNames.Add("NVIDIA Overlay");
            r1.ProcessNames.Add("nvcontainer");
            r1.PathPatterns.Add("\\NVIDIA\\Temp");
            r1.PathPatterns.Add("\\NVIDIA Corporation\\");
            r1.Summary = "La grabación continua en segundo plano (Instant Replay / ShadowPlay) escribe búferes de video temporales constantemente en el disco C:.";
            r1.TypicalRate = "5 - 50 MB/s continuos (18 - 180 GB/h)";
            r1.RootCause = "Instant Replay graba el búfer circular de video en la carpeta temporal del sistema si no se desactiva o redirige a un disco secundario.";
            r1.RemediationSteps.Add("Abre la superposición de NVIDIA (Alt+Z) y desactiva Instant Replay cuando no lo necesites.");
            r1.RemediationSteps.Add("En Configuración > Grabaciones, mueve la carpeta de archivos temporales a otro disco.");
            r1.QuickActionHint = "Desactivar Instant Replay";
            list.Add(r1);

            CulpritRule r2 = new CulpritRule();
            r2.Id = "nvidia-telemetry";
            r2.Name = "NVIDIA Telemetry / Container Logs";
            r2.Category = "NVIDIA";
            r2.Severity = "Medio";
            r2.ProcessNames.Add("NvTelemetryContainer");
            r2.ProcessNames.Add("NVDisplay.Container");
            r2.ProcessNames.Add("nvcontainer");
            r2.PathPatterns.Add("\\NVIDIA Corporation\\NvTelemetry");
            r2.PathPatterns.Add("\\NVIDIA Corporation\\NVDisplay");
            r2.Summary = "Bucles de telemetría o registros de diagnóstico de NVIDIA que generan escrituras repetitivas en ProgramData.";
            r2.TypicalRate = "0.5 - 15 MB/s intermitentes";
            r2.RootCause = "Logs verbosos o errores de comunicación del contenedor de telemetría tras actualizaciones de controladores.";
            r2.RemediationSteps.Add("Actualiza o realiza una instalación limpia del controlador NVIDIA.");
            r2.RemediationSteps.Add("Revisa el servicio NvTelemetryContainer si está presente en el sistema.");
            r2.ServiceName = "NvTelemetryContainer";
            r2.QuickActionHint = "Revisar servicio NvTelemetryContainer";
            list.Add(r2);

            CulpritRule r3 = new CulpritRule();
            r3.Id = "nvidia-shader-cache";
            r3.Name = "NVIDIA Shader Cache (DXCache / GLCache)";
            r3.Category = "NVIDIA";
            r3.Severity = "Medio";
            r3.ProcessNames.Add("NVIDIA Overlay");
            r3.PathPatterns.Add("\\NVIDIA\\DXCache");
            r3.PathPatterns.Add("\\NVIDIA\\GLCache");
            r3.PathPatterns.Add("\\NVIDIA Corporation\\NV_Cache");
            r3.Summary = "Recompilación y escritura intensiva de cachés de shaders tras instalar drivers o actualizar juegos.";
            r3.TypicalRate = "10 - 80 MB/s en picos";
            r3.RootCause = "Los cambios de controlador invalidan cachés previos y fuerzan la escritura masiva de nuevos binarios.";
            r3.RemediationSteps.Add("Espera a que finalice la compilación inicial tras actualizar el driver.");
            r3.RemediationSteps.Add("Verifica el límite de tamaño de caché de shaders en el Panel de Control NVIDIA.");
            r3.QuickActionHint = "Inspeccionar carpeta DXCache";
            list.Add(r3);

            CulpritRule r4 = new CulpritRule();
            r4.Id = "windows-update-dosvc";
            r4.Name = "Windows Update / Delivery Optimization";
            r4.Category = "Windows";
            r4.Severity = "Alto";
            r4.ProcessNames.Add("TiWorker");
            r4.ProcessNames.Add("TrustedInstaller");
            r4.ProcessNames.Add("UsoClient");
            r4.PathPatterns.Add("\\SoftwareDistribution\\");
            r4.PathPatterns.Add("\\Logs\\CBS\\");
            r4.Summary = "Descarga, descompresión y registro CBS de actualizaciones acumulativas de Windows.";
            r4.TypicalRate = "10 - 150 MB/s en picos";
            r4.RootCause = "Instalación de parches del sistema o replicación P2P de Delivery Optimization (DoSvc).";
            r4.RemediationSteps.Add("Desactiva descargas desde otros equipos en Configuración > Windows Update > Optimización de entrega.");
            r4.RemediationSteps.Add("Si CBS.log crece de forma anormal, reinicia el equipo para concluir operaciones pendientes.");
            r4.ServiceName = "DoSvc";
            r4.QuickActionHint = "Detener DoSvc temporalmente";
            list.Add(r4);

            CulpritRule r5 = new CulpritRule();
            r5.Id = "windows-search-indexer";
            r5.Name = "Windows Search Indexer";
            r5.Category = "Windows";
            r5.Severity = "Medio";
            r5.ProcessNames.Add("SearchIndexer");
            r5.ProcessNames.Add("SearchProtocolHost");
            r5.PathPatterns.Add("\\Search\\Data\\Applications\\Windows");
            r5.Summary = "Reindexación continua de la base de datos Windows.edb en disco del sistema.";
            r5.TypicalRate = "2 - 25 MB/s sostenidos";
            r5.RootCause = "Carpetas de alta rotación (cachés, proyectos, descargas) incluidas en el índice de búsqueda.";
            r5.RemediationSteps.Add("Excluye carpetas temporales o de desarrollo en Opciones de indización.");
            r5.RemediationSteps.Add("Reconstruye el índice si la base de datos está corrupta.");
            r5.ServiceName = "WSearch";
            r5.QuickActionHint = "Pausar servicio WSearch";
            list.Add(r5);

            CulpritRule r6 = new CulpritRule();
            r6.Id = "chrome-chromium-cache";
            r6.Name = "Google Chrome / Navegadores Chromium";
            r6.Category = "Navegadores y Electron";
            r6.Severity = "Medio";
            r6.ProcessNames.Add("chrome");
            r6.ProcessNames.Add("msedge");
            r6.ProcessNames.Add("brave");
            r6.PathPatterns.Add("\\Google\\Chrome\\User Data");
            r6.PathPatterns.Add("\\Microsoft\\Edge\\User Data");
            r6.Summary = "Escritura constante en Cache, Code Cache, GPUCache, Service Worker e IndexedDB.";
            r6.TypicalRate = "1 - 20 MB/s en uso intenso";
            r6.RootCause = "Streaming de video, aplicaciones web pesadas, pestañas con fugas de estado o extensiones activas.";
            r6.RemediationSteps.Add("Usa el Administrador de tareas del navegador (Shift+Esc) para identificar pestañas o extensiones activas.");
            r6.RemediationSteps.Add("Limpia datos de sitios o Service Workers antiguos.");
            r6.QuickActionHint = "Abrir carpeta User Data";
            list.Add(r6);

            return list;
        }
    }
}
