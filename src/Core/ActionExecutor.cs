using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace DiskWriteGuard.Core
{
    public class ActionResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }

        public ActionResult()
        {
            Message = string.Empty;
        }

        public ActionResult(bool success, string message)
        {
            Success = success;
            Message = message ?? string.Empty;
        }
    }

    public static class ActionExecutor
    {
        private const string AutoStartRunKeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        private const string AutoStartValueName = "DiskWriteGuard";

        private static readonly HashSet<string> CriticalProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System",
            "Idle",
            "smss",
            "csrss",
            "wininit",
            "services",
            "lsass",
            "winlogon",
            "Registry",
            "Memory Compression"
        };

        public static ActionResult OpenProcessLocation(ProcessWriteInfo proc)
        {
            if (proc == null)
            {
                return new ActionResult(false, "No hay ningún proceso seleccionado.");
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(proc.ExePath) && File.Exists(proc.ExePath))
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = "explorer.exe";
                    psi.Arguments = string.Format("/select,\"{0}\"", proc.ExePath);
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    return new ActionResult(true, string.Format("Ubicación abierta: {0}", proc.ExePath));
                }

                if (!string.IsNullOrWhiteSpace(proc.ExePath))
                {
                    string dir = Path.GetDirectoryName(proc.ExePath);
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    {
                        return OpenFolder(dir);
                    }
                }

                if (!string.IsNullOrWhiteSpace(proc.ActiveHotspotPath) && Directory.Exists(proc.ActiveHotspotPath))
                {
                    return OpenFolder(proc.ActiveHotspotPath);
                }

                return new ActionResult(false, "No se pudo determinar la ubicación en disco para este proceso (puede ser protegido o sintético).");
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("Error al abrir la ubicación: {0}", ex.Message));
            }
        }

        public static ActionResult OpenFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return new ActionResult(false, "La ruta de la carpeta está vacía.");
            }

            try
            {
                string expanded = Environment.ExpandEnvironmentVariables(folderPath.Trim());
                if (!Directory.Exists(expanded))
                {
                    return new ActionResult(false, string.Format("La carpeta no existe actualmente: {0}", expanded));
                }

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "explorer.exe";
                psi.Arguments = string.Format("\"{0}\"", expanded);
                psi.UseShellExecute = true;
                Process.Start(psi);
                return new ActionResult(true, string.Format("Carpeta abierta: {0}", expanded));
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("No se pudo abrir la carpeta: {0}", ex.Message));
            }
        }

        public static ActionResult LowerProcessPriority(int pid)
        {
            if (pid <= 4)
            {
                return new ActionResult(false, "No está permitido modificar la prioridad de procesos críticos del kernel.");
            }

            try
            {
                using (Process proc = Process.GetProcessById(pid))
                {
                    if (IsCriticalProcessName(proc.ProcessName))
                    {
                        return new ActionResult(false, string.Format("Protegido: no se permite cambiar la prioridad del proceso crítico '{0}'.", proc.ProcessName));
                    }

                    proc.PriorityClass = ProcessPriorityClass.BelowNormal;
                    return new ActionResult(true, string.Format("Prioridad reducida a 'Por debajo de lo normal' para {0} (PID {1}).", proc.ProcessName, pid));
                }
            }
            catch (ArgumentException)
            {
                return new ActionResult(false, string.Format("El proceso con PID {0} ya no está en ejecución.", pid));
            }
            catch (Win32Exception ex)
            {
                return new ActionResult(false, string.Format("Acceso denegado al cambiar prioridad (ejecuta como administrador si es necesario): {0}", ex.Message));
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("Error al reducir prioridad: {0}", ex.Message));
            }
        }

        public static ActionResult TerminateProcessSafe(int pid, string processName)
        {
            if (pid <= 4)
            {
                return new ActionResult(false, "Protegido: no se permite finalizar procesos del kernel de Windows.");
            }

            if (IsCriticalProcessName(processName))
            {
                return new ActionResult(false, string.Format("Protegido: '{0}' es un proceso crítico de Windows y no se puede finalizar.", processName));
            }

            try
            {
                using (Process proc = Process.GetProcessById(pid))
                {
                    if (IsCriticalProcessName(proc.ProcessName))
                    {
                        return new ActionResult(false, string.Format("Protegido: '{0}' es un proceso crítico de Windows y no se puede finalizar.", proc.ProcessName));
                    }

                    string actualName = proc.ProcessName;
                    proc.Kill();
                    return new ActionResult(true, string.Format("Proceso finalizado: {0} (PID {1}).", actualName, pid));
                }
            }
            catch (ArgumentException)
            {
                return new ActionResult(false, string.Format("El proceso {0} (PID {1}) ya no está activo.", processName, pid));
            }
            catch (Win32Exception ex)
            {
                return new ActionResult(false, string.Format("No se pudo finalizar '{0}' (puede requerir permisos de administrador): {1}", processName, ex.Message));
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("Error al finalizar el proceso: {0}", ex.Message));
            }
        }

        public static ActionResult ControlWindowsService(string serviceName, bool stopOnly)
        {
            if (string.IsNullOrWhiteSpace(serviceName))
            {
                return new ActionResult(false, "No se especificó un nombre de servicio de Windows válido.");
            }

            string cleanService = serviceName.Trim();
            if (!IsSafeServiceName(cleanService))
            {
                return new ActionResult(false, string.Format("El nombre de servicio '{0}' contiene caracteres no permitidos.", cleanService));
            }

            string stopArgs = string.Format("stop \"{0}\"", cleanService);
            int stopExit;
            string stopOutput;
            bool ran = TryRunCommand("sc.exe", stopArgs, false, out stopExit, out stopOutput);

            if (!ran || stopExit == 5)
            {
                string elevatedArgs = stopOnly
                    ? stopArgs
                    : string.Format("/c sc stop \"{0}\" & sc config \"{0}\" start= demand", cleanService);
                string fileName = stopOnly ? "sc.exe" : "cmd.exe";
                return TryRunElevated(fileName, elevatedArgs, cleanService, stopOnly);
            }

            if (stopOnly)
            {
                if (stopExit == 0)
                {
                    return new ActionResult(true, string.Format("Servicio '{0}' detenido correctamente.", cleanService));
                }
                if (stopExit == 1062)
                {
                    return new ActionResult(true, string.Format("El servicio '{0}' ya se encontraba detenido.", cleanService));
                }
                return new ActionResult(false, string.Format("sc stop devolvió código {0}: {1}", stopExit, TrimOutput(stopOutput)));
            }

            int cfgExit;
            string cfgOutput;
            string cfgArgs = string.Format("config \"{0}\" start= demand", cleanService);
            bool cfgRan = TryRunCommand("sc.exe", cfgArgs, false, out cfgExit, out cfgOutput);
            if (!cfgRan || cfgExit == 5)
            {
                return TryRunElevated("cmd.exe", string.Format("/c sc stop \"{0}\" & sc config \"{0}\" start= demand", cleanService), cleanService, false);
            }

            if (cfgExit == 0)
            {
                return new ActionResult(true, string.Format("Servicio '{0}' detenido y configurado en inicio manual.", cleanService));
            }

            return new ActionResult(false, string.Format("Error al configurar '{0}' (código {1}): {2}", cleanService, cfgExit, TrimOutput(cfgOutput)));
        }

        public static string BuildAutoStartCommand(string exePath, bool startMinimized)
        {
            string cleanPath = (exePath ?? string.Empty).Trim().Trim('"');
            if (startMinimized)
            {
                return string.Format("\"{0}\" --minimized", cleanPath);
            }
            return string.Format("\"{0}\"", cleanPath);
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRunKeyPath, false))
                {
                    if (key == null)
                    {
                        return false;
                    }
                    object value = key.GetValue(AutoStartValueName);
                    string cmd = value as string;
                    return !string.IsNullOrWhiteSpace(cmd);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool IsAutoStartMinimized()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRunKeyPath, false))
                {
                    if (key == null)
                    {
                        return true;
                    }
                    object value = key.GetValue(AutoStartValueName);
                    string cmd = value as string;
                    if (string.IsNullOrWhiteSpace(cmd))
                    {
                        return true;
                    }
                    return cmd.IndexOf("--minimized", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                return true;
            }
        }

        public static ActionResult SetAutoStart(bool enable, bool startMinimized, string exePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AutoStartRunKeyPath))
                {
                    if (key == null)
                    {
                        return new ActionResult(false, "No se pudo abrir la clave de inicio automático del usuario en el Registro.");
                    }

                    if (enable)
                    {
                        string cleanPath = (exePath ?? string.Empty).Trim().Trim('"');
                        if (string.IsNullOrWhiteSpace(cleanPath))
                        {
                            return new ActionResult(false, "La ruta del ejecutable para el inicio automático está vacía.");
                        }

                        string cmd = BuildAutoStartCommand(cleanPath, startMinimized);
                        key.SetValue(AutoStartValueName, cmd, RegistryValueKind.String);
                        string modo = startMinimized ? "minimizado en la bandeja" : "en ventana normal";
                        return new ActionResult(true, string.Format("Inicio automático con Windows activado ({0}).", modo));
                    }

                    key.DeleteValue(AutoStartValueName, false);
                    return new ActionResult(true, "Inicio automático con Windows desactivado.");
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                return new ActionResult(false, string.Format("Acceso denegado al modificar el inicio automático: {0}", ex.Message));
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("Error al actualizar el inicio automático en el Registro: {0}", ex.Message));
            }
        }

        public static ActionResult LaunchResourceMonitor()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("resmon.exe");
                psi.UseShellExecute = true;
                Process.Start(psi);
                return new ActionResult(true, "Monitor de recursos (resmon.exe) iniciado.");
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("No se pudo abrir el Monitor de recursos: {0}", ex.Message));
            }
        }

        public static ActionResult LaunchServicesConsole()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("services.msc");
                psi.UseShellExecute = true;
                Process.Start(psi);
                return new ActionResult(true, "Consola de Servicios de Windows (services.msc) abierta.");
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("No se pudo abrir services.msc: {0}", ex.Message));
            }
        }

        public static ActionResult ExportDiagnosticReport(MonitorSnapshot snapshot, CulpritDatabase db, string outputDirectory)
        {
            try
            {
                string dir = outputDirectory;
                if (string.IsNullOrWhiteSpace(dir))
                {
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DiskWriteGuard_Reportes");
                }

                Directory.CreateDirectory(dir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string mdPath = Path.Combine(dir, string.Format("DiskWriteGuard_Reporte_{0}.md", stamp));
                string csvPath = Path.Combine(dir, string.Format("DiskWriteGuard_Procesos_{0}.csv", stamp));

                MonitorSnapshot snap = snapshot != null ? snapshot : new MonitorSnapshot();
                DriveWriteStats drive = snap.DriveStats != null ? snap.DriveStats : new DriveWriteStats();

                StringBuilder md = new StringBuilder();
                md.AppendLine("# Reporte de Diagnóstico DiskWriteGuard");
                md.AppendLine();
                md.AppendLine(string.Format("- **Fecha (local):** {0}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
                md.AppendLine(string.Format("- **Unidad monitoreada:** `{0}`", drive.DriveName));
                md.AppendLine(string.Format("- **Fuente de métricas de disco:** {0}", drive.UsingFallbackAggregation ? "Agregación de procesos (fallback)" : "PerformanceCounter LogicalDisk"));
                if (db != null)
                {
                    md.AppendLine(string.Format("- **Base de conocimiento:** {0} reglas ({1})", db.Rules.Count, db.LoadedFromPath));
                }
                md.AppendLine();
                md.AppendLine("## Resumen de Escritura y Desgaste SSD");
                md.AppendLine();
                md.AppendLine(string.Format("- **Tasa actual:** {0:0.00} MB/s", drive.TotalWriteBytesPerSec / (1024.0 * 1024.0)));
                md.AppendLine(string.Format("- **Pico de sesión:** {0:0.00} MB/s", drive.PeakWriteBytesPerSec / (1024.0 * 1024.0)));
                md.AppendLine(string.Format("- **IOPS de escritura:** {0:0.0}", drive.WriteOpsPerSec));
                md.AppendLine(string.Format("- **Escrito en sesión:** {0:0.00} MB", drive.SessionTotalWriteBytes / (1024.0 * 1024.0)));
                md.AppendLine(string.Format("- **Desgaste proyectado:** {0:0.00} GB/h ({1:0.000} TB/día)", drive.ProjectedGbPerHour, drive.ProjectedTbPerDay));
                md.AppendLine(string.Format("- **Espacio libre:** {0:0.00} GB / {1:0.00} GB", drive.FreeBytes / (1024.0 * 1024.0 * 1024.0), drive.TotalBytes / (1024.0 * 1024.0 * 1024.0)));
                md.AppendLine(string.Format("- **Alertas activas:** {0} | **Culpables conocidos activos:** {1}", snap.ActiveAlertCount, snap.KnownCulpritActiveCount));
                md.AppendLine();

                md.AppendLine("## Principales Procesos por Escritura");
                md.AppendLine();
                md.AppendLine("| Proceso | PID | Categoría | MB/s Actual | Pico MB/s | Sesión MB | IOPS | Estado |");
                md.AppendLine("|---|---:|---|---:|---:|---:|---:|---|");
                int maxRows = Math.Min(snap.Processes.Count, 30);
                for (int i = 0; i < maxRows; i++)
                {
                    ProcessWriteInfo p = snap.Processes[i];
                    string cat = p.MatchedRule != null ? p.MatchedRule.Category : "Desconocido";
                    string status = p.IsAlerting ? string.Format("Alerta ({0}s)", p.AlertDurationSeconds) : "Normal";
                    md.AppendLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "| {0} | {1} | {2} | {3:0.00} | {4:0.00} | {5:0.00} | {6:0.0} | {7} |",
                        EscapeMarkdownCell(p.ProcessName),
                        p.Pid,
                        EscapeMarkdownCell(cat),
                        p.WriteBytesPerSec / (1024.0 * 1024.0),
                        p.PeakWriteBytesPerSec / (1024.0 * 1024.0),
                        p.SessionTotalWriteBytes / (1024.0 * 1024.0),
                        p.WriteOpsPerSec,
                        EscapeMarkdownCell(status)));
                }
                if (maxRows == 0)
                {
                    md.AppendLine("| (Sin actividad registrada) | - | - | 0.00 | 0.00 | 0.00 | 0.0 | Normal |");
                }
                md.AppendLine();

                md.AppendLine("## Carpetas Calientes (Hotspots)");
                md.AppendLine();
                int maxHot = Math.Min(snap.Hotspots.Count, 20);
                if (maxHot == 0)
                {
                    md.AppendLine("No se han detectado ráfagas de escritura en las carpetas monitoreadas.");
                }
                else
                {
                    for (int i = 0; i < maxHot; i++)
                    {
                        FileHotspotInfo hs = snap.Hotspots[i];
                        md.AppendLine(string.Format(
                            "- `{0}` ({1}): **{2:0} eventos/min**, total {3}, último archivo `{4}`",
                            hs.FolderPath,
                            hs.Category,
                            hs.EventsPerMinute,
                            hs.EventCountTotal,
                            hs.LastFileName));
                    }
                }
                md.AppendLine();

                md.AppendLine("## Alertas Recientes");
                md.AppendLine();
                int maxAlerts = Math.Min(snap.RecentAlerts.Count, 25);
                if (maxAlerts == 0)
                {
                    md.AppendLine("No hay alertas registradas en la sesión.");
                }
                else
                {
                    for (int i = 0; i < maxAlerts; i++)
                    {
                        WriteAlert a = snap.RecentAlerts[i];
                        md.AppendLine(string.Format(
                            "- **[{0}] {1:HH:mm:ss} — {2}**: {3}",
                            a.Severity,
                            a.TimestampUtc.ToLocalTime(),
                            a.Title,
                            a.Message));
                    }
                }

                File.WriteAllText(mdPath, md.ToString(), new UTF8Encoding(true));

                StringBuilder csv = new StringBuilder();
                csv.AppendLine("PID,Proceso,Categoria,ReglaId,MB_s_Actual,Pico_MB_s,Promedio_1Min_MB_s,Sesion_MB,IOPS,Alerta,Duracion_Alerta_Seg,Ruta_Ejecutable,Hotspot");
                for (int i = 0; i < snap.Processes.Count; i++)
                {
                    ProcessWriteInfo p = snap.Processes[i];
                    string cat = p.MatchedRule != null ? p.MatchedRule.Category : "Desconocido";
                    string ruleId = p.MatchedRule != null ? p.MatchedRule.Id : string.Empty;
                    csv.AppendLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3},{4:0.000},{5:0.000},{6:0.000},{7:0.000},{8:0.0},{9},{10},{11},{12}",
                        p.Pid,
                        EscapeCsv(p.ProcessName),
                        EscapeCsv(cat),
                        EscapeCsv(ruleId),
                        p.WriteBytesPerSec / (1024.0 * 1024.0),
                        p.PeakWriteBytesPerSec / (1024.0 * 1024.0),
                        p.Avg1MinBytesPerSec / (1024.0 * 1024.0),
                        p.SessionTotalWriteBytes / (1024.0 * 1024.0),
                        p.WriteOpsPerSec,
                        p.IsAlerting ? "SI" : "NO",
                        p.AlertDurationSeconds,
                        EscapeCsv(p.ExePath),
                        EscapeCsv(p.ActiveHotspotPath)));
                }

                File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(true));

                return new ActionResult(
                    true,
                    string.Format("Reporte exportado correctamente:\n- {0}\n- {1}", mdPath, csvPath));
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("Error al exportar el reporte de diagnóstico: {0}", ex.Message));
            }
        }

        private static bool IsCriticalProcessName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string clean = name.Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean.Substring(0, clean.Length - 4);
            }
            return CriticalProcessNames.Contains(clean);
        }

        private static bool IsSafeServiceName(string name)
        {
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool valid = char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-' || c == ' ';
                if (!valid)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool TryRunCommand(string fileName, string arguments, bool elevate, out int exitCode, out string output)
        {
            exitCode = -1;
            output = string.Empty;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = fileName;
                psi.Arguments = arguments;
                psi.CreateNoWindow = true;
                psi.UseShellExecute = elevate;
                psi.RedirectStandardOutput = !elevate;
                psi.RedirectStandardError = !elevate;
                if (elevate)
                {
                    psi.Verb = "runas";
                }

                using (Process p = Process.Start(psi))
                {
                    if (!elevate)
                    {
                        output = p.StandardOutput.ReadToEnd() + Environment.NewLine + p.StandardError.ReadToEnd();
                    }
                    if (p.WaitForExit(15000))
                    {
                        exitCode = p.ExitCode;
                        return true;
                    }
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        private static ActionResult TryRunElevated(string fileName, string arguments, string serviceName, bool stopOnly)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = fileName;
                psi.Arguments = arguments;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                using (Process p = Process.Start(psi))
                {
                    if (p != null)
                    {
                        p.WaitForExit(15000);
                    }
                }

                string msg = stopOnly
                    ? string.Format("Solicitud elevada enviada para detener el servicio '{0}'.", serviceName)
                    : string.Format("Solicitud elevada enviada para detener y poner en manual el servicio '{0}'.", serviceName);
                return new ActionResult(true, msg);
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                {
                    return new ActionResult(false, "Operación cancelada por el usuario en el aviso de elevación (UAC).");
                }
                return new ActionResult(false, string.Format("No se pudo ejecutar la acción elevada sobre '{0}': {1}", serviceName, ex.Message));
            }
            catch (Exception ex)
            {
                return new ActionResult(false, string.Format("Error al controlar el servicio '{0}': {1}", serviceName, ex.Message));
            }
        }

        private static string TrimOutput(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }
            return raw.Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static string EscapeMarkdownCell(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            return value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
        }

        private static string EscapeCsv(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "\"\"";
            }
            string escaped = value.Replace("\"", "\"\"");
            return string.Format("\"{0}\"", escaped);
        }
    }
}
