# Investigación técnica: Escritura excesiva en el disco de Windows (C:) y degradación de SSD

**Proyecto:** DiskWriteGuard  
**Fecha de actualización:** 2026-12-26  
**Alcance:** Ecosistema NVIDIA (foco principal), Windows y subsistemas (24H2/25H2), navegadores Chromium y aplicaciones Electron, juegos/launchers/anti-cheat, sincronización en la nube, contenedores y desarrollo.

---

## 1. Resumen ejecutivo

La escritura silenciosa y persistente en la unidad del sistema (`C:`) es una de las causas más frecuentes de saturación de I/O, latencia en aplicaciones, aumento de temperatura en unidades NVMe y consumo innecesario de resistencia **TBW (Terabytes Written)** en SSDs de consumo. Aunque los SSD NVMe modernos soportan cientos o miles de terabytes escritos, diversos fallos de software recientes (especialmente entre **2024 y 2026**) demuestran que un único bucle de registro o reindexación en segundo plano puede generar entre **3 y 50+ MB/s continuos**, equivalentes a **decenas o cientos de GB al día** con el equipo aparentemente inactivo.

Los hallazgos principales de esta investigación se resumen en tres frentes:

1. **Incidentes críticos recientes en el ecosistema NVIDIA (2026):**
   - **Bug 7116722 (`nvlog.nvlgstg`):** En las ramas GeForce **621.14** (noviembre 2026) y **621.24**, `NVDisplay.Container.exe` entraba en un bucle de sobrescritura continua sobre `C:\ProgramData\NVIDIA Corporation\nvtopps\nct\nvlog.nvlgstg`, generando entre **3 GB y más de 30 GB/h** incluso en reposo. Fue mitigado en el hotfix **621.35** y resuelto oficialmente en **GeForce Game Ready Driver 621.40** (24 de noviembre de 2026).
   - **Bug de reindexado de `UGCTracker.json` en NVIDIA App:** Reportado en versiones recientes de NVIDIA App (`11.0.9.585` / `11.0.9.603`), un error de suma de verificación CRC al capturar pantallas provoca que `NVIDIA Overlay.exe` reescriba desde cero el archivo `UGCTracker.json` (~5.3 MB) en bloques de 4 KB unas **30,000 veces por arranque**, alcanzando >150 GB de escrituras a nivel de aplicación (~30 GB físicos al SSD por inicio en bibliotecas grandes).
   - **Bucles de depuración UXD y diseño de Instant Replay:** `nvcontainer.exe` puede escribir continuamente en `C:\ProgramData\NVIDIA Corporation\NVIDIA App\UXD\Log.nvcontainer.exe.log` por eventos de hardware/USB, mientras que **Instant Replay / ShadowPlay** escribe por diseño entre **10 y 180 GB/h** (según resolución y bitrate) si el búfer temporal permanece en `C:`.
2. **Desgaste estructural de Windows, navegadores y Electron:** Subprocesos como `TiWorker.exe` / `DoSvc`, `SearchIndexer.exe`, **Windows Recall** (`AIXHost.exe`), **MsMpEng.exe** y extensiones o cachés de **Chromium / Electron** (`Service Worker`, `IndexedDB`, `Code Cache`, `Crashpad`) generan picos y escrituras sostenidas que pasan inadvertidas si no se correlacionan por proceso y ruta de archivo.
3. **Amplificación por virtualización y nube:** Los discos dinámicos `.vhdx` de **WSL2** y **Docker Desktop** (`ext4.vhdx`, `docker_data.vhdx`) no se reducen automáticamente y, si además se colocan dentro de carpetas sincronizadas por **OneDrive**, **Google Drive** o **Dropbox**, multiplican la escritura en `C:` y provocan ciclos de subida interminables.

---

## 2. Impacto real en SSD (cálculo de TBW, GB/h y TB/día)

### 2.1 Resistencia TBW típica en SSDs NVMe de consumo

Las unidades TLC NVMe de gama alta actuales (PCIe 4.0 / 5.0) comparten un estándar de garantía de **5 años** o hasta alcanzar su límite de **TBW** (~0.3 a 0.33 **DWPD**, *Drive Writes Per Day*), según hojas de datos oficiales de fabricantes:

| Capacidad | Ejemplo comercial | TBW típico | Equivalente diario en 5 años (DWPD ≈ 0.33) |
| :--- | :--- | :--- | :--- |
| **500 GB** | Crucial T500 | 300 TBW | ~164 GB/día |
| **1 TB** | Samsung 990 Pro / WD Black SN850X / Crucial T500 | 600 TBW | ~329 GB/día |
| **2 TB** | Samsung 990 Pro / WD Black SN850X / Crucial T500 | 1,200 TBW | ~658 GB/día |
| **4 TB** | Samsung 990 Pro / WD Black SN850X / Crucial T500 | 2,400 TBW | ~1,315 GB/día |

*Fuentes de especificaciones:* [Samsung 990 Pro Datasheet](https://download.semiconductor.samsung.com/resources/data-sheet/Samsung_NVMe_SSD_990_PRO_Datasheet_Rev.1.0_10129514051890.pdf), [WD Black SN850X Review - StorageReview](https://www.storagereview.com/review/wd-black-sn850x-ssd-review), [Crucial T500 Review - DongKnows](https://dongknows.com/micron-crucial-t500-pcie-4-0-nvme-ssd-review/).

> **Nota sobre uso normal:** Un usuario doméstico o gamer típico escribe entre **10 y 30 TB/año** (~27 a 82 GB/día). La degradación prematura aparece cuando fallos de software o búferes mal configurados multiplican esa línea base por 5x–50x.

### 2.2 Fórmulas de conversión y proyección

Para convertir una tasa sostenida de escritura observada por DiskWriteGuard (`MB/s` decimales, `1 GB = 1,000 MB`, `1 TB = 1,000 GB`) en impacto real:

- **GB por hora:** `MB/s × 3,600 / 1,000 = MB/s × 3.6`
- **GB por día (24 h continuas):** `MB/s × 86,400 / 1,000 = MB/s × 86.4`
- **TB por día (24 h continuas):** `MB/s × 0.0864`
- **TB por año (24/7):** `TB/día × 365`
- **TB por año (8 h/día de uso):** `GB/h × 8 × 365 / 1,000`

*(Con unidades binarias GiB/TiB: `1 MiB/s ≈ 3.52 GiB/h ≈ 0.0824 TiB/día`; DiskWriteGuard usa proyección estándar en tiempo real para alertar tendencias).*

### 2.3 Tabla de proyección de desgaste (sin considerar factor de amplificación NAND)

| Tasa sostenida | GB/hora | GB/día (24 h) | TB/día | TB/año (uso 8 h/día) | TB/año (24/7) | % de un SSD 1 TB (600 TBW) en 1 año (24/7) |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **0.5 MB/s** | 1.8 GB/h | 43.2 GB | 0.043 TB | 5.3 TB | 15.8 TB | 2.6% |
| **2 MB/s** | 7.2 GB/h | 172.8 GB | 0.173 TB | 21.0 TB | 63.1 TB | 10.5% |
| **5 MB/s** | 18.0 GB/h | 432.0 GB | 0.432 TB | 52.6 TB | 157.7 TB | 26.3% |
| **10 MB/s** | 36.0 GB/h | 864.0 GB | 0.864 TB | 105.1 TB | 315.4 TB | 52.6% |
| **25 MB/s** | 90.0 GB/h | 2,160 GB | 2.160 TB | 262.8 TB | 788.4 TB | 131.4% (agota TBW en ~9 meses) |
| **50 MB/s** | 180.0 GB/h | 4,320 GB | 4.320 TB | 525.6 TB | 1,576.8 TB | 262.8% (agota TBW en ~4.5 meses) |

*Factor de amplificación de escritura (WAF):* Las escrituras pequeñas y aleatorias (bloques de 4 KB como en logs, SQLite `-wal` o `UGCTracker.json`) elevan el **WAF** por encima de `1.0`, especialmente en SSDs sin DRAM o casi llenos, haciendo que la NAND reciba aún más escrituras físicas que las reportadas por Windows.

---

## 3. Análisis detallado por categoría

### 3.1 Ecosistema NVIDIA (foco principal)

| Componente / Escenario | Procesos clave | Servicio Windows | Rutas típicas |
| :--- | :--- | :--- | :--- |
| **Instant Replay / ShadowPlay** | `NVIDIA Share`, `NVIDIA Overlay`, `nvcontainer` | `NvContainerLocalSystem` | `%LOCALAPPDATA%\Temp\`, `%USERPROFILE%\Videos\`, `\NVIDIA\Temp`, `\NVIDIA Corporation\` |
| **Reindexado `UGCTracker.json`** | `NVIDIA Overlay`, `NVIDIA Share` | — | `%LOCALAPPDATA%\NVIDIA Corporation\NVIDIA Overlay\UGCTracker.json` |
| **Bug `nvlog.nvlgstg` (7116722)** | `NVDisplay.Container` | `NVDisplay.ContainerLocalSystem` | `C:\ProgramData\NVIDIA Corporation\nvtopps\nct\nvlog.nvlgstg` |
| **Bucle de logs UXD / Telemetría** | `nvcontainer`, `NvTelemetryContainer` | `NvTelemetryContainer` / `NvContainerLocalSystem` | `C:\ProgramData\NVIDIA Corporation\NVIDIA App\UXD\Log.nvcontainer.exe.log`, `C:\ProgramData\NVIDIA Corporation\NvTelemetry\` |
| **NVIDIA Broadcast (temp/logs)** | `NVIDIA Broadcast`, `NVIDIA Broadcast UI` | `NVIDIA Broadcast LocalSystem Container` | `C:\ProgramData\NVIDIA\NVIDIA Broadcast\`, `C:\Program Files\NVIDIA Corporation\NVIDIA Broadcast\`, logs `MessageBusBroadcast.log` |
| **Shader Cache storms** | `NVIDIA Overlay`, `nvcontainer` (y el proceso del juego) | — | `%LOCALAPPDATA%\NVIDIA\DXCache`, `%LOCALAPPDATA%\NVIDIA\GLCache`, `%LOCALAPPDATA%\NVIDIA Corporation\NV_Cache` |

**Puntos clave técnicos:**
- **Instant Replay:** Opera con un búfer circular continuo en disco. A 1080p/4K 60 fps puede consumir **10–30+ GB/h** (y hasta ~50 MB/s / 180 GB/h en perfiles de bitrate alto). La recomendación más eficaz es desactivarlo cuando no se usa o redirigir la carpeta de archivos temporales a un HDD/SSD secundario.
- **Reindexado de galería (`UGCTracker.json`):** Al detectar una discrepancia CRC tras tomar una captura de pantalla, `NVIDIA Overlay.exe` reescribe íntegramente `UGCTracker.json` en bloques de 4 KB decenas de miles de veces al iniciar sesión, disparando uso de CPU, ventiladores y decenas de GB en disco.
- **Bucles de `NVDisplay.Container.exe` y `nvcontainer.exe`:** El primero se documentó truncando/sobrescribiendo `nvlog.nvlgstg` en las versiones 621.14 y 621.24 (Bug 7116722, solucionado en 621.40). El segundo puede entrar en bucles de registro `DEBUG` en `Log.nvcontainer.exe.log` por eventos USB (`DBT_DEVICEARRIVAL`) o cambios de GPU híbrida (`ven_10de`, `nvlddmkm`).
- **Crash dumps y Broadcast:** Si un endpoint virtual de audio/cámara de NVIDIA Broadcast falla al engancharse o un submódulo del driver se reinicia repetidamente, se acumulan logs y volcados `.dmp` en `C:\ProgramData\NVIDIA\`.
- **Shader Cache:** Tras actualizar controladores o limpiar manualmente `DXCache` / `GLCache`, se produce una "tormenta de recompilación" con picos de lectura/escritura y micro-stutters temporales en juegos.

### 3.2 Windows y subsistemas (incluyendo 24H2 / 25H2)

| Subsistema | Procesos clave | Servicio | Rutas típicas |
| :--- | :--- | :--- | :--- |
| **Windows Update y Delivery Optimization** | `TiWorker`, `TrustedInstaller`, `UsoClient`, `MoUsoCoreWorker`, `dosvc` | `DoSvc` / `TrustedInstaller` | `C:\Windows\SoftwareDistribution\`, `C:\Windows\Logs\CBS\CBS.log`, `C:\Windows\WinSxS\` |
| **Windows Search Indexer** | `SearchIndexer`, `SearchProtocolHost`, `SearchFilterHost` | `WSearch` | `C:\ProgramData\Microsoft\Search\Data\Applications\Windows\` (`Windows.db`, `.db-wal`, legado `Windows.edb`) |
| **Windows 11 Recall (Copilot+ PC)** | `AIXHost` (`AIXHost.exe`) | — | `%LOCALAPPDATA%\CoreAIPlatform.00\UKP\<GUID>\ImageStore\`, `ukg.db`, `SemanticTextStore.sidb`, `SemanticImageStore.sidb` |
| **Telemetría y compatibilidad** | `CompatTelRunner`, `DiagTrack` | `DiagTrack` | `C:\ProgramData\Microsoft\Diagnosis\`, tareas en `Application Experience` |
| **Microsoft Defender** | `MsMpEng`, `NisSrv`, `MpCmdRun` | `WinDefend` | `C:\ProgramData\Microsoft\Windows Defender\Scans\`, `Support\` |
| **SysMain / Pagefile / Hibernación** | `SysMain`, `System`, `MemCompression` | `SysMain` | `C:\pagefile.sys`, `C:\hiberfil.sys`, `C:\Windows\Prefetch\` |
| **EventLog y fallos repetitivos** | `svchost` (EventLog), `werfault`, `LogonUI` | `EventLog` | `C:\Windows\System32\winevt\Logs\*.evtx`, `%LOCALAPPDATA%\CrashDumps\` |

**Notas relevantes de Windows 11 (24H2 / 25H2):**
- **Windows Recall:** Reserva por defecto **25 GB** (disco de 256 GB), **75 GB** (512 GB) o **150 GB** (1 TB+) para capturas periódicas, base SQLite `ukg.db` e índices vectoriales DiskANN (`.sidb`). Se pausa automáticamente si el espacio libre baja de 25 GB y aplica borrado circular de las capturas más antiguas, generando escritura continua si está habilitado.
- **Search Indexer (`Windows.db` / `.db-wal`):** En 24H2/25H2 se han reportado bucles de escritura sobre archivos Write-Ahead Log cuando se indexan carpetas de desarrollo (`node_modules`, repositorios `.git`), PST/OST de Outlook clásico o bases dañadas.
- **Incidente KB5063878 (agosto 2025) — contexto verificado:** Aunque circularon reportes en redes acusando a las actualizaciones **KB5063878** y **KB5062660** de dañar SSDs con controladores Phison bajo escrituras intensas, **Phison** concluyó tras más de **4,500 horas** y **2,200 ciclos de prueba** que no pudo reproducir el fallo, y **Microsoft** tampoco halló correlación directa entre la actualización y fallos de hardware. Aun así, mantener el firmware del SSD actualizado y buena disipación térmica sigue siendo buena práctica.

### 3.3 Navegadores Chromium y aplicaciones Electron

Chrome, Edge, Brave, Discord, Spotify, Slack, Microsoft Teams y VS Code comparten la base **Chromium/Electron**:

- **Rutas críticas:**
  - Navegadores: `%LOCALAPPDATA%\Google\Chrome\User Data\`, `%LOCALAPPDATA%\Microsoft\Edge\User Data\`, `%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\`
  - Subcarpetas de alta rotación: `Cache\`, `Code Cache\`, `GPUCache\`, `DawnCache\`, `Service Worker\CacheStorage\`, `IndexedDB\`, `Session Storage\`, `Crashpad\reports\`
  - Electron: `%APPDATA%\discord\`, `%LOCALAPPDATA%\Discord\`, `%LOCALAPPDATA%\Spotify\Storage\`, `%LOCALAPPDATA%\Spotify\Data\`, `%APPDATA%\Slack\`, `%APPDATA%\Microsoft\Teams\`, `%APPDATA%\Code\`, más subcarpetas `logs\` y `Crashpad\`.
- **Causas de escritura anómala:**
  - **Extensiones en bucle sobre `Service Worker`:** En casos reportados por usuarios, una extensión en segundo plano aparentemente inactiva llegó a escribir **~300 GB** por ciclos de escritura/desalojo en `Service Worker\CacheStorage\`.
  - **Spotify (`mercury.db`, `Storage`, `Data`):** Cachés corruptas o sincronización continua de actividad pueden provocar decenas de GB diarios si no se limpia caché o no se redirige la carpeta.
  - **Tormentas de `Crashpad`:** Un fallo recurrente de renderizado GPU o extensión defectuosa genera volcados `.dmp` en bucle silencioso en `Crashpad\reports\`.

### 3.4 Juegos, launchers y anti-cheat

| Plataforma | Procesos | Servicio | Rutas típicas |
| :--- | :--- | :--- | :--- |
| **Steam** | `steam`, `steamservice`, `steamwebhelper` | `Steam Client Service` | `<Biblioteca>\steamapps\shadercache\`, `downloading\`, `depotcache\` |
| **Epic Games Launcher** | `EpicGamesLauncher` | — | `%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache\`, carpetas de staging de juegos |
| **Battle.net** | `Battle.net`, `Agent` | — | `%LOCALAPPDATA%\Battle.net\`, `%PROGRAMDATA%\Battle.net\Agent\` |
| **Xbox / Gaming Services** | `GamingServices`, `GamingServicesNet`, `XboxPcApp` | `GamingServices` | `C:\Program Files\WindowsApps\Microsoft.GamingServices_*\`, `C:\XboxGames\` |
| **Riot Vanguard** | `vgc`, `vgtray` | `vgc` (`vgk.sys` en kernel) | `C:\Program Files\Riot Vanguard\` |

- **Amplificación de parcheo:** Epic Games y Battle.net descomprimen/preasignan bloques grandes y múltiples archivos pequeños; si el antivirus en tiempo real no excluye las bibliotecas, cada archivo escrito se lee y analiza de inmediato.
- **Steam Shader Pre-Caching:** Puede provocar ráfagas frecuentes de escritura y recompilación de shaders Vulkan/DX12 en `shadercache\<AppID>\`.
- **GamingServices:** Propenso a bucles de actualización/telemetría si queda un paquete de Microsoft Store corrupto o pendiente.
- **Riot Vanguard:** Se ejecuta desde el arranque (Ring 0 `vgk.sys` + servicio `vgc.exe`); normalmente no genera volúmenes masivos por sí solo, pero su monitoreo continuo añade sobrecarga de E/S en conflictos de drivers.

### 3.5 Sincronización en la nube, contenedores y desarrollo

| Herramienta | Procesos | Servicio | Rutas típicas |
| :--- | :--- | :--- | :--- |
| **OneDrive** | `OneDrive`, `OneDrive.Sync.Service`, `FileCoAuth` | — | `%LOCALAPPDATA%\Microsoft\OneDrive\logs\` (`.odl`), `SyncEngineDatabase.db-wal` |
| **Google Drive / Dropbox** | `GoogleDriveFS`, `Dropbox`, `DropboxUpdate` | `DbxSvc` | `%LOCALAPPDATA%\Google\DriveFS\`, `%LOCALAPPDATA%\Dropbox\`, `.dropbox.cache\` |
| **WSL2** | `vmmemWSL`, `vmmem`, `wslservice`, `wslhost` | `WslService` | `%LOCALAPPDATA%\Packages\<Distro>\LocalState\ext4.vhdx` |
| **Docker Desktop** | `com.docker.backend`, `Docker Desktop`, `com.docker.build` | `com.docker.service` | `%LOCALAPPDATA%\Docker\wsl\disk\docker_data.vhdx` (legado `wsl\data\ext4.vhdx`) |

- **Bucles de sincronización:** Un enlace simbólico/junction roto dentro de OneDrive puede atrapar a `SyncEngineDatabase.db-wal` en un bucle continuo de escritura. Las tormentas de archivos `.odl` disparan además el caché residente del sistema en Windows.
- **El peligro de mezclar VHDX con nube:** Guardar `ext4.vhdx` o `docker_data.vhdx` en carpetas sincronizadas (`Documentos`, `Escritorio`, OneDrive, Dropbox) provoca que cualquier cambio mínimo dentro de Linux/contenedores invalide el archivo completo de varios GB, desatando re-subidas masivas y desgaste extremo de I/O.
- **Crecimiento unilateral de `.vhdx`:** Borrar imágenes o `node_modules` dentro de Linux/Docker no reduce el archivo en Windows hasta ejecutar `wsl --shutdown` y `Optimize-Vhd` / `diskpart` (`compact vdisk`), o activar `sparseVhd=true` en `%UserProfile%\.wslconfig`.

---

## 4. Casos recientes destacados y fuentes verificadas

1. **Bug NVIDIA 7116722 — `NVDisplay.Container.exe` y `nvlog.nvlgstg` (noviembre 2026):**  
   Afectó a GeForce **621.14** y **621.24**, escribiendo de forma continua en `C:\ProgramData\NVIDIA Corporation\nvtopps\nct\nvlog.nvlgstg` incluso en reposo (entre ~3 GB y >30 GB/h reportados por usuarios). Mitigado en hotfix **621.35** y corregido oficialmente en **621.40 WHQL**.  
   - [TechPowerUp: Latest NVIDIA Drivers Might Cause Excessive SSD Writing](https://www.techpowerup.com/354996/latest-nvidia-drivers-might-cause-excessive-ssd-writing)  
   - [Igor's LAB: GeForce Drivers Write Gigabytes to SSDs](https://www.igorslab.de/en/geforce-drivers-write-gigabytes-to-ssds-nvdisplay-container-exe-suspected/)  
   - [JM-Restart: NVIDIA Driver SSD Write Issue](https://jm-restart.co.uk/nvidia-driver-ssd-write-issue/)  
   - [TechSpot: NVIDIA GeForce Game Ready Driver 621.40 Release Notes](https://www.techspot.com/drivers/driver/file/information/18447/)

2. **Bug de galería de NVIDIA App — `UGCTracker.json` (2026):**  
   En versiones recientes de NVIDIA App (`11.0.9.585` / `11.0.9.603`), un fallo de CRC en capturas de pantalla fuerza a `NVIDIA Overlay.exe` a reescribir `UGCTracker.json` (~5.3 MB) unas ~30,000 veces al iniciar sesión (>150 GB en aplicación, ~30 GB físicos al SSD por arranque en bibliotecas grandes). Workaround temporal: desactivar el Overlay o grabar un clip de 1 segundo antes de apagar.  
   - [TechPowerUp: NVIDIA App's Screenshot Gallery May Be Causing Excessive SSD Writes](https://www.techpowerup.com/356087/nvidia-apps-screenshot-gallery-may-be-causing-excessive-ssd-writes)  
   - [Migovi: NVIDIA App UGCTracker.json SSD write analysis](https://migovi.com/en/nvidia-app-loi-ghi-du-lieu-ssd/)

3. **Bucle de logs DEBUG en NVIDIA App — `Log.nvcontainer.exe.log`:**  
   Reportes en los foros oficiales de NVIDIA donde `nvcontainer.exe` registra continuamente cambios de estado o eventos USB/GPU en `C:\ProgramData\NVIDIA Corporation\NVIDIA App\UXD\Log.nvcontainer.exe.log`.  
   - [NVIDIA Forums: nvcontainer.exe writes constantly to log](https://www.nvidia.com/en-us/geforce/forums/geforce-graphics-cards/5/593325/nvidia-apps-nvcontainerexe-writes-constantly-to-lo/)

4. **Windows 11 KB5063878 y controladores Phison (agosto 2025 — desmentido tras pruebas):**  
   Tras alarmas virales sobre bloqueos de SSD durante escrituras masivas con KB5063878, Phison ejecutó >4,500 h de pruebas sin reproducir el defecto y Microsoft no encontró vínculo causal.  
   - [PCMag: Phison Found No Evidence Windows 11 Update Can Brick SSDs](https://www.pcmag.com/news/phison-we-found-no-evidence-windows-11-update-can-brick-ssds)  
   - [PC Gamer: Phison Rules Out Windows 11 Update Bricking Allegations](https://www.pcgamer.com/software/windows/after-4-500-hours-of-testing-ssd-controller-specialist-phison-rules-out-allegations-that-a-windows-11-update-is-bricking-drives/)  
   - [TechPowerUp: Phison Posts Latest Update on SSD Controller Stability](https://www.techpowerup.com/340376/phison-posts-latest-update-on-ssd-controller-stability)  
   - [Microsoft Q&A: Is KB5063878 still considered a problem?](https://learn.microsoft.com/en-us/answers/questions/5549144/is-kb5063878-still-condisered-a-problem-to-install)

5. **Extensión inactiva de Chrome escribiendo 300 GB en SSD:**  
   Caso comunitario documentando cómo una extensión en segundo plano saturó el volumen de escrituras en el caché/Service Worker de Chromium estando el navegador inactivo.  
   - [Reddit r/pcmasterrace: Idle Chrome Extension Wrote 300 GB](https://www.reddit.com/r/pcmasterrace/comments/1y4d4y2/psa_an_idle_chrome_extension_wrote_300_gb_to_my/)

6. **Documentación técnica de referencia adicional:**
   - [Medium (Shlomi Boutnaru): Windows Recall Artifacts (`CoreAIPlatform.00\UKP`)](https://medium.com/@boutnaru/the-windows-forensic-journey-windows-recalls-artifacts-f05188ea9c02)
   - [DoublePulsar: Análisis de `ukg.db` e `ImageStore` en Recall](https://doublepulsar.com/recall-stealing-everything-youve-ever-typed-or-viewed-on-your-own-windows-pc-is-now-possible-da3e12e9465e)
   - [Microsoft Q&A: Windows 11 Search Indexer high workload](https://learn.microsoft.com/en-au/answers/questions/5607013/windows-11-search-indexer-causes-high-workload-and)
   - [PCWorld: 6 Easy Windows 11 Tweaks for SSD Longevity](https://www.pcworld.com/article/3039290/6-easy-windows-11-tweaks-that-help-your-ssd-last-longer.html)
   - [Electron Docs: Crash Reporting / Crashpad](https://electronjs.org/docs/latest/tutorial/crash-reporting)
   - [Microsoft Learn: Managing WSL2 Disk Space (`ext4.vhdx`)](https://learn.microsoft.com/en-us/windows/wsl/disk-space)
   - [Scott Hanselman: Shrink WSL2 Virtual Disks and Docker Images](https://www.hanselman.com/blog/shrink-your-wsl2-virtual-disks-and-docker-images-and-reclaim-disk-space)
   - [Docker for Windows Issue #14969](https://github.com/docker/for-win/issues/14969)
   - [Microsoft Q&A: OneDrive Hogging C: Drive Write Time](https://learn.microsoft.com/en-us/answers/questions/5160226/onedrive-hogging-c-drive-active-write-time-help-pl)
   - [Microsoft Q&A: Gaming Services Startup Issue](https://learn.microsoft.com/en-us/answers/questions/4340819/gaming-service-startup-issue)
   - [Riot Games Support: Set `vgc` Service as Automatic](https://support.riotgames.com/en-us/riot/security/set-vgc-as-automatic)
   - [NVIDIA Broadcast Reference (GitHub)](https://github.com/NVIDIA/Broadcast-Skills/blob/main/skills/nvidia-broadcast/references/connection.md)

---

## 5. Tabla comparativa de señales de alerta y tasas típicas

| Proceso / Categoría | Tasa típica de escritura | Patrón de alerta en DiskWriteGuard | Severidad | Señal diagnóstica |
| :--- | :--- | :--- | :--- | :--- |
| `NVIDIA Overlay` (`UGCTracker.json`) | 10 - 100 MB/s en arranque (~30 GB/inicio) | Ráfagas repetidas de 4 KB al iniciar sesión | **Crítico** | CPU alta + ventiladores 20–40 min tras boot |
| `NVDisplay.Container` (`nvlog.nvlgstg`) | 1 - 10+ MB/s continuos (3 - 30+ GB/h) | Escritura constante en reposo | **Crítico** | Driver 621.14 / 621.24 en `nvtopps\nct\` |
| `NVIDIA Share` / Instant Replay | 5 - 50 MB/s continuos (18 - 180 GB/h) | Búfer sostenido mientras hay sesión/juego | **Alto** | Grabación activa apuntando a `C:` |
| `nvcontainer` / `NvTelemetryContainer` | 0.5 - 15 MB/s intermitentes | Bucle sostenido en `UXD\` o `NvTelemetry\` | **Alto** | Crecimiento rápido de `Log.nvcontainer.exe.log` |
| `NVIDIA Broadcast` | 0.2 - 5 MB/s en uso | Logs/temporales continuos si falla endpoint | **Medio** | `MessageBusBroadcast.log` o `.dmp` en `ProgramData` |
| NVIDIA Shader Cache (`DXCache`/`GLCache`) | 10 - 80 MB/s en picos | Picos tras actualizar driver o abrir juego | **Medio** | Aumento rápido de carpetas >10–50 GB |
| `TiWorker` / `DoSvc` (Windows Update) | 10 - 150 MB/s en picos | Sostenido >15 min o `CBS.log` gigante | **Alto** | Actualización atascada o P2P activo |
| `AIXHost` (Windows Recall) | 1 - 15 MB/s intermitentes | Escrituras periódicas constantes en reposo | **Alto** | `CoreAIPlatform.00\UKP\` creciendo hasta 25–150 GB |
| `SearchIndexer` (`Windows.db`) | 2 - 25 MB/s sostenidos | Bucle constante en `.db-wal` | **Medio** | Carpetas de código o correo corrompidas |
| `MsMpEng` (Defender) | 5 - 60 MB/s en picos | Escaneo continuo durante compilación/parcheo | **Alto** | Doble escritura al analizar archivos recién creados |
| `CompatTelRunner` / `DiagTrack` | 0.5 - 10 MB/s en ráfagas | Picos periódicos en segundo plano | **Bajo** | Tareas programadas de experiencia/telemetría |
| `SysMain` / `System` (`pagefile.sys`) | 5 - 80 MB/s bajo presión RAM | Paginación sostenida (RAM >90%) | **Medio** | Poca RAM física o tamaño dinámico |
| `svchost` (EventLog) / `werfault` | 0.5 - 20 MB/s sostenidos | Crecimiento rápido de `.evtx` o `.dmp` | **Medio** | Miles de eventos/minuto en Visor de eventos |
| Chromium (`chrome`/`msedge`/`brave`) | 1 - 20 MB/s en uso intenso | Churn constante en `Service Worker` / `IndexedDB` | **Medio** | Pestaña o extensión defectuosa en reposo |
| `Discord` / `Slack` / `Teams` / `Code` | 0.5 - 15 MB/s en uso | Crecimiento en `Cache`, `logs`, `Crashpad` | **Medio** | Crash-loop silencioso de GPU o extensión |
| `Spotify` | 1 - 30 MB/s en reproducción/bucle | Escritura anormal en `Storage\` o `Data\` | **Alto** | Caché corrupta o sincronización en bucle |
| `Steam` / `Epic` / `Battle.net` / `Xbox` | 10 - 250 MB/s en parcheo | Ráfagas altas puntuales o bucle en `GamingServices` | **Medio** | Descompresión de parches o `shadercache` |
| `vgc` (Riot Vanguard) | <1 MB/s (sobrecarga indirecta) | Monitoreo continuo desde el boot | **Bajo** | Conflictos con filtros o drivers de terceros |
| `OneDrive` / `GoogleDriveFS` / `Dropbox` | 2 - 40 MB/s en bucle | Escritura en `.db-wal` o tormentas `.odl` | **Alto** | Junctions rotos o carpetas dev sincronizadas |
| `vmmemWSL` / `com.docker.backend` | 10 - 200 MB/s en builds/BD | Crecimiento sostenido en `.vhdx` | **Alto** | `docker_data.vhdx` / `ext4.vhdx` sin compactar |

---

## 6. Matriz de mitigación práctica

| Prioridad | Acción recomendada | Esfuerzo | Impacto en reducción de escritura | Riesgo / Consideración |
| :--- | :--- | :--- | :--- | :--- |
| **1. Inmediata** | Actualizar GeForce Driver a **621.40 WHQL o superior** (corrige Bug 7116722 `nvlog.nvlgstg`). Usar DDU en Modo Seguro si persiste. | Bajo | **Muy alto** (elimina 3–30+ GB/h en reposo) | Ninguno; mejora estabilidad general. |
| **1. Inmediata** | Si NVIDIA App dispara escrituras al iniciar (`UGCTracker.json`), desactivar el **Overlay** o grabar un clip de 1 s antes de apagar hasta recibir parche oficial. | Bajo | **Muy alto** (evita ~30 GB por boot) | Se pierde Overlay/ShadowPlay temporalmente. |
| **1. Inmediata** | Mover la carpeta temporal de **Instant Replay** de `C:` a un disco secundario (HDD/SSD auxiliar) o desactivar Instant Replay cuando no se juegue. | Bajo | **Muy alto** (18–180 GB/h fuera de `C:`) | Requiere segunda unidad si se desea conservar. |
| **2. Alta** | Desactivar **Permitir descargas desde otros equipos** en *Optimización de entrega* (`DoSvc`) y revisar `CBS.log` si `TiWorker` permanece activo. | Bajo | **Alto** | Ninguno en equipos domésticos. |
| **2. Alta** | Desactivar **Recall / Guardar instantáneas** si está activo en Copilot+ PCs (`Configuración > Privacidad > Recall`). | Bajo | **Alto** | Se deshabilita historial visual IA. |
| **2. Alta** | Nunca alojar `.vhdx` (WSL2/Docker), `node_modules`, ni compilaciones dentro de OneDrive, Google Drive o Dropbox. | Medio | **Muy alto** (evita bucles de GBs) | Requiere mover repositorios/discos virtuales. |
| **3. Media** | Añadir exclusiones selectivas en **Microsoft Defender** para carpetas de compilación, bibliotecas de juegos y `.vhdx` (nunca desactivar Defender por completo). | Bajo | **Medio-Alto** | Balancear seguridad excluyendo solo rutas confiables. |
| **3. Media** | Excluir carpetas de código y temporales en **Opciones de indización** (`WSearch`), y reconstruir el índice si `Windows.db-wal` crece sin parar. | Bajo | **Medio** | Búsqueda menos exhaustiva en esas carpetas. |
| **3. Media** | Auditar extensiones con `Shift+Esc` en Chromium, limpiar `Service Worker\CacheStorage` si hay churn y desactivar aceleración por hardware si `Crashpad` genera `.dmp` en bucle. | Bajo | **Medio** | Algunos sitios recargan caché una vez. |
| **3. Media** | Compactar periódicamente `ext4.vhdx` / `docker_data.vhdx` (`wsl --shutdown` + `Optimize-Vhd`) o activar `sparseVhd=true` en `.wslconfig`. | Medio | **Medio** (recupera espacio y baja amplificación) | Requiere cerrar WSL/Docker brevemente. |
| **4. Mantenimiento** | Desactivar `SysMain` si hay picos innecesarios en SSD, verificar **TRIM** (`fsutil behavior query DisableDeleteNotify` = `0`) y revisar Visor de eventos ante bucles `.evtx`. | Bajo | **Bajo-Medio** | Verificar RAM si `pagefile.sys` pagina seguido. |
| **4. Mantenimiento** | Monitorear *Total Host Writes* periódicamente con CrystalDiskInfo y mantener el firmware del SSD actualizado. | Bajo | Preventivo | Ninguno. |

---

*Nota metodológica: Todas las rutas, nombres de procesos, servicios, cifras de resistencia TBW e incidentes técnicos fueron recopilados y verificados mediante fuentes públicas accesibles (documentación de Microsoft, NVIDIA, Electron, Samsung, StorageReview, TechPowerUp, Igor's LAB, TechSpot, PC Gamer y PCMag).*
