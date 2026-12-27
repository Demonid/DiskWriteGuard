using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace DiskWriteGuard.Core
{
    public class DiskMonitorService : IDisposable
    {
        private const int MaxHistoryPoints = 120;
        private const int MaxRecentAlerts = 200;
        private const int MaxHotspotFolders = 250;
        private const double BytesPerMb = 1024.0 * 1024.0;
        private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;

        private sealed class TimedByteSample
        {
            public DateTime TimestampUtc;
            public long DeltaBytes;
        }

        private sealed class ProcessTrackState
        {
            public string Key;
            public int Pid;
            public string ProcessName;
            public string ExePath;
            public bool IsElevatedOrProtected;
            public ulong LastWriteBytes;
            public ulong LastWriteOps;
            public DateTime LastSampleUtc;
            public bool HasBaseline;
            public double PeakWriteBytesPerSec;
            public long SessionTotalWriteBytes;
            public Queue<TimedByteSample> Samples5Min;
            public DateTime? AboveThresholdSinceUtc;
            public DateTime? BelowThresholdSinceUtc;
            public DateTime? SlowBurnSinceUtc;
            public DateTime? BelowSlowBurnSinceUtc;
            public DateTime? ActiveSinceUtc;
            public DateTime? InactiveSinceUtc;
            public DateTime? LastSustainedAlertUtc;
            public DateTime? LastWindowAlertUtc;
            public DateTime? LastSlowBurnAlertUtc;
            public long LastWindowAlertSessionBytes;
            public CulpritRule CachedRule;
            public bool IsSynthetic;
            public double SyntheticRateBytesPerSec;
            public DateTime SyntheticExpiresUtc;
            public string SyntheticHotspotPath;

            public ProcessTrackState()
            {
                Key = string.Empty;
                ProcessName = string.Empty;
                ExePath = string.Empty;
                Samples5Min = new Queue<TimedByteSample>();
                SyntheticHotspotPath = string.Empty;
            }
        }

        private sealed class HotspotState
        {
            public string FolderPath;
            public string Category;
            public int EventCountTotal;
            public Queue<DateTime> RecentEvents;
            public string LastFileName;
            public DateTime LastEventUtc;
            public string MatchedRuleId;

            public HotspotState()
            {
                FolderPath = string.Empty;
                Category = "Otros";
                RecentEvents = new Queue<DateTime>();
                LastFileName = string.Empty;
                MatchedRuleId = string.Empty;
            }
        }

        private readonly object _sync = new object();
        private readonly CulpritDatabase _db;
        private readonly IncidentLogger _logger;
        private AppSettings _settings;

        private readonly Dictionary<string, ProcessTrackState> _processStates = new Dictionary<string, ProcessTrackState>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HotspotState> _hotspots = new Dictionary<string, HotspotState>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _intervalProcessBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly List<WriteAlert> _recentAlerts = new List<WriteAlert>();
        private readonly List<double> _driveHistoryMb = new List<double>();
        private readonly List<double> _topProcessHistoryMb = new List<double>();
        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();

        private readonly string _systemDriveRoot;
        private readonly string _systemDriveInstance;

        private PerformanceCounter _diskWriteBytesCounter;
        private PerformanceCounter _diskWritesPerSecCounter;
        private bool _usingFallbackCounters;
        private bool _countersInitialized;

        private double _drivePeakBytesPerSec;
        private long _driveSessionTotalBytes;
        private DateTime _lastDrivePollUtc;
        private DateTime _lastDriveInfoUtc;
        private DateTime _lastSummaryLogUtc;
        private DateTime? _lastDriveAlertUtc;
        private DateTime? _driveAboveThresholdSinceUtc;
        private DateTime? _driveBelowThresholdSinceUtc;
        private long _cachedFreeBytes;
        private long _cachedTotalBytes;
        private long _intervalDriveBytes;
        private int _unreadAlertCount;

        private MonitorSnapshot _latestSnapshot;
        private Thread _workerThread;
        private ManualResetEvent _stopEvent;
        private volatile bool _isRunning;
        private bool _disposed;
        private int _syntheticPidSeed = 48210;

        public event Action<MonitorSnapshot> SnapshotUpdated;
        public event Action<WriteAlert> AlertTriggered;

        public bool IsRunning
        {
            get { return _isRunning; }
        }

        public IncidentLogger Logger
        {
            get { return _logger; }
        }

        public int UnreadAlertCount
        {
            get
            {
                lock (_sync)
                {
                    return _unreadAlertCount;
                }
            }
        }

        public void MarkAlertsAsRead()
        {
            lock (_sync)
            {
                _unreadAlertCount = 0;
            }
        }

        public bool IsProcessIgnored(string processName)
        {
            lock (_sync)
            {
                return IsProcessIgnoredLocked(processName);
            }
        }

        public void SetProcessIgnored(string processName, bool ignored)
        {
            string normTarget = NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(normTarget))
            {
                return;
            }

            lock (_sync)
            {
                if (_settings.IgnoredProcesses == null)
                {
                    _settings.IgnoredProcesses = new List<string>();
                }

                bool found = false;
                for (int i = _settings.IgnoredProcesses.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(NormalizeProcessName(_settings.IgnoredProcesses[i]), normTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!ignored)
                        {
                            _settings.IgnoredProcesses.RemoveAt(i);
                        }
                        else
                        {
                            found = true;
                        }
                    }
                }

                if (ignored && !found)
                {
                    _settings.IgnoredProcesses.Add(normTarget);
                }

                foreach (KeyValuePair<string, ProcessTrackState> kv in _processStates)
                {
                    ProcessTrackState st = kv.Value;
                    if (string.Equals(NormalizeProcessName(st.ProcessName), normTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        ResetProcessAlertState(st);
                    }
                }

                if (_latestSnapshot != null && _latestSnapshot.Processes != null)
                {
                    int activeAlerts = 0;
                    for (int i = 0; i < _latestSnapshot.Processes.Count; i++)
                    {
                        ProcessWriteInfo info = _latestSnapshot.Processes[i];
                        if (string.Equals(NormalizeProcessName(info.ProcessName), normTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            info.IsIgnored = ignored;
                            if (ignored)
                            {
                                info.IsAlerting = false;
                                info.AlertDurationSeconds = 0;
                            }
                        }
                        if (info.IsAlerting && !info.IsIgnored)
                        {
                            activeAlerts++;
                        }
                    }
                    _latestSnapshot.ActiveAlertCount = activeAlerts;
                }
            }
        }

        public void ClearRecentAlerts(bool clearPersisted)
        {
            lock (_sync)
            {
                _recentAlerts.Clear();
                _unreadAlertCount = 0;
                if (_latestSnapshot != null)
                {
                    _latestSnapshot.RecentAlerts = new List<WriteAlert>();
                }
            }

            if (clearPersisted && _logger != null)
            {
                _logger.ClearAlertsHistory();
            }
        }

        public DiskMonitorService(CulpritDatabase db, AppSettings settings)
            : this(db, settings, null)
        {
        }

        public DiskMonitorService(CulpritDatabase db, AppSettings settings, IncidentLogger logger)
        {
            _db = db != null ? db : CulpritDatabase.LoadDefault(AppDomain.CurrentDomain.BaseDirectory);
            _settings = settings != null ? settings.Clone() : new AppSettings();
            _logger = logger;
            _lastSummaryLogUtc = DateTime.UtcNow;

            string root = "C:\\";
            try
            {
                string detected = Path.GetPathRoot(Environment.SystemDirectory);
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    root = detected;
                }
            }
            catch
            {
                root = "C:\\";
            }

            _systemDriveRoot = root;
            _systemDriveInstance = root.TrimEnd('\\');
            if (string.IsNullOrEmpty(_systemDriveInstance))
            {
                _systemDriveInstance = "C:";
            }

            _stopEvent = new ManualResetEvent(false);

            if (_logger != null && _settings.EnablePersistentLogging)
            {
                List<WriteAlert> historical = _logger.LoadRecentAlerts(MaxRecentAlerts, _db);
                if (historical != null && historical.Count > 0)
                {
                    _recentAlerts.AddRange(historical);
                }
            }

            _unreadAlertCount = 0;
            _latestSnapshot = CreateEmptySnapshot();
            _latestSnapshot.RecentAlerts = new List<WriteAlert>(_recentAlerts);
            RefreshDriveCapacity(true);
        }

        public void Start()
        {
            bool started = false;
            bool shouldLog = false;
            string driveRoot = _systemDriveRoot;
            int pollMs = 1000;

            lock (_sync)
            {
                if (_disposed || _isRunning)
                {
                    return;
                }

                _stopEvent.Reset();
                InitializeWatchersLocked();
                _isRunning = true;
                started = true;
                shouldLog = _logger != null && _settings.EnablePersistentLogging;
                pollMs = _settings.PollIntervalMs;

                _workerThread = new Thread(MonitorLoop);
                _workerThread.IsBackground = true;
                _workerThread.Name = "DiskWriteGuard.MonitorLoop";
                _workerThread.Start();
            }

            if (started && shouldLog)
            {
                _logger.LogAppEvent(
                    "MonitorIniciado",
                    string.Format("Monitoreo activo sobre {0} (intervalo {1} ms).", driveRoot, pollMs));
            }
        }

        public void Stop()
        {
            Thread threadToJoin = null;
            bool shouldLog = false;
            lock (_sync)
            {
                if (!_isRunning)
                {
                    return;
                }

                _isRunning = false;
                _stopEvent.Set();
                threadToJoin = _workerThread;
                _workerThread = null;
                shouldLog = _logger != null && _settings.EnablePersistentLogging;
            }

            if (threadToJoin != null && threadToJoin != Thread.CurrentThread)
            {
                try
                {
                    threadToJoin.Join(2500);
                }
                catch
                {
                    // Ignorar si el hilo ya terminó.
                }
            }

            lock (_sync)
            {
                DisposeWatchersLocked();
            }

            if (shouldLog)
            {
                _logger.LogAppEvent("MonitorDetenido", "Monitoreo pausado o detenido.");
            }
        }

        public void UpdateSettings(AppSettings settings)
        {
            if (settings == null)
            {
                return;
            }

            lock (_sync)
            {
                _settings = settings.Clone();
                if (_isRunning)
                {
                    DisposeWatchersLocked();
                    InitializeWatchersLocked();
                }
            }
        }

        public MonitorSnapshot GetLatestSnapshot()
        {
            lock (_sync)
            {
                return _latestSnapshot;
            }
        }

        public List<double> GetDriveHistoryMbPerSec()
        {
            lock (_sync)
            {
                return new List<double>(_driveHistoryMb);
            }
        }

        public List<double> GetTopProcessHistoryMbPerSec()
        {
            lock (_sync)
            {
                return new List<double>(_topProcessHistoryMb);
            }
        }

        public void ResetSessionCounters()
        {
            lock (_sync)
            {
                _drivePeakBytesPerSec = 0;
                _driveSessionTotalBytes = 0;
                _intervalDriveBytes = 0;
                _intervalProcessBytes.Clear();
                _lastSummaryLogUtc = DateTime.UtcNow;
                _unreadAlertCount = 0;
                _lastDriveAlertUtc = null;
                _driveAboveThresholdSinceUtc = null;
                _driveBelowThresholdSinceUtc = null;
                _driveHistoryMb.Clear();
                _topProcessHistoryMb.Clear();
                _recentAlerts.Clear();
                _hotspots.Clear();

                List<string> syntheticKeys = new List<string>();
                foreach (KeyValuePair<string, ProcessTrackState> kv in _processStates)
                {
                    if (kv.Value.IsSynthetic)
                    {
                        syntheticKeys.Add(kv.Key);
                        continue;
                    }
                    kv.Value.PeakWriteBytesPerSec = 0;
                    kv.Value.SessionTotalWriteBytes = 0;
                    kv.Value.Samples5Min.Clear();
                    ResetProcessAlertState(kv.Value);
                }

                for (int i = 0; i < syntheticKeys.Count; i++)
                {
                    _processStates.Remove(syntheticKeys[i]);
                }

                _latestSnapshot = CreateEmptySnapshot();
            }
        }

        public WriteAlert TriggerSyntheticAlert(string processName, double mbPerSec, string hotspotPath)
        {
            string safeName = string.IsNullOrWhiteSpace(processName) ? "NVIDIA Share" : processName.Trim();
            double safeMb = mbPerSec > 0.1 ? mbPerSec : 24.5;
            double rateBytes = safeMb * BytesPerMb;
            string safeHotspot = string.IsNullOrWhiteSpace(hotspotPath)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NVIDIA", "Temp")
                : hotspotPath.Trim();

            WriteAlert alert;
            MonitorSnapshot snapshot;
            Action<WriteAlert> alertHandler;
            Action<MonitorSnapshot> snapHandler;

            lock (_sync)
            {
                DateTime now = DateTime.UtcNow;
                int pid = _syntheticPidSeed++;
                if (_syntheticPidSeed > 59000)
                {
                    _syntheticPidSeed = 48210;
                }

                CulpritRule matched = _db.MatchProcess(safeName, string.Empty, safeHotspot);
                string key = string.Format("SYN|{0}", safeName);

                ProcessTrackState state;
                if (!_processStates.TryGetValue(key, out state))
                {
                    state = new ProcessTrackState();
                    state.Key = key;
                    state.Pid = pid;
                    state.ProcessName = safeName;
                    state.IsSynthetic = true;
                    _processStates[key] = state;
                }

                state.ProcessName = safeName;
                state.CachedRule = matched;
                state.SyntheticRateBytesPerSec = rateBytes;
                state.SyntheticHotspotPath = safeHotspot;
                state.SyntheticExpiresUtc = now.AddMinutes(3);
                state.PeakWriteBytesPerSec = Math.Max(state.PeakWriteBytesPerSec, rateBytes);
                state.SessionTotalWriteBytes += (long)(rateBytes * 12.0);
                state.LastSampleUtc = now;
                state.HasBaseline = true;
                state.AboveThresholdSinceUtc = now.AddSeconds(-Math.Max(_settings.SustainedSeconds, 14));
                state.Samples5Min.Enqueue(new TimedByteSample
                {
                    TimestampUtc = now,
                    DeltaBytes = (long)(rateBytes * 12.0)
                });
                PruneSamples5Min(state.Samples5Min, now);
                if (matched != null && matched.Category == "NVIDIA")
                {
                    state.ExePath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        "NVIDIA Corporation",
                        safeName + ".exe");
                }
                else
                {
                    state.ExePath = string.Empty;
                }

                RecordHotspotLocked(safeHotspot, "temp_buffer.tmp", now, true);

                AlertSeverity sev = DetermineSeverity(safeMb, _settings.ProcessThresholdMbPerSec);
                alert = new WriteAlert();
                alert.Id = Guid.NewGuid().ToString("N");
                alert.TimestampUtc = now;
                alert.Severity = sev;
                alert.ProcessName = safeName;
                alert.Pid = state.Pid;
                alert.RateBytesPerSec = rateBytes;
                alert.MatchedRule = matched;
                alert.HotspotPath = safeHotspot;
                if (matched != null)
                {
                    alert.Title = string.Format("Escritura crítica detectada: {0}", matched.Name);
                }
                else
                {
                    alert.Title = string.Format("Alerta de escritura sostenida: {0}", safeName);
                }
                alert.Message = string.Format(
                    "Simulación/diagnóstico: {0} (PID {1}) mantiene {2:0.0} MB/s ({3:0.0} GB/h proyectados) en {4}.",
                    safeName,
                    state.Pid,
                    safeMb,
                    (rateBytes * 3600.0) / BytesPerGb,
                    safeHotspot);

                AddAlertLocked(alert);

                if (_driveHistoryMb.Count < 16)
                {
                    double[] seed = new double[] { 1.4, 1.8, 2.1, 1.6, 2.4, 3.0, 2.7, 3.8, 5.2, 9.4, 14.8, 19.6 };
                    for (int i = 0; i < seed.Length; i++)
                    {
                        double val = Math.Min(safeMb * 0.9, seed[i]);
                        PushHistoryLocked(_driveHistoryMb, val);
                        PushHistoryLocked(_topProcessHistoryMb, Math.Max(0.2, val * 0.72));
                    }
                }

                double driveMb = Math.Max(safeMb * 1.12, _latestSnapshot.DriveStats.TotalWriteBytesPerSec / BytesPerMb);
                PushHistoryLocked(_driveHistoryMb, driveMb);
                PushHistoryLocked(_topProcessHistoryMb, safeMb);

                _drivePeakBytesPerSec = Math.Max(_drivePeakBytesPerSec, driveMb * BytesPerMb);
                _driveSessionTotalBytes += (long)(rateBytes * 12.0);

                snapshot = BuildSnapshotLocked(now, driveMb * BytesPerMb, Math.Max(18.0, safeMb * 4.5), _usingFallbackCounters, new List<WriteAlert>());
                _latestSnapshot = snapshot;

                alertHandler = AlertTriggered;
                snapHandler = SnapshotUpdated;
            }

            if (alertHandler != null)
            {
                try { alertHandler(alert); } catch { }
            }
            if (snapHandler != null)
            {
                try { snapHandler(snapshot); } catch { }
            }

            return alert;
        }

        public MonitorSnapshot PollOnce()
        {
            List<WriteAlert> newAlerts = new List<WriteAlert>();
            MonitorSnapshot snapshot;
            Action<WriteAlert> alertHandler;
            Action<MonitorSnapshot> snapHandler;
            bool shouldLog = false;
            long sessionBytesForAlert = 0;
            bool shouldWriteSummary = false;
            long summaryIntervalBytes = 0;
            List<ProcessWriteInfo> summaryTopWriters = null;

            lock (_sync)
            {
                DateTime now = DateTime.UtcNow;
                double elapsedGlobal = _lastDrivePollUtc == DateTime.MinValue
                    ? 1.0
                    : Math.Max(0.1, (now - _lastDrivePollUtc).TotalSeconds);
                _lastDrivePollUtc = now;

                EnsureCountersInitializedLocked();
                RefreshDriveCapacity(false);

                double aggregateWriteBytesPerSec = 0;
                double aggregateOpsPerSec = 0;
                long aggregateDeltaBytes = 0;
                double ignoredWriteBytesPerSec = 0;

                SampleProcessesLocked(
                    now,
                    newAlerts,
                    out aggregateWriteBytesPerSec,
                    out aggregateOpsPerSec,
                    out aggregateDeltaBytes,
                    out ignoredWriteBytesPerSec);

                double driveBytesPerSec = aggregateWriteBytesPerSec;
                double driveOpsPerSec = aggregateOpsPerSec;
                bool fallback = true;

                if (!_usingFallbackCounters && _diskWriteBytesCounter != null)
                {
                    try
                    {
                        double counterBytes = Math.Max(0.0, _diskWriteBytesCounter.NextValue());
                        double counterOps = _diskWritesPerSecCounter != null
                            ? Math.Max(0.0, _diskWritesPerSecCounter.NextValue())
                            : aggregateOpsPerSec;

                        driveBytesPerSec = counterBytes;
                        driveOpsPerSec = counterOps;
                        fallback = false;

                        if (counterBytes <= 0.0 && aggregateWriteBytesPerSec > 0.0)
                        {
                            // Algunas lecturas iniciales del contador devuelven 0 antes de estabilizarse.
                            driveBytesPerSec = aggregateWriteBytesPerSec;
                            driveOpsPerSec = Math.Max(counterOps, aggregateOpsPerSec);
                        }
                    }
                    catch
                    {
                        _usingFallbackCounters = true;
                        DisposeCountersLocked();
                        driveBytesPerSec = aggregateWriteBytesPerSec;
                        driveOpsPerSec = aggregateOpsPerSec;
                        fallback = true;
                    }
                }

                // Incluir procesos sintéticos activos en el total del disco para demos consistentes.
                double syntheticBytesPerSec = 0;
                foreach (KeyValuePair<string, ProcessTrackState> kv in _processStates)
                {
                    if (kv.Value.IsSynthetic && kv.Value.SyntheticExpiresUtc > now)
                    {
                        syntheticBytesPerSec += kv.Value.SyntheticRateBytesPerSec;
                    }
                }
                if (syntheticBytesPerSec > 0)
                {
                    driveBytesPerSec = Math.Max(driveBytesPerSec, aggregateWriteBytesPerSec);
                }

                long sessionDelta = fallback
                    ? aggregateDeltaBytes
                    : Math.Max(aggregateDeltaBytes, (long)(driveBytesPerSec * Math.Min(elapsedGlobal, 5.0)));

                if (sessionDelta > 0)
                {
                    _driveSessionTotalBytes += sessionDelta;
                    if (syntheticBytesPerSec <= 0)
                    {
                        _intervalDriveBytes += sessionDelta;
                    }
                }

                if (driveBytesPerSec > _drivePeakBytesPerSec)
                {
                    _drivePeakBytesPerSec = driveBytesPerSec;
                }

                double driveMbPerSec = driveBytesPerSec / BytesPerMb;
                double effectiveDriveMbPerSec = Math.Max(0.0, (driveBytesPerSec - ignoredWriteBytesPerSec) / BytesPerMb);

                UpdateSustainedTimer(
                    effectiveDriveMbPerSec >= _settings.DriveThresholdMbPerSec,
                    now,
                    5.0,
                    ref _driveAboveThresholdSinceUtc,
                    ref _driveBelowThresholdSinceUtc);

                if (_driveAboveThresholdSinceUtc.HasValue)
                {
                    double driveSustained = (now - _driveAboveThresholdSinceUtc.Value).TotalSeconds;
                    if (driveSustained >= _settings.SustainedSeconds &&
                        CanEmitAlert(_lastDriveAlertUtc, now, _settings.AlertCooldownSeconds))
                    {
                        _lastDriveAlertUtc = now;
                        WriteAlert driveAlert = new WriteAlert();
                        driveAlert.Id = Guid.NewGuid().ToString("N");
                        driveAlert.TimestampUtc = now;
                        driveAlert.Severity = effectiveDriveMbPerSec >= _settings.DriveThresholdMbPerSec * 2.0
                            ? AlertSeverity.Critico
                            : AlertSeverity.Alto;
                        driveAlert.ProcessName = string.Format("Disco {0}", _systemDriveInstance);
                        driveAlert.Pid = 0;
                        driveAlert.RateBytesPerSec = effectiveDriveMbPerSec * BytesPerMb;
                        driveAlert.Title = string.Format("Escritura sostenida en disco {0}", _systemDriveInstance);
                        driveAlert.Message = string.Format(
                            "La unidad {0} mantiene {1:0.0} MB/s efectivos (total {2:0.0} MB/s, {3:0.0} GB/h proyectados) durante {4:0}s (umbral: {5:0.0} MB/s).",
                            _systemDriveInstance,
                            effectiveDriveMbPerSec,
                            driveMbPerSec,
                            (driveBytesPerSec * 3600.0) / BytesPerGb,
                            driveSustained,
                            _settings.DriveThresholdMbPerSec);
                        AddAlertLocked(driveAlert);
                        newAlerts.Add(driveAlert);
                    }
                }

                if (newAlerts.Count > 0)
                {
                    _unreadAlertCount += newAlerts.Count;
                }

                shouldLog = _logger != null && _settings.EnablePersistentLogging;
                sessionBytesForAlert = _driveSessionTotalBytes;

                snapshot = BuildSnapshotLocked(now, driveBytesPerSec, driveOpsPerSec, fallback, newAlerts);
                _latestSnapshot = snapshot;

                int intervalMinutes = Math.Max(5, _settings.SummaryLogIntervalMinutes);
                if ((now - _lastSummaryLogUtc).TotalMinutes >= intervalMinutes)
                {
                    summaryIntervalBytes = _intervalDriveBytes;
                    summaryTopWriters = BuildIntervalTopWritersLocked(5);
                    _intervalDriveBytes = 0;
                    _intervalProcessBytes.Clear();
                    _lastSummaryLogUtc = now;
                    shouldWriteSummary = shouldLog;
                }

                double topProcMb = snapshot.Processes.Count > 0 ? snapshot.Processes[0].WriteBytesPerSec / BytesPerMb : 0.0;
                PushHistoryLocked(_driveHistoryMb, driveMbPerSec);
                PushHistoryLocked(_topProcessHistoryMb, topProcMb);

                alertHandler = AlertTriggered;
                snapHandler = SnapshotUpdated;
            }

            if (shouldLog)
            {
                for (int i = 0; i < newAlerts.Count; i++)
                {
                    _logger.LogAlert(newAlerts[i], sessionBytesForAlert);
                }
            }

            if (shouldWriteSummary)
            {
                _logger.LogPeriodicSummary(snapshot, summaryIntervalBytes, summaryTopWriters);
            }

            if (alertHandler != null)
            {
                for (int i = 0; i < newAlerts.Count; i++)
                {
                    try { alertHandler(newAlerts[i]); } catch { }
                }
            }

            if (snapHandler != null)
            {
                try { snapHandler(snapshot); } catch { }
            }

            return snapshot;
        }

        private void MonitorLoop()
        {
            while (_isRunning)
            {
                try
                {
                    PollOnce();
                }
                catch
                {
                    // El bucle de monitoreo debe mantenerse vivo ante errores puntuales de E/S o acceso.
                }

                int delayMs;
                lock (_sync)
                {
                    delayMs = Math.Max(250, _settings.PollIntervalMs);
                }

                if (_stopEvent.WaitOne(delayMs))
                {
                    break;
                }
            }
        }

        private void SampleProcessesLocked(
            DateTime now,
            List<WriteAlert> newAlerts,
            out double totalBytesPerSec,
            out double totalOpsPerSec,
            out long totalDeltaBytes,
            out double ignoredBytesPerSec)
        {
            totalBytesPerSec = 0;
            totalOpsPerSec = 0;
            totalDeltaBytes = 0;
            ignoredBytesPerSec = 0;

            HashSet<string> seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch
            {
                processes = new Process[0];
            }

            for (int i = 0; i < processes.Length; i++)
            {
                Process proc = processes[i];
                try
                {
                    int pid = proc.Id;
                    string procName = proc.ProcessName ?? string.Empty;
                    string key = BuildProcessKey(proc, pid, procName);
                    seenKeys.Add(key);

                    NativeInterop.IO_COUNTERS counters;
                    string exePath;
                    bool isProtected;
                    bool ok = NativeInterop.TryGetProcessIoAndPath(pid, out counters, out exePath, out isProtected);

                    ProcessTrackState state;
                    if (!_processStates.TryGetValue(key, out state))
                    {
                        state = new ProcessTrackState();
                        state.Key = key;
                        state.Pid = pid;
                        state.ProcessName = procName;
                        state.ExePath = exePath;
                        state.IsElevatedOrProtected = isProtected;
                        state.CachedRule = _db.MatchProcess(procName, exePath, string.Empty);
                        _processStates[key] = state;
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(exePath))
                        {
                            state.ExePath = exePath;
                        }
                        state.IsElevatedOrProtected = isProtected;
                        if (state.CachedRule == null)
                        {
                            state.CachedRule = _db.MatchProcess(procName, state.ExePath, string.Empty);
                        }
                    }

                    if (!ok)
                    {
                        continue;
                    }

                    if (!state.HasBaseline)
                    {
                        state.LastWriteBytes = counters.WriteTransferCount;
                        state.LastWriteOps = counters.WriteOperationCount;
                        state.LastSampleUtc = now;
                        state.HasBaseline = true;
                        continue;
                    }

                    double dt = Math.Max(0.1, (now - state.LastSampleUtc).TotalSeconds);
                    ulong deltaBytesRaw = counters.WriteTransferCount >= state.LastWriteBytes
                        ? counters.WriteTransferCount - state.LastWriteBytes
                        : 0;
                    ulong deltaOpsRaw = counters.WriteOperationCount >= state.LastWriteOps
                        ? counters.WriteOperationCount - state.LastWriteOps
                        : 0;

                    state.LastWriteBytes = counters.WriteTransferCount;
                    state.LastWriteOps = counters.WriteOperationCount;
                    state.LastSampleUtc = now;

                    long deltaBytes = deltaBytesRaw > (ulong)long.MaxValue ? long.MaxValue : (long)deltaBytesRaw;
                    double bytesPerSec = deltaBytes / dt;
                    double opsPerSec = deltaOpsRaw / dt;

                    state.SessionTotalWriteBytes += deltaBytes;
                    if (deltaBytes > 0 && !string.IsNullOrEmpty(procName))
                    {
                        long existingIntervalBytes;
                        if (_intervalProcessBytes.TryGetValue(procName, out existingIntervalBytes))
                        {
                            _intervalProcessBytes[procName] = existingIntervalBytes + deltaBytes;
                        }
                        else
                        {
                            _intervalProcessBytes[procName] = deltaBytes;
                        }
                    }
                    if (bytesPerSec > state.PeakWriteBytesPerSec)
                    {
                        state.PeakWriteBytesPerSec = bytesPerSec;
                    }

                    state.Samples5Min.Enqueue(new TimedByteSample
                    {
                        TimestampUtc = now,
                        DeltaBytes = deltaBytes
                    });
                    PruneSamples5Min(state.Samples5Min, now);

                    totalBytesPerSec += bytesPerSec;
                    totalOpsPerSec += opsPerSec;
                    totalDeltaBytes += deltaBytes;

                    if (IsProcessIgnoredLocked(state.ProcessName))
                    {
                        ignoredBytesPerSec += bytesPerSec;
                        ResetProcessAlertState(state);
                    }
                    else
                    {
                        EvaluateProcessAlertsLocked(state, bytesPerSec, now, newAlerts);
                    }
                }
                catch
                {
                    // El proceso puede haberse cerrado o denegar acceso durante el recorrido.
                }
                finally
                {
                    try { proc.Dispose(); } catch { }
                }
            }

            List<string> staleKeys = new List<string>();
            foreach (KeyValuePair<string, ProcessTrackState> kv in _processStates)
            {
                ProcessTrackState st = kv.Value;
                if (st.IsSynthetic)
                {
                    if (st.SyntheticExpiresUtc <= now)
                    {
                        staleKeys.Add(kv.Key);
                    }
                    else
                    {
                        totalBytesPerSec += st.SyntheticRateBytesPerSec;
                        totalOpsPerSec += Math.Max(12.0, (st.SyntheticRateBytesPerSec / BytesPerMb) * 3.5);
                        PruneSamples5Min(st.Samples5Min, now);
                    }
                    continue;
                }

                if (!seenKeys.Contains(kv.Key))
                {
                    staleKeys.Add(kv.Key);
                }
            }

            for (int i = 0; i < staleKeys.Count; i++)
            {
                _processStates.Remove(staleKeys[i]);
            }
        }

        private void EvaluateProcessAlertsLocked(ProcessTrackState state, double bytesPerSec, DateTime now, List<WriteAlert> newAlerts)
        {
            if (IsProcessIgnoredLocked(state.ProcessName))
            {
                ResetProcessAlertState(state);
                return;
            }

            double mbPerSec = bytesPerSec / BytesPerMb;
            bool alertedThisTick = false;

            // Seguimiento de actividad continua (>= 0.5 MB/s) para descartar ráfagas breves en volumen 15 min.
            UpdateSustainedTimer(
                mbPerSec >= 0.5,
                now,
                10.0,
                ref state.ActiveSinceUtc,
                ref state.InactiveSinceUtc);

            // 1) Alerta sostenida por tasa (tolerando micro-caídas <= 5 s).
            UpdateSustainedTimer(
                mbPerSec >= _settings.ProcessThresholdMbPerSec,
                now,
                5.0,
                ref state.AboveThresholdSinceUtc,
                ref state.BelowThresholdSinceUtc);

            if (state.AboveThresholdSinceUtc.HasValue)
            {
                double sustained = (now - state.AboveThresholdSinceUtc.Value).TotalSeconds;
                if (sustained >= _settings.SustainedSeconds &&
                    CanEmitAlert(state.LastSustainedAlertUtc, now, _settings.AlertCooldownSeconds))
                {
                    state.LastSustainedAlertUtc = now;
                    string hotspot = FindHotspotForProcessLocked(state);
                    CulpritRule matched = _db.MatchProcess(state.ProcessName, state.ExePath, hotspot);
                    state.CachedRule = matched;

                    AlertSeverity sev = mbPerSec >= Math.Max(30.0, _settings.ProcessThresholdMbPerSec * 2.5)
                        ? AlertSeverity.Critico
                        : AlertSeverity.Alto;

                    WriteAlert alert = new WriteAlert();
                    alert.Id = Guid.NewGuid().ToString("N");
                    alert.TimestampUtc = now;
                    alert.Severity = sev;
                    alert.ProcessName = state.ProcessName;
                    alert.Pid = state.Pid;
                    alert.RateBytesPerSec = bytesPerSec;
                    alert.MatchedRule = matched;
                    alert.HotspotPath = hotspot;
                    alert.Title = matched != null
                        ? string.Format("Alerta sostenida: {0}", matched.Name)
                        : string.Format("Escritura sostenida: {0}", state.ProcessName);
                    alert.Message = string.Format(
                        "{0} (PID {1}) mantiene {2:0.0} MB/s durante {3:0}s (umbral: {4:0.0} MB/s).",
                        state.ProcessName,
                        state.Pid,
                        mbPerSec,
                        sustained,
                        _settings.ProcessThresholdMbPerSec);
                    AddAlertLocked(alert);
                    newAlerts.Add(alert);
                    alertedThisTick = true;
                }
            }

            // 2) Alerta por volumen acumulado en ventana móvil de 15 minutos.
            double window15Mb = SumQueueBytes(state.Samples5Min) / BytesPerMb;
            long deltaSinceLastWindowAlert = state.SessionTotalWriteBytes - state.LastWindowAlertSessionBytes;
            double activeSeconds = state.ActiveSinceUtc.HasValue
                ? (now - state.ActiveSinceUtc.Value).TotalSeconds
                : 0.0;

            if (!alertedThisTick &&
                mbPerSec >= 0.5 &&
                window15Mb >= _settings.WindowMbThreshold5Min &&
                deltaSinceLastWindowAlert >= (long)(_settings.WindowMbThreshold5Min * BytesPerMb) &&
                activeSeconds >= 60.0 &&
                CanEmitAlert(state.LastWindowAlertUtc, now, Math.Max(300, _settings.AlertCooldownSeconds)))
            {
                state.LastWindowAlertUtc = now;
                state.LastWindowAlertSessionBytes = state.SessionTotalWriteBytes;
                string hotspot = FindHotspotForProcessLocked(state);
                CulpritRule matched = _db.MatchProcess(state.ProcessName, state.ExePath, hotspot);
                state.CachedRule = matched;

                WriteAlert alert = new WriteAlert();
                alert.Id = Guid.NewGuid().ToString("N");
                alert.TimestampUtc = now;
                alert.Severity = window15Mb >= _settings.WindowMbThreshold5Min * 2.0
                    ? AlertSeverity.Critico
                    : AlertSeverity.Alto;
                alert.ProcessName = state.ProcessName;
                alert.Pid = state.Pid;
                alert.RateBytesPerSec = bytesPerSec;
                alert.MatchedRule = matched;
                alert.HotspotPath = hotspot;
                alert.Title = string.Format("Alto volumen en 15 min: {0}", state.ProcessName);
                alert.Message = string.Format(
                    "{0} (PID {1}) acumuló {2:0.0} MB en 15 min y sigue escribiendo a {3:0.0} MB/s (umbral: {4:0.0} MB).",
                    state.ProcessName,
                    state.Pid,
                    window15Mb,
                    mbPerSec,
                    _settings.WindowMbThreshold5Min);
                AddAlertLocked(alert);
                newAlerts.Add(alert);
                alertedThisTick = true;
            }

            // 3) Detector de fuga lenta en culpables conocidos (NVIDIA/Windows, severidad regla Alto/Critico).
            CulpritRule knownRule = state.CachedRule;
            bool isEligibleSlowBurnCulprit = false;
            if (knownRule != null)
            {
                bool catMatch = string.Equals(knownRule.Category, "NVIDIA", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(knownRule.Category, "Windows", StringComparison.OrdinalIgnoreCase);
                bool sevMatch = string.Equals(knownRule.Severity, "Critico", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(knownRule.Severity, "Alto", StringComparison.OrdinalIgnoreCase);
                isEligibleSlowBurnCulprit = catMatch && sevMatch;
            }

            if (isEligibleSlowBurnCulprit)
            {
                UpdateSustainedTimer(
                    mbPerSec >= 2.0,
                    now,
                    5.0,
                    ref state.SlowBurnSinceUtc,
                    ref state.BelowSlowBurnSinceUtc);

                if (!alertedThisTick && state.SlowBurnSinceUtc.HasValue)
                {
                    int slowBurnRequired = Math.Max(180, _settings.SustainedSeconds);
                    double slowBurnElapsed = (now - state.SlowBurnSinceUtc.Value).TotalSeconds;
                    if (slowBurnElapsed >= slowBurnRequired &&
                        CanEmitAlert(state.LastSlowBurnAlertUtc, now, _settings.AlertCooldownSeconds))
                    {
                        state.LastSlowBurnAlertUtc = now;
                        string hotspot = FindHotspotForProcessLocked(state);

                        WriteAlert alert = new WriteAlert();
                        alert.Id = Guid.NewGuid().ToString("N");
                        alert.TimestampUtc = now;
                        alert.Severity = AlertSeverity.Alto;
                        alert.ProcessName = state.ProcessName;
                        alert.Pid = state.Pid;
                        alert.RateBytesPerSec = bytesPerSec;
                        alert.MatchedRule = knownRule;
                        alert.HotspotPath = hotspot;
                        alert.Title = string.Format("Fuga sostenida detectada: {0}", knownRule.Name);
                        alert.Message = string.Format(
                            "{0} (PID {1}) mantiene {2:0.0} MB/s continuos durante {3:0}s ({4:0.0} GB/h proyectados).",
                            state.ProcessName,
                            state.Pid,
                            mbPerSec,
                            slowBurnElapsed,
                            (bytesPerSec * 3600.0) / BytesPerGb);
                        AddAlertLocked(alert);
                        newAlerts.Add(alert);
                    }
                }
            }
            else
            {
                state.SlowBurnSinceUtc = null;
                state.BelowSlowBurnSinceUtc = null;
            }
        }

        private MonitorSnapshot BuildSnapshotLocked(
            DateTime now,
            double driveBytesPerSec,
            double driveOpsPerSec,
            bool usingFallback,
            List<WriteAlert> newAlerts)
        {
            MonitorSnapshot snapshot = new MonitorSnapshot();
            snapshot.TimestampUtc = now;

            double projectedGbPerHour = (driveBytesPerSec * 3600.0) / BytesPerGb;
            double projectedTbPerDay = (projectedGbPerHour * 24.0) / 1024.0;

            snapshot.DriveStats = new DriveWriteStats
            {
                DriveName = _systemDriveRoot,
                TotalWriteBytesPerSec = driveBytesPerSec,
                PeakWriteBytesPerSec = _drivePeakBytesPerSec,
                WriteOpsPerSec = driveOpsPerSec,
                SessionTotalWriteBytes = _driveSessionTotalBytes,
                ProjectedGbPerHour = projectedGbPerHour,
                ProjectedTbPerDay = projectedTbPerDay,
                FreeBytes = _cachedFreeBytes,
                TotalBytes = _cachedTotalBytes,
                UsingFallbackAggregation = usingFallback
            };

            List<ProcessWriteInfo> procList = new List<ProcessWriteInfo>();
            int activeAlerts = 0;
            int knownCulpritsActive = 0;

            foreach (KeyValuePair<string, ProcessTrackState> kv in _processStates)
            {
                ProcessTrackState st = kv.Value;
                double currentRate = st.IsSynthetic
                    ? st.SyntheticRateBytesPerSec
                    : ComputeRecentRateBytesPerSec(st.Samples5Min, now, 3.0);
                double avg1Min = st.IsSynthetic
                    ? st.SyntheticRateBytesPerSec * 0.92
                    : ComputeAverage1MinBytesPerSec(st.Samples5Min, now);
                double opsPerSec = st.IsSynthetic
                    ? Math.Max(12.0, (st.SyntheticRateBytesPerSec / BytesPerMb) * 3.5)
                    : (currentRate > 0 ? Math.Max(1.0, currentRate / 65536.0) : 0.0);

                if (!st.IsSynthetic && currentRate <= 0 && st.SessionTotalWriteBytes <= 0 && st.CachedRule == null)
                {
                    continue;
                }

                string hotspot = st.IsSynthetic ? st.SyntheticHotspotPath : FindHotspotForProcessLocked(st);
                CulpritRule rule = st.CachedRule;
                if (rule == null)
                {
                    rule = _db.MatchProcess(st.ProcessName, st.ExePath, hotspot);
                    st.CachedRule = rule;
                }

                bool isIgnored = !st.IsSynthetic && IsProcessIgnoredLocked(st.ProcessName);
                int alertSec = 0;
                bool isAlerting = false;
                if (!isIgnored)
                {
                    if (st.AboveThresholdSinceUtc.HasValue)
                    {
                        alertSec = (int)Math.Max(0, (now - st.AboveThresholdSinceUtc.Value).TotalSeconds);
                        if (alertSec >= _settings.SustainedSeconds || st.IsSynthetic)
                        {
                            isAlerting = true;
                        }
                    }

                    if (!isAlerting && st.SlowBurnSinceUtc.HasValue)
                    {
                        int slowSec = (int)Math.Max(0, (now - st.SlowBurnSinceUtc.Value).TotalSeconds);
                        if (slowSec >= Math.Max(180, _settings.SustainedSeconds))
                        {
                            isAlerting = true;
                            alertSec = Math.Max(alertSec, slowSec);
                        }
                    }

                    if (isAlerting)
                    {
                        activeAlerts++;
                    }
                }

                if (rule != null && !isIgnored && (currentRate > 16384.0 || isAlerting || st.IsSynthetic))
                {
                    knownCulpritsActive++;
                }

                ProcessWriteInfo info = new ProcessWriteInfo();
                info.Pid = st.Pid;
                info.ProcessName = st.ProcessName;
                info.ExePath = st.ExePath;
                info.WriteBytesPerSec = currentRate;
                info.PeakWriteBytesPerSec = st.PeakWriteBytesPerSec;
                info.Avg1MinBytesPerSec = avg1Min;
                info.SessionTotalWriteBytes = st.SessionTotalWriteBytes;
                info.WriteOpsPerSec = opsPerSec;
                info.LastUpdatedUtc = st.LastSampleUtc;
                info.IsElevatedOrProtected = st.IsElevatedOrProtected;
                info.MatchedRule = rule;
                info.ActiveHotspotPath = hotspot;
                info.IsAlerting = isAlerting;
                info.AlertDurationSeconds = alertSec;
                info.IsIgnored = isIgnored;
                procList.Add(info);
            }

            procList.Sort(delegate(ProcessWriteInfo a, ProcessWriteInfo b)
            {
                int cmpAlert = b.IsAlerting.CompareTo(a.IsAlerting);
                if (cmpAlert != 0)
                {
                    return cmpAlert;
                }
                int cmpRate = b.WriteBytesPerSec.CompareTo(a.WriteBytesPerSec);
                if (cmpRate != 0)
                {
                    return cmpRate;
                }
                int cmpTotal = b.SessionTotalWriteBytes.CompareTo(a.SessionTotalWriteBytes);
                if (cmpTotal != 0)
                {
                    return cmpTotal;
                }
                return string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
            });

            if (procList.Count > 150)
            {
                procList.RemoveRange(150, procList.Count - 150);
            }

            snapshot.Processes = procList;
            snapshot.Hotspots = BuildHotspotListLocked(now);
            snapshot.RecentAlerts = new List<WriteAlert>(_recentAlerts);
            snapshot.ActiveAlertCount = activeAlerts;
            snapshot.KnownCulpritActiveCount = knownCulpritsActive;
            return snapshot;
        }

        private List<FileHotspotInfo> BuildHotspotListLocked(DateTime now)
        {
            List<FileHotspotInfo> list = new List<FileHotspotInfo>();
            DateTime cutoff = now.AddSeconds(-60);

            foreach (KeyValuePair<string, HotspotState> kv in _hotspots)
            {
                HotspotState hs = kv.Value;
                while (hs.RecentEvents.Count > 0 && hs.RecentEvents.Peek() < cutoff)
                {
                    hs.RecentEvents.Dequeue();
                }

                FileHotspotInfo item = new FileHotspotInfo();
                item.FolderPath = hs.FolderPath;
                item.Category = hs.Category;
                item.EventCountTotal = hs.EventCountTotal;
                item.EventsPerMinute = hs.RecentEvents.Count;
                item.LastFileName = hs.LastFileName;
                item.LastEventUtc = hs.LastEventUtc;
                item.MatchedRuleId = hs.MatchedRuleId;
                list.Add(item);
            }

            list.Sort(delegate(FileHotspotInfo a, FileHotspotInfo b)
            {
                int cmpEpm = b.EventsPerMinute.CompareTo(a.EventsPerMinute);
                if (cmpEpm != 0)
                {
                    return cmpEpm;
                }
                int cmpTotal = b.EventCountTotal.CompareTo(a.EventCountTotal);
                if (cmpTotal != 0)
                {
                    return cmpTotal;
                }
                return b.LastEventUtc.CompareTo(a.LastEventUtc);
            });

            return list;
        }

        private string FindHotspotForProcessLocked(ProcessTrackState state)
        {
            if (state == null)
            {
                return string.Empty;
            }
            if (state.IsSynthetic && !string.IsNullOrEmpty(state.SyntheticHotspotPath))
            {
                return state.SyntheticHotspotPath;
            }

            string ruleId = state.CachedRule != null ? state.CachedRule.Id : string.Empty;
            HotspotState best = null;

            foreach (KeyValuePair<string, HotspotState> kv in _hotspots)
            {
                HotspotState hs = kv.Value;
                bool matches = false;
                if (!string.IsNullOrEmpty(ruleId) && string.Equals(hs.MatchedRuleId, ruleId, StringComparison.OrdinalIgnoreCase))
                {
                    matches = true;
                }
                else if (!string.IsNullOrEmpty(state.ProcessName) &&
                         state.ProcessName.Length >= 4 &&
                         hs.FolderPath.IndexOf(state.ProcessName, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    matches = true;
                }

                if (!matches)
                {
                    continue;
                }

                if (best == null || hs.LastEventUtc > best.LastEventUtc)
                {
                    best = hs;
                }
            }

            return best != null ? best.FolderPath : string.Empty;
        }

        private void EnsureCountersInitializedLocked()
        {
            if (_countersInitialized)
            {
                return;
            }

            _countersInitialized = true;
            try
            {
                _diskWriteBytesCounter = new PerformanceCounter("LogicalDisk", "Disk Write Bytes/sec", _systemDriveInstance, true);
                _diskWritesPerSecCounter = new PerformanceCounter("LogicalDisk", "Disk Writes/sec", _systemDriveInstance, true);
                _diskWriteBytesCounter.NextValue();
                _diskWritesPerSecCounter.NextValue();
                _usingFallbackCounters = false;
            }
            catch
            {
                _usingFallbackCounters = true;
                DisposeCountersLocked();
            }
        }

        private void DisposeCountersLocked()
        {
            if (_diskWriteBytesCounter != null)
            {
                try { _diskWriteBytesCounter.Dispose(); } catch { }
                _diskWriteBytesCounter = null;
            }
            if (_diskWritesPerSecCounter != null)
            {
                try { _diskWritesPerSecCounter.Dispose(); } catch { }
                _diskWritesPerSecCounter = null;
            }
        }

        private void RefreshDriveCapacity(bool force)
        {
            DateTime now = DateTime.UtcNow;
            if (!force && (now - _lastDriveInfoUtc).TotalSeconds < 15.0)
            {
                return;
            }

            _lastDriveInfoUtc = now;
            try
            {
                DriveInfo info = new DriveInfo(_systemDriveRoot);
                if (info.IsReady)
                {
                    _cachedFreeBytes = info.AvailableFreeSpace;
                    _cachedTotalBytes = info.TotalSize;
                }
            }
            catch
            {
                // Ignorar si la unidad no expone métricas de espacio.
            }
        }

        private void InitializeWatchersLocked()
        {
            List<string> paths = BuildWatchPathListLocked();
            for (int i = 0; i < paths.Count; i++)
            {
                string folder = paths[i];
                try
                {
                    if (!Directory.Exists(folder))
                    {
                        continue;
                    }

                    FileSystemWatcher watcher = new FileSystemWatcher(folder);
                    watcher.IncludeSubdirectories = true;
                    watcher.InternalBufferSize = 32768;
                    watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
                    watcher.Created += OnWatcherEvent;
                    watcher.Changed += OnWatcherEvent;
                    watcher.Renamed += OnWatcherRenamed;
                    watcher.Error += OnWatcherError;
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch
                {
                    // Carpeta sin permisos o inaccesible; omitir sin interrumpir el monitor.
                }
            }
        }

        private List<ProcessWriteInfo> BuildIntervalTopWritersLocked(int maxCount)
        {
            List<ProcessWriteInfo> list = new List<ProcessWriteInfo>();
            foreach (KeyValuePair<string, long> kv in _intervalProcessBytes)
            {
                if (kv.Value <= 0)
                {
                    continue;
                }
                ProcessWriteInfo p = new ProcessWriteInfo();
                p.ProcessName = kv.Key;
                p.SessionTotalWriteBytes = kv.Value;
                list.Add(p);
            }

            list.Sort(delegate(ProcessWriteInfo a, ProcessWriteInfo b)
            {
                return b.SessionTotalWriteBytes.CompareTo(a.SessionTotalWriteBytes);
            });

            if (list.Count > maxCount)
            {
                list.RemoveRange(maxCount, list.Count - maxCount);
            }
            return list;
        }

        private List<string> BuildWatchPathListLocked()
        {
            List<string> raw = new List<string>();
            raw.Add(Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%\\NVIDIA"));
            raw.Add(Environment.ExpandEnvironmentVariables("%PROGRAMDATA%\\NVIDIA Corporation"));
            raw.Add(Environment.ExpandEnvironmentVariables("%TEMP%"));
            raw.Add(Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%\\Temp"));
            raw.Add(Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%\\CrashDumps"));
            raw.Add(Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%\\Google\\Chrome\\User Data"));
            raw.Add(Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%\\Microsoft\\Edge\\User Data"));
            raw.Add(Environment.ExpandEnvironmentVariables("%APPDATA%\\Discord"));
            raw.Add(Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%\\Spotify"));

            if (_settings != null && _settings.ExtraWatchPaths != null)
            {
                for (int i = 0; i < _settings.ExtraWatchPaths.Count; i++)
                {
                    string extra = _settings.ExtraWatchPaths[i];
                    if (!string.IsNullOrWhiteSpace(extra))
                    {
                        raw.Add(Environment.ExpandEnvironmentVariables(extra.Trim()));
                    }
                }
            }

            string excludedAppDataRoot = string.Empty;
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrWhiteSpace(appData))
                {
                    excludedAppDataRoot = Path.GetFullPath(Path.Combine(appData, "DiskWriteGuard")).TrimEnd('\\');
                }
            }
            catch
            {
                excludedAppDataRoot = string.Empty;
            }

            List<string> unique = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < raw.Count; i++)
            {
                string item = raw[i];
                if (string.IsNullOrWhiteSpace(item) || item.IndexOf('%') >= 0)
                {
                    continue;
                }

                try
                {
                    string normalized = Path.GetFullPath(item).TrimEnd('\\');
                    if (!string.IsNullOrEmpty(excludedAppDataRoot))
                    {
                        if (string.Equals(normalized, excludedAppDataRoot, StringComparison.OrdinalIgnoreCase) ||
                            normalized.StartsWith(excludedAppDataRoot + "\\", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }

                    if (seen.Add(normalized))
                    {
                        unique.Add(normalized);
                    }
                }
                catch
                {
                    // Omitir ruta mal formada.
                }
            }

            return unique;
        }

        private void DisposeWatchersLocked()
        {
            for (int i = 0; i < _watchers.Count; i++)
            {
                FileSystemWatcher w = _watchers[i];
                try
                {
                    w.EnableRaisingEvents = false;
                    w.Created -= OnWatcherEvent;
                    w.Changed -= OnWatcherEvent;
                    w.Renamed -= OnWatcherRenamed;
                    w.Error -= OnWatcherError;
                    w.Dispose();
                }
                catch
                {
                }
            }
            _watchers.Clear();
        }

        private void OnWatcherEvent(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (e == null || string.IsNullOrEmpty(e.FullPath))
                {
                    return;
                }

                string folder = Path.GetDirectoryName(e.FullPath);
                string fileName = Path.GetFileName(e.FullPath);
                if (string.IsNullOrEmpty(folder))
                {
                    return;
                }

                lock (_sync)
                {
                    RecordHotspotLocked(folder, fileName, DateTime.UtcNow, false);
                }
            }
            catch
            {
            }
        }

        private void OnWatcherRenamed(object sender, RenamedEventArgs e)
        {
            OnWatcherEvent(sender, e);
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            // Se absorben InternalBufferOverflowException, UnauthorizedAccessException y otros errores de watcher.
            try
            {
                FileSystemWatcher watcher = sender as FileSystemWatcher;
                if (watcher != null && _isRunning)
                {
                    Exception ex = e != null ? e.GetException() : null;
                    if (ex is InternalBufferOverflowException)
                    {
                        lock (_sync)
                        {
                            RecordHotspotLocked(watcher.Path, "(desbordamiento de búfer)", DateTime.UtcNow, false);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void RecordHotspotLocked(string folderPath, string fileName, DateTime now, bool burst)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return;
            }

            string cleanFolder = folderPath.TrimEnd('\\');
            HotspotState hs;
            if (!_hotspots.TryGetValue(cleanFolder, out hs))
            {
                if (_hotspots.Count >= MaxHotspotFolders)
                {
                    EvictOldestHotspotLocked();
                }

                CulpritRule rule = _db.MatchPath(cleanFolder);
                hs = new HotspotState();
                hs.FolderPath = cleanFolder;
                hs.MatchedRuleId = rule != null ? rule.Id : string.Empty;
                hs.Category = rule != null ? rule.Category : InferFolderCategory(cleanFolder);
                _hotspots[cleanFolder] = hs;
            }

            int count = burst ? 12 : 1;
            hs.EventCountTotal += count;
            hs.LastFileName = fileName ?? string.Empty;
            hs.LastEventUtc = now;

            DateTime cutoff = now.AddSeconds(-60);
            while (hs.RecentEvents.Count > 0 && hs.RecentEvents.Peek() < cutoff)
            {
                hs.RecentEvents.Dequeue();
            }

            for (int i = 0; i < count; i++)
            {
                hs.RecentEvents.Enqueue(now);
            }
        }

        private void EvictOldestHotspotLocked()
        {
            string oldestKey = null;
            DateTime oldestTime = DateTime.MaxValue;
            foreach (KeyValuePair<string, HotspotState> kv in _hotspots)
            {
                if (kv.Value.LastEventUtc < oldestTime)
                {
                    oldestTime = kv.Value.LastEventUtc;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey != null)
            {
                _hotspots.Remove(oldestKey);
            }
        }

        private void AddAlertLocked(WriteAlert alert)
        {
            _recentAlerts.Insert(0, alert);
            if (_recentAlerts.Count > MaxRecentAlerts)
            {
                _recentAlerts.RemoveRange(MaxRecentAlerts, _recentAlerts.Count - MaxRecentAlerts);
            }
        }

        private static void PushHistoryLocked(List<double> history, double value)
        {
            if (value < 0)
            {
                value = 0;
            }
            history.Add(value);
            if (history.Count > MaxHistoryPoints)
            {
                history.RemoveRange(0, history.Count - MaxHistoryPoints);
            }
        }

        private static string BuildProcessKey(Process proc, int pid, string procName)
        {
            try
            {
                return string.Format("{0}|{1}", pid, proc.StartTime.ToUniversalTime().Ticks);
            }
            catch
            {
                return string.Format("{0}|{1}", pid, procName);
            }
        }

        private static void PruneSamples5Min(Queue<TimedByteSample> queue, DateTime now)
        {
            // Ventana móvil ampliada a 15 minutos para reducir falsos positivos.
            DateTime cutoff = now.AddMinutes(-15);
            while (queue.Count > 0 && queue.Peek().TimestampUtc < cutoff)
            {
                queue.Dequeue();
            }
        }

        private bool IsProcessIgnoredLocked(string processName)
        {
            if (_settings == null || _settings.IgnoredProcesses == null || _settings.IgnoredProcesses.Count == 0)
            {
                return false;
            }

            string norm = NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(norm))
            {
                return false;
            }

            for (int i = 0; i < _settings.IgnoredProcesses.Count; i++)
            {
                string ignored = NormalizeProcessName(_settings.IgnoredProcesses[i]);
                if (!string.IsNullOrEmpty(ignored) && string.Equals(norm, ignored, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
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

        private static void UpdateSustainedTimer(
            bool isAbove,
            DateTime now,
            double dropToleranceSeconds,
            ref DateTime? aboveSinceUtc,
            ref DateTime? belowSinceUtc)
        {
            if (isAbove)
            {
                if (!aboveSinceUtc.HasValue)
                {
                    aboveSinceUtc = now;
                }
                belowSinceUtc = null;
                return;
            }

            if (aboveSinceUtc.HasValue)
            {
                if (!belowSinceUtc.HasValue)
                {
                    belowSinceUtc = now;
                }
                else if ((now - belowSinceUtc.Value).TotalSeconds > dropToleranceSeconds)
                {
                    aboveSinceUtc = null;
                    belowSinceUtc = null;
                }
            }
            else
            {
                belowSinceUtc = null;
            }
        }

        private static void ResetProcessAlertState(ProcessTrackState st)
        {
            if (st == null)
            {
                return;
            }
            st.AboveThresholdSinceUtc = null;
            st.BelowThresholdSinceUtc = null;
            st.SlowBurnSinceUtc = null;
            st.BelowSlowBurnSinceUtc = null;
            st.ActiveSinceUtc = null;
            st.InactiveSinceUtc = null;
            st.LastSustainedAlertUtc = null;
            st.LastWindowAlertUtc = null;
            st.LastSlowBurnAlertUtc = null;
            st.LastWindowAlertSessionBytes = st.SessionTotalWriteBytes;
        }

        private static long SumQueueBytes(Queue<TimedByteSample> queue)
        {
            long sum = 0;
            foreach (TimedByteSample sample in queue)
            {
                sum += sample.DeltaBytes;
            }
            return sum;
        }

        private static double ComputeRecentRateBytesPerSec(Queue<TimedByteSample> queue, DateTime now, double secondsWindow)
        {
            DateTime cutoff = now.AddSeconds(-secondsWindow);
            long sum = 0;
            DateTime earliest = now;
            bool any = false;

            foreach (TimedByteSample sample in queue)
            {
                if (sample.TimestampUtc >= cutoff)
                {
                    sum += sample.DeltaBytes;
                    if (!any || sample.TimestampUtc < earliest)
                    {
                        earliest = sample.TimestampUtc;
                    }
                    any = true;
                }
            }

            if (!any || sum <= 0)
            {
                return 0.0;
            }

            double elapsed = Math.Max(1.0, (now - earliest).TotalSeconds);
            if (elapsed > secondsWindow)
            {
                elapsed = secondsWindow;
            }
            return sum / elapsed;
        }

        private static double ComputeAverage1MinBytesPerSec(Queue<TimedByteSample> queue, DateTime now)
        {
            DateTime cutoff = now.AddSeconds(-60);
            long sum = 0;
            DateTime earliest = now;
            bool any = false;

            foreach (TimedByteSample sample in queue)
            {
                if (sample.TimestampUtc >= cutoff)
                {
                    sum += sample.DeltaBytes;
                    if (!any || sample.TimestampUtc < earliest)
                    {
                        earliest = sample.TimestampUtc;
                    }
                    any = true;
                }
            }

            if (!any || sum <= 0)
            {
                return 0.0;
            }

            double elapsed = Math.Max(1.0, (now - earliest).TotalSeconds);
            return sum / Math.Min(60.0, elapsed);
        }

        private static bool CanEmitAlert(DateTime? lastAlertUtc, DateTime now, int cooldownSeconds)
        {
            if (!lastAlertUtc.HasValue)
            {
                return true;
            }
            return (now - lastAlertUtc.Value).TotalSeconds >= Math.Max(5, cooldownSeconds);
        }

        private static AlertSeverity DetermineSeverity(double mbPerSec, double thresholdMbPerSec)
        {
            double baseTh = Math.Max(0.5, thresholdMbPerSec);
            if (mbPerSec >= Math.Max(40.0, baseTh * 4.0))
            {
                return AlertSeverity.Critico;
            }
            if (mbPerSec >= Math.Max(15.0, baseTh * 2.0))
            {
                return AlertSeverity.Alto;
            }
            return AlertSeverity.Medio;
        }

        private static string InferFolderCategory(string folder)
        {
            if (folder.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "NVIDIA";
            }
            if (folder.IndexOf("Chrome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                folder.IndexOf("Edge", StringComparison.OrdinalIgnoreCase) >= 0 ||
                folder.IndexOf("Discord", StringComparison.OrdinalIgnoreCase) >= 0 ||
                folder.IndexOf("Spotify", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Navegadores y Electron";
            }
            if (folder.IndexOf("CrashDumps", StringComparison.OrdinalIgnoreCase) >= 0 ||
                folder.IndexOf("\\Temp", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "Windows";
            }
            return "Otros";
        }

        private MonitorSnapshot CreateEmptySnapshot()
        {
            MonitorSnapshot s = new MonitorSnapshot();
            s.TimestampUtc = DateTime.UtcNow;
            s.DriveStats = new DriveWriteStats
            {
                DriveName = _systemDriveRoot,
                FreeBytes = _cachedFreeBytes,
                TotalBytes = _cachedTotalBytes,
                UsingFallbackAggregation = _usingFallbackCounters
            };
            return s;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Stop();
            lock (_sync)
            {
                _disposed = true;
                DisposeWatchersLocked();
                DisposeCountersLocked();
                if (_stopEvent != null)
                {
                    try { _stopEvent.Dispose(); } catch { }
                    _stopEvent = null;
                }
            }
        }
    }
}
