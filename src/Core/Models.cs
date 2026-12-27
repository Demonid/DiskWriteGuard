using System;
using System.Collections.Generic;

namespace DiskWriteGuard.Core
{
    public enum AlertSeverity
    {
        Info,
        Medio,
        Alto,
        Critico
    }

    public class CulpritRule
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Category { get; set; }
        public string Severity { get; set; }
        public List<string> ProcessNames { get; set; }
        public List<string> PathPatterns { get; set; }
        public string Summary { get; set; }
        public string TypicalRate { get; set; }
        public string RootCause { get; set; }
        public List<string> RemediationSteps { get; set; }
        public string ServiceName { get; set; }
        public string QuickActionHint { get; set; }
        public List<string> Sources { get; set; }

        public CulpritRule()
        {
            Id = string.Empty;
            Name = string.Empty;
            Category = string.Empty;
            Severity = "Medio";
            ProcessNames = new List<string>();
            PathPatterns = new List<string>();
            Summary = string.Empty;
            TypicalRate = string.Empty;
            RootCause = string.Empty;
            RemediationSteps = new List<string>();
            ServiceName = string.Empty;
            QuickActionHint = string.Empty;
            Sources = new List<string>();
        }
    }

    public class CulpritRuleFile
    {
        public string Version { get; set; }
        public string UpdatedAt { get; set; }
        public List<CulpritRule> Rules { get; set; }

        public CulpritRuleFile()
        {
            Version = "1.0";
            UpdatedAt = string.Empty;
            Rules = new List<CulpritRule>();
        }
    }

    public class ProcessWriteInfo
    {
        public int Pid { get; set; }
        public string ProcessName { get; set; }
        public string ExePath { get; set; }
        public double WriteBytesPerSec { get; set; }
        public double PeakWriteBytesPerSec { get; set; }
        public double Avg1MinBytesPerSec { get; set; }
        public long SessionTotalWriteBytes { get; set; }
        public double WriteOpsPerSec { get; set; }
        public DateTime LastUpdatedUtc { get; set; }
        public bool IsElevatedOrProtected { get; set; }
        public CulpritRule MatchedRule { get; set; }
        public string ActiveHotspotPath { get; set; }
        public bool IsAlerting { get; set; }
        public int AlertDurationSeconds { get; set; }
        public bool IsIgnored { get; set; }

        public ProcessWriteInfo()
        {
            ProcessName = string.Empty;
            ExePath = string.Empty;
            ActiveHotspotPath = string.Empty;
            LastUpdatedUtc = DateTime.UtcNow;
        }
    }

    public class DriveWriteStats
    {
        public string DriveName { get; set; }
        public double TotalWriteBytesPerSec { get; set; }
        public double PeakWriteBytesPerSec { get; set; }
        public double WriteOpsPerSec { get; set; }
        public long SessionTotalWriteBytes { get; set; }
        public double ProjectedGbPerHour { get; set; }
        public double ProjectedTbPerDay { get; set; }
        public long FreeBytes { get; set; }
        public long TotalBytes { get; set; }
        public bool UsingFallbackAggregation { get; set; }

        public DriveWriteStats()
        {
            DriveName = "C:\\";
        }
    }

    public class FileHotspotInfo
    {
        public string FolderPath { get; set; }
        public string Category { get; set; }
        public int EventCountTotal { get; set; }
        public double EventsPerMinute { get; set; }
        public string LastFileName { get; set; }
        public DateTime LastEventUtc { get; set; }
        public string MatchedRuleId { get; set; }

        public FileHotspotInfo()
        {
            FolderPath = string.Empty;
            Category = "Otros";
            LastFileName = string.Empty;
            MatchedRuleId = string.Empty;
            LastEventUtc = DateTime.UtcNow;
        }
    }

    public class WriteAlert
    {
        public string Id { get; set; }
        public DateTime TimestampUtc { get; set; }
        public AlertSeverity Severity { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
        public string ProcessName { get; set; }
        public int Pid { get; set; }
        public double RateBytesPerSec { get; set; }
        public CulpritRule MatchedRule { get; set; }
        public string HotspotPath { get; set; }

        public WriteAlert()
        {
            Id = string.Empty;
            TimestampUtc = DateTime.UtcNow;
            Severity = AlertSeverity.Info;
            Title = string.Empty;
            Message = string.Empty;
            ProcessName = string.Empty;
            HotspotPath = string.Empty;
        }
    }

    public class AppSettings
    {
        public double ProcessThresholdMbPerSec { get; set; }
        public int SustainedSeconds { get; set; }
        public double WindowMbThreshold5Min { get; set; }
        public double DriveThresholdMbPerSec { get; set; }
        public int AlertCooldownSeconds { get; set; }
        public bool EnableTrayNotifications { get; set; }
        public bool EnableSoundAlert { get; set; }
        public int PollIntervalMs { get; set; }
        public List<string> ExtraWatchPaths { get; set; }
        public bool AutoStartWithWindows { get; set; }
        public bool StartMinimizedToTray { get; set; }
        public bool EnablePersistentLogging { get; set; }
        public int SummaryLogIntervalMinutes { get; set; }
        public int MaxLogRetentionDays { get; set; }
        public int SettingsSchemaVersion { get; set; }
        public bool NotifyOnlyHighAndCritical { get; set; }
        public List<string> IgnoredProcesses { get; set; }

        public AppSettings()
        {
            ProcessThresholdMbPerSec = 8.0;
            SustainedSeconds = 120;
            WindowMbThreshold5Min = 1500.0;
            DriveThresholdMbPerSec = 50.0;
            AlertCooldownSeconds = 600;
            EnableTrayNotifications = true;
            EnableSoundAlert = false;
            PollIntervalMs = 1000;
            ExtraWatchPaths = new List<string>();
            AutoStartWithWindows = false;
            StartMinimizedToTray = true;
            EnablePersistentLogging = true;
            SummaryLogIntervalMinutes = 15;
            MaxLogRetentionDays = 30;
            SettingsSchemaVersion = 2;
            NotifyOnlyHighAndCritical = true;
            IgnoredProcesses = CreateDefaultIgnoredProcesses();
        }

        public static List<string> CreateDefaultIgnoredProcesses()
        {
            return new List<string>
            {
                "steam",
                "steamwebhelper",
                "EpicGamesLauncher",
                "Battle.net",
                "RiotClientServices",
                "RiotClientUx",
                "LeagueClient",
                "LeagueClientUx",
                "LeagueClientUxRender",
                "Antigravity",
                "Code",
                "devenv",
                "msiexec",
                "setup",
                "7z",
                "WinRAR",
                "robocopy",
                "obs64",
                "qbittorrent"
            };
        }

        public AppSettings Clone()
        {
            AppSettings copy = new AppSettings();
            copy.ProcessThresholdMbPerSec = ProcessThresholdMbPerSec;
            copy.SustainedSeconds = SustainedSeconds;
            copy.WindowMbThreshold5Min = WindowMbThreshold5Min;
            copy.DriveThresholdMbPerSec = DriveThresholdMbPerSec;
            copy.AlertCooldownSeconds = AlertCooldownSeconds;
            copy.EnableTrayNotifications = EnableTrayNotifications;
            copy.EnableSoundAlert = EnableSoundAlert;
            copy.PollIntervalMs = PollIntervalMs;
            copy.ExtraWatchPaths = ExtraWatchPaths != null ? new List<string>(ExtraWatchPaths) : new List<string>();
            copy.AutoStartWithWindows = AutoStartWithWindows;
            copy.StartMinimizedToTray = StartMinimizedToTray;
            copy.EnablePersistentLogging = EnablePersistentLogging;
            copy.SummaryLogIntervalMinutes = SummaryLogIntervalMinutes;
            copy.MaxLogRetentionDays = MaxLogRetentionDays;
            copy.SettingsSchemaVersion = SettingsSchemaVersion;
            copy.NotifyOnlyHighAndCritical = NotifyOnlyHighAndCritical;
            copy.IgnoredProcesses = IgnoredProcesses != null ? new List<string>(IgnoredProcesses) : new List<string>();
            return copy;
        }
    }

    public class MonitorSnapshot
    {
        public DateTime TimestampUtc { get; set; }
        public DriveWriteStats DriveStats { get; set; }
        public List<ProcessWriteInfo> Processes { get; set; }
        public List<FileHotspotInfo> Hotspots { get; set; }
        public List<WriteAlert> RecentAlerts { get; set; }
        public int ActiveAlertCount { get; set; }
        public int KnownCulpritActiveCount { get; set; }

        public MonitorSnapshot()
        {
            TimestampUtc = DateTime.UtcNow;
            DriveStats = new DriveWriteStats();
            Processes = new List<ProcessWriteInfo>();
            Hotspots = new List<FileHotspotInfo>();
            RecentAlerts = new List<WriteAlert>();
        }
    }
}
