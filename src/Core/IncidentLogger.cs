using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace DiskWriteGuard.Core
{
    public class IncidentLogger
    {
        private const long MinSummaryBytesThreshold = 10L * 1024 * 1024;
        private const int MaxRetainedAlertLines = 500;
        private const double BytesPerMb = 1024.0 * 1024.0;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private sealed class AlertLogRecord
        {
            public string Id { get; set; }
            public string TimestampUtc { get; set; }
            public string Severity { get; set; }
            public string Title { get; set; }
            public string Message { get; set; }
            public string ProcessName { get; set; }
            public int Pid { get; set; }
            public double RateBytesPerSec { get; set; }
            public string RuleId { get; set; }
            public string RuleName { get; set; }
            public string Category { get; set; }
            public string HotspotPath { get; set; }
            public long SessionBytesAtAlert { get; set; }
        }

        private readonly object _fileLock = new object();
        private readonly string _logDirectory;

        public string LogDirectory
        {
            get { return _logDirectory; }
        }

        public string AlertsFilePath
        {
            get { return Path.Combine(_logDirectory, "alerts.jsonl"); }
        }

        public string CurrentEventsLogPath
        {
            get
            {
                string stamp = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                return Path.Combine(_logDirectory, string.Format("diskwriteguard-{0}.log", stamp));
            }
        }

        public string CurrentSummaryCsvPath
        {
            get
            {
                string stamp = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                return Path.Combine(_logDirectory, string.Format("summaries-{0}.csv", stamp));
            }
        }

        public static string GetDefaultLogDirectory()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "DiskWriteGuard", "logs");
        }

        public IncidentLogger(string logDirectory)
        {
            _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
                ? GetDefaultLogDirectory()
                : logDirectory.Trim();
        }

        public void EnsureDirectory()
        {
            try
            {
                if (!Directory.Exists(_logDirectory))
                {
                    Directory.CreateDirectory(_logDirectory);
                }
            }
            catch
            {
                // Nunca propagar fallos de E/S al monitor.
            }
        }

        public void LogAppEvent(string eventType, string details)
        {
            lock (_fileLock)
            {
                try
                {
                    EnsureDirectory();
                    string nowLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    string safeType = SanitizeSingleLine(eventType);
                    string safeDetails = SanitizeSingleLine(details);
                    string line = string.Format("[{0}] [{1}] {2}{3}", nowLocal, safeType, safeDetails, Environment.NewLine);
                    File.AppendAllText(CurrentEventsLogPath, line, Utf8NoBom);
                }
                catch
                {
                }
            }
        }

        public void LogAlert(WriteAlert alert, long sessionBytesAtAlert)
        {
            if (alert == null)
            {
                return;
            }

            lock (_fileLock)
            {
                try
                {
                    EnsureDirectory();

                    AlertLogRecord record = new AlertLogRecord();
                    record.Id = string.IsNullOrEmpty(alert.Id) ? Guid.NewGuid().ToString("N") : alert.Id;
                    record.TimestampUtc = alert.TimestampUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
                    record.Severity = alert.Severity.ToString();
                    record.Title = alert.Title ?? string.Empty;
                    record.Message = alert.Message ?? string.Empty;
                    record.ProcessName = alert.ProcessName ?? string.Empty;
                    record.Pid = alert.Pid;
                    record.RateBytesPerSec = alert.RateBytesPerSec;
                    record.RuleId = alert.MatchedRule != null ? (alert.MatchedRule.Id ?? string.Empty) : string.Empty;
                    record.RuleName = alert.MatchedRule != null ? (alert.MatchedRule.Name ?? string.Empty) : string.Empty;
                    record.Category = alert.MatchedRule != null ? (alert.MatchedRule.Category ?? string.Empty) : string.Empty;
                    record.HotspotPath = alert.HotspotPath ?? string.Empty;
                    record.SessionBytesAtAlert = sessionBytesAtAlert;

                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    serializer.MaxJsonLength = 2 * 1024 * 1024;
                    string jsonLine = serializer.Serialize(record).Replace("\r", " ").Replace("\n", " ");
                    File.AppendAllText(AlertsFilePath, jsonLine + Environment.NewLine, Utf8NoBom);

                    string nowLocal = alert.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    string eventLine = string.Format(
                        CultureInfo.InvariantCulture,
                        "[{0}] [ALERTA:{1}] {2} (PID {3}, {4:0.00} MB/s) - {5}{6}",
                        nowLocal,
                        alert.Severity,
                        SanitizeSingleLine(alert.ProcessName),
                        alert.Pid,
                        alert.RateBytesPerSec / BytesPerMb,
                        SanitizeSingleLine(alert.Message),
                        Environment.NewLine);
                    File.AppendAllText(CurrentEventsLogPath, eventLine, Utf8NoBom);
                }
                catch
                {
                }
            }
        }

        public void LogPeriodicSummary(MonitorSnapshot snapshot, long intervalDriveBytes, List<ProcessWriteInfo> topWriters)
        {
            bool hasActiveAlerts = snapshot != null && snapshot.ActiveAlertCount > 0;
            if (intervalDriveBytes < MinSummaryBytesThreshold && !hasActiveAlerts)
            {
                return;
            }

            lock (_fileLock)
            {
                try
                {
                    EnsureDirectory();

                    DateTime nowLocal = DateTime.Now;
                    string stamp = nowLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    DriveWriteStats drive = (snapshot != null && snapshot.DriveStats != null)
                        ? snapshot.DriveStats
                        : new DriveWriteStats();

                    double intervalMb = intervalDriveBytes / BytesPerMb;
                    double rateMb = drive.TotalWriteBytesPerSec / BytesPerMb;
                    double peakMb = drive.PeakWriteBytesPerSec / BytesPerMb;
                    double projectedGbH = drive.ProjectedGbPerHour;
                    int activeAlerts = snapshot != null ? snapshot.ActiveAlertCount : 0;

                    string p1 = string.Empty;
                    double p1Mb = 0.0;
                    string p2 = string.Empty;
                    double p2Mb = 0.0;
                    string p3 = string.Empty;
                    double p3Mb = 0.0;

                    if (topWriters != null)
                    {
                        if (topWriters.Count > 0 && topWriters[0] != null)
                        {
                            p1 = topWriters[0].ProcessName ?? string.Empty;
                            p1Mb = topWriters[0].SessionTotalWriteBytes / BytesPerMb;
                        }
                        if (topWriters.Count > 1 && topWriters[1] != null)
                        {
                            p2 = topWriters[1].ProcessName ?? string.Empty;
                            p2Mb = topWriters[1].SessionTotalWriteBytes / BytesPerMb;
                        }
                        if (topWriters.Count > 2 && topWriters[2] != null)
                        {
                            p3 = topWriters[2].ProcessName ?? string.Empty;
                            p3Mb = topWriters[2].SessionTotalWriteBytes / BytesPerMb;
                        }
                    }

                    string csvPath = CurrentSummaryCsvPath;
                    bool needsHeader = true;
                    if (File.Exists(csvPath))
                    {
                        try
                        {
                            FileInfo fi = new FileInfo(csvPath);
                            needsHeader = fi.Length == 0;
                        }
                        catch
                        {
                            needsHeader = false;
                        }
                    }

                    StringBuilder csvBuilder = new StringBuilder();
                    if (needsHeader)
                    {
                        csvBuilder.AppendLine("TimestampLocal,DriveWriteMbTotal,DriveRateMbPerSec,DrivePeakMbPerSec,ProjectedGbPerHour,ActiveAlerts,TopProcess1,TopProcess1Mb,TopProcess2,TopProcess2Mb,TopProcess3,TopProcess3Mb");
                    }
                    csvBuilder.AppendLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "{0},{1:0.000},{2:0.000},{3:0.000},{4:0.000},{5},{6},{7:0.000},{8},{9:0.000},{10},{11:0.000}",
                        stamp,
                        intervalMb,
                        rateMb,
                        peakMb,
                        projectedGbH,
                        activeAlerts,
                        EscapeCsv(p1),
                        p1Mb,
                        EscapeCsv(p2),
                        p2Mb,
                        EscapeCsv(p3),
                        p3Mb));
                    File.AppendAllText(csvPath, csvBuilder.ToString(), Utf8NoBom);

                    string topSummary = string.IsNullOrEmpty(p1)
                        ? "sin proceso líder"
                        : string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.0} MB)", p1, p1Mb);
                    string logLine = string.Format(
                        CultureInfo.InvariantCulture,
                        "[{0}] [RESUMEN] Intervalo={1:0.0} MB, Tasa={2:0.00} MB/s, Pico={3:0.00} MB/s, Proy={4:0.0} GB/h, AlertasActivas={5}, Top={6}{7}",
                        stamp,
                        intervalMb,
                        rateMb,
                        peakMb,
                        projectedGbH,
                        activeAlerts,
                        topSummary,
                        Environment.NewLine);
                    File.AppendAllText(CurrentEventsLogPath, logLine, Utf8NoBom);
                }
                catch
                {
                }
            }
        }

        public List<WriteAlert> LoadRecentAlerts(int maxCount, CulpritDatabase db)
        {
            List<WriteAlert> result = new List<WriteAlert>();
            if (maxCount <= 0)
            {
                return result;
            }

            lock (_fileLock)
            {
                try
                {
                    string path = AlertsFilePath;
                    if (!File.Exists(path))
                    {
                        return result;
                    }

                    string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    serializer.MaxJsonLength = 2 * 1024 * 1024;

                    for (int i = 0; i < lines.Length; i++)
                    {
                        string raw = lines[i];
                        if (string.IsNullOrWhiteSpace(raw))
                        {
                            continue;
                        }

                        try
                        {
                            AlertLogRecord rec = serializer.Deserialize<AlertLogRecord>(raw);
                            if (rec == null)
                            {
                                continue;
                            }

                            WriteAlert alert = new WriteAlert();
                            alert.Id = string.IsNullOrEmpty(rec.Id) ? Guid.NewGuid().ToString("N") : rec.Id;

                            DateTime parsedUtc;
                            if (DateTime.TryParse(
                                rec.TimestampUtc,
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                                out parsedUtc))
                            {
                                alert.TimestampUtc = parsedUtc;
                            }
                            else
                            {
                                alert.TimestampUtc = DateTime.UtcNow;
                            }

                            AlertSeverity parsedSev;
                            if (Enum.TryParse<AlertSeverity>(rec.Severity, true, out parsedSev))
                            {
                                alert.Severity = parsedSev;
                            }
                            else
                            {
                                alert.Severity = AlertSeverity.Medio;
                            }

                            alert.Title = rec.Title ?? string.Empty;
                            alert.Message = rec.Message ?? string.Empty;
                            alert.ProcessName = rec.ProcessName ?? string.Empty;
                            alert.Pid = rec.Pid;
                            alert.RateBytesPerSec = rec.RateBytesPerSec;
                            alert.HotspotPath = rec.HotspotPath ?? string.Empty;
                            alert.MatchedRule = RehydrateRule(db, rec.RuleId, alert.ProcessName, alert.HotspotPath);

                            result.Add(alert);
                        }
                        catch
                        {
                            // Ignorar líneas corruptas individuales sin perder el resto del historial.
                        }
                    }

                    result.Sort(delegate(WriteAlert a, WriteAlert b)
                    {
                        return b.TimestampUtc.CompareTo(a.TimestampUtc);
                    });

                    if (result.Count > maxCount)
                    {
                        result.RemoveRange(maxCount, result.Count - maxCount);
                    }
                }
                catch
                {
                    return new List<WriteAlert>();
                }
            }

            return result;
        }

        public ActionResult ClearAlertsHistory()
        {
            lock (_fileLock)
            {
                try
                {
                    string path = AlertsFilePath;
                    if (File.Exists(path))
                    {
                        File.WriteAllText(path, string.Empty, Utf8NoBom);
                    }
                    return new ActionResult(true, "Historial persistente de alertas vaciado correctamente.");
                }
                catch (Exception ex)
                {
                    return new ActionResult(false, string.Format("No se pudo vaciar alerts.jsonl: {0}", ex.Message));
                }
            }
        }

        public void PruneOldLogs(int retentionDays, long maxAlertsFileBytes)
        {
            lock (_fileLock)
            {
                try
                {
                    if (!Directory.Exists(_logDirectory))
                    {
                        return;
                    }

                    if (retentionDays > 0)
                    {
                        DateTime cutoffUtc = DateTime.UtcNow.AddDays(-retentionDays);
                        DeleteExpiredFiles("diskwriteguard-*.log", cutoffUtc);
                        DeleteExpiredFiles("summaries-*.csv", cutoffUtc);
                    }

                    if (maxAlertsFileBytes > 0)
                    {
                        string alertsPath = AlertsFilePath;
                        if (File.Exists(alertsPath))
                        {
                            FileInfo info = new FileInfo(alertsPath);
                            if (info.Length > maxAlertsFileBytes)
                            {
                                string[] lines = File.ReadAllLines(alertsPath, Encoding.UTF8);
                                int startIndex = lines.Length > MaxRetainedAlertLines
                                    ? lines.Length - MaxRetainedAlertLines
                                    : 0;
                                List<string> kept = new List<string>(lines.Length - startIndex);
                                for (int i = startIndex; i < lines.Length; i++)
                                {
                                    if (!string.IsNullOrWhiteSpace(lines[i]))
                                    {
                                        kept.Add(lines[i]);
                                    }
                                }

                                string tempPath = alertsPath + ".tmp";
                                File.WriteAllLines(tempPath, kept.ToArray(), Utf8NoBom);
                                File.Copy(tempPath, alertsPath, true);
                                try { File.Delete(tempPath); } catch { }
                            }
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private void DeleteExpiredFiles(string searchPattern, DateTime cutoffUtc)
        {
            try
            {
                string[] files = Directory.GetFiles(_logDirectory, searchPattern);
                for (int i = 0; i < files.Length; i++)
                {
                    try
                    {
                        FileInfo fi = new FileInfo(files[i]);
                        if (fi.LastWriteTimeUtc < cutoffUtc)
                        {
                            fi.Delete();
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        private static CulpritRule RehydrateRule(CulpritDatabase db, string ruleId, string processName, string hotspotPath)
        {
            if (db == null)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(ruleId) && db.Rules != null)
            {
                for (int i = 0; i < db.Rules.Count; i++)
                {
                    CulpritRule candidate = db.Rules[i];
                    if (candidate != null && string.Equals(candidate.Id, ruleId, StringComparison.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
            }

            return db.MatchProcess(processName, string.Empty, hotspotPath);
        }

        private static string SanitizeSingleLine(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            return value.Replace("\r", " ").Replace("\n", " ").Trim();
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
