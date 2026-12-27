using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using DiskWriteGuard.Core;
using DiskWriteGuard.UI;

namespace DiskWriteGuard
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Theme.TryEnableDpiAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string logPath = null;
            bool runSelfTest = false;
            bool startMinimized = false;
            string screenshotPath = null;
            bool screenshotDemo = false;
            string screenshotSettingsPath = null;
            int settingsTabIndex = 0;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i] ?? string.Empty;
                    if (string.Equals(arg, "--self-test", StringComparison.OrdinalIgnoreCase))
                    {
                        runSelfTest = true;
                    }
                    else if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                    {
                        startMinimized = true;
                    }
                    else if (string.Equals(arg, "--log", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        logPath = args[++i];
                    }
                    else if (string.Equals(arg, "--screenshot", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        screenshotPath = args[++i];
                        screenshotDemo = false;
                    }
                    else if (string.Equals(arg, "--screenshot-demo", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        screenshotPath = args[++i];
                        screenshotDemo = true;
                    }
                    else if (string.Equals(arg, "--screenshot-settings", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        screenshotSettingsPath = args[++i];
                        settingsTabIndex = 0;
                    }
                    else if (string.Equals(arg, "--screenshot-settings-filters", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        screenshotSettingsPath = args[++i];
                        settingsTabIndex = 1;
                    }
                }
            }

            if (runSelfTest)
            {
                if (string.IsNullOrEmpty(logPath))
                {
                    logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "self-test.log");
                }
                return RunSelfTest(logPath);
            }

            if (!string.IsNullOrEmpty(screenshotPath))
            {
                return CaptureScreenshot(screenshotPath, screenshotDemo);
            }

            if (!string.IsNullOrEmpty(screenshotSettingsPath))
            {
                return CaptureSettingsScreenshot(screenshotSettingsPath, settingsTabIndex);
            }

            bool createdNew = false;
            using (Mutex singleInstance = new Mutex(true, "Local\\DiskWriteGuard_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    if (!startMinimized)
                    {
                        MessageBox.Show(
                            "DiskWriteGuard ya se encuentra en ejecución. Revisa el icono en la bandeja del sistema.",
                            "DiskWriteGuard",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                    return 0;
                }

                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                CulpritDatabase db = CulpritDatabase.LoadDefault(baseDir);
                AppSettings settings = SettingsStore.LoadDefault();
                if (settings == null)
                {
                    settings = new AppSettings();
                }
                settings.AutoStartWithWindows = ActionExecutor.IsAutoStartEnabled();
                if (settings.AutoStartWithWindows)
                {
                    settings.StartMinimizedToTray = ActionExecutor.IsAutoStartMinimized();
                }

                IncidentLogger logger = new IncidentLogger(IncidentLogger.GetDefaultLogDirectory());
                if (settings.EnablePersistentLogging)
                {
                    logger.PruneOldLogs(settings.MaxLogRetentionDays, 5L * 1024 * 1024);
                }

                using (DiskMonitorService monitor = new DiskMonitorService(db, settings, logger))
                {
                    using (MainForm form = new MainForm(db, monitor, settings, false, startMinimized))
                    {
                        Application.Run(form);
                    }
                }
            }
            return 0;
        }

        private static int RunSelfTest(string logPath)
        {
            StringBuilder log = new StringBuilder();
            bool passed = true;

            Action<string> write = delegate(string line)
            {
                string stamped = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}", DateTime.Now, line);
                log.AppendLine(stamped);
                try
                {
                    Console.WriteLine(stamped);
                }
                catch
                {
                    // Ignorar si /target:winexe no tiene consola adjunta
                }
            };

            string tempReportDir = null;
            string tempSettingsPath = null;
            string tempLogDir = null;
            try
            {
                write("=== Inicio de auto-prueba DiskWriteGuard (--self-test) ===");
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;

                // 1. Carga de base de conocimiento
                CulpritDatabase db = CulpritDatabase.LoadDefault(baseDir);
                int totalRules = db != null && db.Rules != null ? db.Rules.Count : 0;
                write(string.Format("Base de conocimiento cargada desde: {0}", db != null ? (db.LoadedFromPath ?? "(embebida)") : "(nula)"));
                write(string.Format("Total de reglas cargadas: {0}", totalRules));
                if (totalRules < 15)
                {
                    write("FALLO: Se esperaban al menos 15 reglas en known_culprits.json.");
                    passed = false;
                }

                int nvidiaCount = 0;
                int otherCount = 0;
                HashSet<string> categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (db != null && db.Rules != null)
                {
                    for (int i = 0; i < db.Rules.Count; i++)
                    {
                        CulpritRule r = db.Rules[i];
                        if (r == null) continue;
                        string cat = r.Category ?? string.Empty;
                        categories.Add(cat);
                        if (cat.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            nvidiaCount++;
                        }
                        else
                        {
                            otherCount++;
                        }
                    }
                }
                write(string.Format("Categorías detectadas ({0}): {1} | Reglas NVIDIA: {2} | Reglas no-NVIDIA: {3}",
                    categories.Count, string.Join(", ", ToArray(categories)), nvidiaCount, otherCount));
                if (nvidiaCount < 1 || otherCount < 1)
                {
                    write("FALLO: Deben existir reglas tanto de categoría NVIDIA como de otras categorías.");
                    passed = false;
                }

                // 2. Motor de monitoreo y 2 ciclos PollOnce()
                AppSettings settings = new AppSettings();
                using (DiskMonitorService monitor = new DiskMonitorService(db, settings))
                {
                    MonitorSnapshot s1 = monitor.PollOnce();
                    Thread.Sleep(250);
                    MonitorSnapshot s2 = monitor.PollOnce();

                    int procCount = s2 != null && s2.Processes != null ? s2.Processes.Count : 0;
                    double driveMb = s2 != null && s2.DriveStats != null ? s2.DriveStats.TotalWriteBytesPerSec / (1024.0 * 1024.0) : -1;
                    bool fallback = s2 != null && s2.DriveStats != null && s2.DriveStats.UsingFallbackAggregation;
                    write(string.Format("PollOnce x2 completado: procesos={0}, disco={1:0.00} MB/s, fallback={2}", procCount, driveMb, fallback));
                    if (s1 == null || s2 == null || s2.DriveStats == null)
                    {
                        write("FALLO: PollOnce() devolvió un snapshot nulo.");
                        passed = false;
                    }

                    // 3. Alerta sintética NVIDIA Share (28.5 MB/s)
                    string nvidiaTemp = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "NVIDIA\\Temp");
                    WriteAlert alert = monitor.TriggerSyntheticAlert("NVIDIA Share", 28.5, nvidiaTemp);
                    if (alert == null)
                    {
                        write("FALLO: TriggerSyntheticAlert devolvió null.");
                        passed = false;
                    }
                    else
                    {
                        string matchedId = alert.MatchedRule != null ? alert.MatchedRule.Id : "(sin regla)";
                        string matchedCat = alert.MatchedRule != null ? alert.MatchedRule.Category : "(sin categoría)";
                        write(string.Format("Alerta sintética creada: '{0}' | tasa={1:0.00} MB/s | regla={2} | categoría={3}",
                            alert.Title, alert.RateBytesPerSec / (1024.0 * 1024.0), matchedId, matchedCat));
                        if (alert.MatchedRule == null || matchedCat.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            write("FALLO: La alerta sintética de NVIDIA Share no coincidió con ninguna regla de categoría NVIDIA.");
                            passed = false;
                        }
                    }

                    // 4. Exportar reporte diagnóstico a carpeta temporal
                    tempReportDir = Path.Combine(Path.GetTempPath(), "DiskWriteGuard_SelfTest_" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(tempReportDir);
                    MonitorSnapshot finalSnap = monitor.GetLatestSnapshot() ?? s2;
                    ActionResult exportRes = ActionExecutor.ExportDiagnosticReport(finalSnap, db, tempReportDir);
                    write(string.Format("ExportDiagnosticReport: Success={0} | Message={1}",
                        exportRes != null && exportRes.Success,
                        exportRes != null ? exportRes.Message : "(nulo)"));

                    if (exportRes == null || !exportRes.Success)
                    {
                        write("FALLO: ExportDiagnosticReport no tuvo éxito.");
                        passed = false;
                    }
                    else
                    {
                        string[] mdFiles = Directory.GetFiles(tempReportDir, "*.md");
                        string[] csvFiles = Directory.GetFiles(tempReportDir, "*.csv");
                        write(string.Format("Archivos exportados: .md={0}, .csv={1}", mdFiles.Length, csvFiles.Length));
                        if (mdFiles.Length < 1 || csvFiles.Length < 1)
                        {
                            write("FALLO: Faltan archivos .md o .csv tras la exportación.");
                            passed = false;
                        }
                        else
                        {
                            long mdLen = new FileInfo(mdFiles[0]).Length;
                            long csvLen = new FileInfo(csvFiles[0]).Length;
                            write(string.Format("Tamaños verificados: {0} ({1} bytes), {2} ({3} bytes)",
                                Path.GetFileName(mdFiles[0]), mdLen,
                                Path.GetFileName(csvFiles[0]), csvLen));
                            if (mdLen == 0 || csvLen == 0)
                            {
                                write("FALLO: Uno de los reportes generados está vacío.");
                                passed = false;
                            }
                        }
                    }
                }

                // 5. Persistencia SettingsStore y BuildAutoStartCommand (sin tocar el Registro real)
                tempSettingsPath = Path.Combine(Path.GetTempPath(), "DiskWriteGuard_settings_test_" + Guid.NewGuid().ToString("N") + ".json");
                AppSettings toSave = new AppSettings();
                toSave.ProcessThresholdMbPerSec = 7.5;
                toSave.SustainedSeconds = 12;
                toSave.WindowMbThreshold5Min = 420.0;
                toSave.DriveThresholdMbPerSec = 30.0;
                toSave.AutoStartWithWindows = true;
                toSave.StartMinimizedToTray = true;
                toSave.ExtraWatchPaths.Add("C:\\Temp\\TestWatch");

                ActionResult saveRes = SettingsStore.Save(toSave, tempSettingsPath);
                if (saveRes == null || !saveRes.Success || !File.Exists(tempSettingsPath))
                {
                    write("FALLO: SettingsStore.Save no guardó el archivo temporal.");
                    passed = false;
                }
                else
                {
                    AppSettings loaded = SettingsStore.Load(tempSettingsPath);
                    bool okRoundtrip = loaded != null &&
                        Math.Abs(loaded.ProcessThresholdMbPerSec - 7.5) < 0.001 &&
                        loaded.SustainedSeconds == 12 &&
                        Math.Abs(loaded.DriveThresholdMbPerSec - 30.0) < 0.001 &&
                        loaded.AutoStartWithWindows &&
                        loaded.StartMinimizedToTray &&
                        loaded.ExtraWatchPaths != null &&
                        loaded.ExtraWatchPaths.Count == 1;
                    write(string.Format("SettingsStore Save/Load roundtrip: {0}", okRoundtrip ? "OK" : "FALLO"));
                    if (!okRoundtrip)
                    {
                        passed = false;
                    }
                }

                string sampleExe = "C:\\Apps\\DiskWriteGuard.exe";
                string cmdMin = ActionExecutor.BuildAutoStartCommand(sampleExe, true);
                string cmdNorm = ActionExecutor.BuildAutoStartCommand(sampleExe, false);
                bool cmdOk = string.Equals(cmdMin, "\"C:\\Apps\\DiskWriteGuard.exe\" --minimized", StringComparison.Ordinal) &&
                    string.Equals(cmdNorm, "\"C:\\Apps\\DiskWriteGuard.exe\"", StringComparison.Ordinal);
                write(string.Format("BuildAutoStartCommand: {0} | min='{1}' | normal='{2}'", cmdOk ? "OK" : "FALLO", cmdMin, cmdNorm));
                if (!cmdOk)
                {
                    passed = false;
                }

                // 6. Persistencia de historial IncidentLogger (en subcarpeta temporal de %TEMP%, sin tocar %APPDATA%)
                tempLogDir = Path.Combine(Path.GetTempPath(), "DiskWriteGuard_LogTest_" + Guid.NewGuid().ToString("N"));
                IncidentLogger testLogger = new IncidentLogger(tempLogDir);
                testLogger.LogAppEvent("SelfTest", "Prueba de registro persistente");

                CulpritRule nvidiaRule = db != null ? db.MatchProcess("NVIDIA Share", "", "C:\\Users\\Test\\AppData\\Local\\NVIDIA\\Temp") : null;
                WriteAlert sampleAlert = new WriteAlert();
                sampleAlert.Id = "selftest-alert-1";
                sampleAlert.TimestampUtc = DateTime.UtcNow;
                sampleAlert.Severity = AlertSeverity.Alto;
                sampleAlert.Title = "Prueba alerta NVIDIA Share";
                sampleAlert.Message = "Escritura sostenida sintética para validar alerts.jsonl.";
                sampleAlert.ProcessName = "NVIDIA Share";
                sampleAlert.Pid = 42420;
                sampleAlert.RateBytesPerSec = 28.5 * 1024.0 * 1024.0;
                sampleAlert.MatchedRule = nvidiaRule;
                sampleAlert.HotspotPath = "C:\\Users\\Test\\AppData\\Local\\NVIDIA\\Temp";
                testLogger.LogAlert(sampleAlert, 342L * 1024 * 1024);

                MonitorSnapshot summarySnap = new MonitorSnapshot();
                summarySnap.TimestampUtc = DateTime.UtcNow;
                summarySnap.DriveStats = new DriveWriteStats();
                summarySnap.DriveStats.TotalWriteBytesPerSec = 18.0 * 1024.0 * 1024.0;
                summarySnap.DriveStats.PeakWriteBytesPerSec = 28.5 * 1024.0 * 1024.0;
                summarySnap.DriveStats.ProjectedGbPerHour = 63.3;
                summarySnap.ActiveAlertCount = 1;
                List<ProcessWriteInfo> topWriters = new List<ProcessWriteInfo>();
                ProcessWriteInfo tw = new ProcessWriteInfo();
                tw.ProcessName = "NVIDIA Share";
                tw.SessionTotalWriteBytes = 42L * 1024 * 1024;
                topWriters.Add(tw);
                testLogger.LogPeriodicSummary(summarySnap, 42L * 1024 * 1024, topWriters);

                bool alertsExists = File.Exists(testLogger.AlertsFilePath) && new FileInfo(testLogger.AlertsFilePath).Length > 0;
                bool eventsExists = File.Exists(testLogger.CurrentEventsLogPath) && new FileInfo(testLogger.CurrentEventsLogPath).Length > 0;
                bool summaryExists = File.Exists(testLogger.CurrentSummaryCsvPath) && new FileInfo(testLogger.CurrentSummaryCsvPath).Length > 0;
                List<WriteAlert> reloadedAlerts = testLogger.LoadRecentAlerts(50, db);
                    bool reloadedOk = reloadedAlerts != null &&
                        reloadedAlerts.Count >= 1 &&
                        reloadedAlerts[0].MatchedRule != null &&
                        string.Equals(reloadedAlerts[0].MatchedRule.Id, "nvidia-instant-replay", StringComparison.OrdinalIgnoreCase);

                    bool loggerOk = alertsExists && eventsExists && summaryExists && reloadedOk;
                    write(string.Format("IncidentLogger: {0} | alerts.jsonl={1} | events.log={2} | summaries.csv={3} | reloadRule={4}",
                        loggerOk ? "OK" : "FALLO", alertsExists, eventsExists, summaryExists,
                        reloadedAlerts != null && reloadedAlerts.Count > 0 && reloadedAlerts[0].MatchedRule != null ? reloadedAlerts[0].MatchedRule.Id : "(null)"));
                    if (!loggerOk)
                    {
                        passed = false;
                    }

                    // 7. Migración anti-spam v1 -> v2 y procesos ignorados
                    string v1Path = Path.Combine(tempLogDir, "settings_v1.json");
                    string v1Json = "{\"ProcessThresholdMbPerSec\":5,\"SustainedSeconds\":8,\"WindowMbThreshold5Min\":250,\"DriveThresholdMbPerSec\":20,\"AlertCooldownSeconds\":45,\"AutoStartWithWindows\":true,\"EnableSoundAlert\":true,\"EnableTrayNotifications\":true,\"PollIntervalMs\":1000}";
                    File.WriteAllText(v1Path, v1Json, new UTF8Encoding(false));
                    AppSettings migrated = SettingsStore.Load(v1Path);
                    bool migOk = migrated != null &&
                        migrated.SettingsSchemaVersion == 2 &&
                        migrated.SustainedSeconds == 120 &&
                        Math.Abs(migrated.WindowMbThreshold5Min - 1500.0) < 0.001 &&
                        migrated.AlertCooldownSeconds == 600 &&
                        migrated.NotifyOnlyHighAndCritical &&
                        migrated.AutoStartWithWindows &&
                        migrated.EnableSoundAlert &&
                        migrated.IgnoredProcesses != null &&
                        ContainsIgnoreCase(migrated.IgnoredProcesses, "steam") &&
                        ContainsIgnoreCase(migrated.IgnoredProcesses, "Antigravity");
                    write(string.Format("Migración settings v1->v2: {0} | schema={1} | sustained={2}s | win15={3}MB | cooldown={4}s | autoStart={5} | sound={6}",
                        migOk ? "OK" : "FALLO",
                        migrated != null ? migrated.SettingsSchemaVersion : 0,
                        migrated != null ? migrated.SustainedSeconds : 0,
                        migrated != null ? migrated.WindowMbThreshold5Min : 0,
                        migrated != null ? migrated.AlertCooldownSeconds : 0,
                        migrated != null && migrated.AutoStartWithWindows,
                        migrated != null && migrated.EnableSoundAlert));
                    if (!migOk)
                    {
                        passed = false;
                    }

                    using (DiskMonitorService igMon = new DiskMonitorService(db, new AppSettings()))
                    {
                        bool igSteam = igMon.IsProcessIgnored("steam.exe");
                        bool igAgy = igMon.IsProcessIgnored("Antigravity");
                        bool igNvidia = igMon.IsProcessIgnored("NVIDIA Share");
                        igMon.SetProcessIgnored("TestCustomProc", true);
                        bool igAdded = igMon.IsProcessIgnored("TestCustomProc.exe");
                        igMon.SetProcessIgnored("TestCustomProc", false);
                        bool igRemoved = !igMon.IsProcessIgnored("TestCustomProc");
                        bool igOk = igSteam && igAgy && !igNvidia && igAdded && igRemoved;
                        write(string.Format("Procesos ignorados: {0} | steam.exe={1} | Antigravity={2} | NVIDIA Share={3} | toggle={4}",
                            igOk ? "OK" : "FALLO", igSteam, igAgy, igNvidia, igAdded && igRemoved));
                        if (!igOk)
                        {
                            passed = false;
                        }
                    }

                write(passed ? "=== RESULTADO: PASS (todas las pruebas superadas) ===" : "=== RESULTADO: FAIL (revisa los errores anteriores) ===");
            }
            catch (Exception ex)
            {
                passed = false;
                write("EXCEPCIÓN NO CONTROLADA: " + ex.ToString());
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempLogDir) && Directory.Exists(tempLogDir))
                {
                    try
                    {
                        Directory.Delete(tempLogDir, true);
                    }
                    catch
                    {
                        // Ignorar limpieza temporal
                    }
                }

                if (!string.IsNullOrEmpty(tempSettingsPath) && File.Exists(tempSettingsPath))
                {
                    try
                    {
                        File.Delete(tempSettingsPath);
                    }
                    catch
                    {
                        // Ignorar limpieza temporal
                    }
                }

                if (!string.IsNullOrEmpty(tempReportDir) && Directory.Exists(tempReportDir))
                {
                    try
                    {
                        Directory.Delete(tempReportDir, true);
                    }
                    catch
                    {
                        // Ignorar limpieza temporal
                    }
                }

                try
                {
                    string parent = Path.GetDirectoryName(logPath);
                    if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }
                    File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(false));
                }
                catch
                {
                    // Si no se puede escribir en el log, continuar con exit code
                }
            }

            return passed ? 0 : 1;
        }

        private static bool ContainsIgnoreCase(List<string> list, string target)
        {
            if (list == null || string.IsNullOrEmpty(target))
            {
                return false;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], target, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string[] ToArray(HashSet<string> set)
        {
            string[] arr = new string[set.Count];
            set.CopyTo(arr);
            Array.Sort(arr, StringComparer.OrdinalIgnoreCase);
            return arr;
        }

        private static int CaptureScreenshot(string outputPath, bool demoMode)
        {
            try
            {
                string fullPath = Path.GetFullPath(outputPath);
                string parent = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                CulpritDatabase db = CulpritDatabase.LoadDefault(baseDir);
                AppSettings settings = new AppSettings();
                using (DiskMonitorService monitor = new DiskMonitorService(db, settings))
                {
                    if (!demoMode)
                    {
                        try
                        {
                            monitor.PollOnce();
                            Thread.Sleep(300);
                            monitor.PollOnce();
                        }
                        catch
                        {
                            // Ignorar si algún contador no está disponible
                        }
                    }

                    using (MainForm form = new MainForm(db, monitor, settings, demoMode))
                    {
                        form.StartPosition = FormStartPosition.Manual;
                        form.Location = new Point(40, 40);
                        form.Size = new Size(1260, 886);
                        form.Show();
                        Application.DoEvents();
                        form.PerformLayout();
                        form.Refresh();
                        Application.DoEvents();

                        using (Bitmap bmp = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                            bmp.Save(fullPath, ImageFormat.Png);
                        }

                        form.Close();
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                try
                {
                    string errLog = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "screenshot-error.log");
                    File.WriteAllText(errLog, ex.ToString(), new UTF8Encoding(false));
                }
                catch
                {
                    // Ignorar
                }
                return 1;
            }
        }
        private static int CaptureSettingsScreenshot(string outputPath, int tabIndex)
        {
            try
            {
                string fullPath = Path.GetFullPath(outputPath);
                string parent = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                AppSettings sample = new AppSettings();
                sample.AutoStartWithWindows = true;
                sample.StartMinimizedToTray = true;
                sample.EnablePersistentLogging = true;
                sample.SummaryLogIntervalMinutes = 15;
                sample.ExtraWatchPaths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NVIDIA\\Temp"));

                using (SettingsDialog dlg = new SettingsDialog(sample, tabIndex))
                {
                    dlg.StartPosition = FormStartPosition.Manual;
                    dlg.Location = new Point(120, 80);
                    dlg.Show();
                    Application.DoEvents();
                    dlg.PerformLayout();
                    dlg.Refresh();
                    Application.DoEvents();

                    using (Bitmap bmp = new Bitmap(dlg.Width, dlg.Height))
                    {
                        dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height));
                        bmp.Save(fullPath, ImageFormat.Png);
                    }

                    dlg.Close();
                }
                return 0;
            }
            catch (Exception ex)
            {
                try
                {
                    string errLog = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "screenshot-settings-error.log");
                    File.WriteAllText(errLog, ex.ToString(), new UTF8Encoding(false));
                }
                catch
                {
                    // Ignorar
                }
                return 1;
            }
        }
    }
}
