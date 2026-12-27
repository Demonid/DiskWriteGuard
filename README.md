# DiskWriteGuard

Monitor de escritorio en tiempo real para Windows que vigila la escritura excesiva en el disco del sistema (`C:`), estima el desgaste proyectado de tu SSD (GB/h y TB/día) e identifica automáticamente culpables conocidos —con foco especial en el ecosistema **NVIDIA** (Instant Replay, telemetría, Broadcast, Shader Cache), **Windows**, **navegadores Chromium/Electron**, **juegos/launchers** y **nube/desarrollo**.

---

## Características principales

- **Panel superior con 4 tarjetas KPI**:
  - Escritura en disco Windows (`C:`): MB/s actual, pico e IOPS.
  - Desgaste SSD proyectado: GB/h y TB/día (verde `<5 GB/h`, ámbar `5–20 GB/h`, rojo `>20 GB/h`).
  - Total escrito en la sesión y espacio libre restante en `C:`.
  - Alertas activas y culpables conocidos detectados.
- **Monitor en Vivo**:
  - Gráfica GDI+ de doble búfer (`SparklineChart`) con los últimos 120 segundos, área translúcida para el disco `C:`, línea del proceso líder y línea punteada de umbral de peligro (con lectura interactiva al pasar el ratón).
  - Tabla ordenable y filtrable de procesos (`Proceso`, `PID`, `Categoría`, `MB/s Actual`, `Pico MB/s`, `Sesión MB`, `IOPS`, `Estado`).
  - **Panel de Diagnóstico y Acción Inmediata**: causa raíz, pasos recomendados en español y botones para abrir ubicación, abrir carpeta activa, bajar prioridad, finalizar proceso con protección de procesos críticos del SO, gestionar servicio de Windows y copiar diagnóstico.
- **Carpetas Calientes (Hotspots)**: vigilancia en vivo mediante `FileSystemWatcher` de rutas críticas (NVIDIA, `%TEMP%`, CrashDumps, Chrome, Edge, Discord, Spotify y rutas adicionales configurables).
- **Alertas e Historial**: registro cronológico con severidad coloreada, inspección directa del culpable y exportación a Markdown (`.md`) y CSV (`.csv`).
- **Base de Conocimiento**: buscador y filtro por categoría conectado a `data/known_culprits.json` con causas raíz, tasas típicas, pasos de solución y enlaces a fuentes verificadas.
- **Bandeja del sistema y auto-inicio**: icono dinámico verde/ámbar/rojo generado en memoria, menú contextual (incluye interruptor en 1 clic **"Iniciar con Windows"**), notificaciones `BalloonTip` clicables, instancia única y configuración persistente en `%APPDATA%\DiskWriteGuard\settings.json`.

---

## Requisitos y compilación

No requiere dependencias externas ni SDKs adicionales. Se compila con el compilador nativo de .NET Framework incluido en Windows:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Esto genera `DiskWriteGuard.exe` (x64, WinForms, UTF-8) usando:
`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`

---

## Ejecución

Haz doble clic en `run.bat` (compila automáticamente si `DiskWriteGuard.exe` aún no existe) o ejecuta:

```powershell
.\DiskWriteGuard.exe
```

### Filosofía anti-spam y detección de fugas lentas

Para evitar falsos positivos por descargas, juegos o picos breves de Windows, DiskWriteGuard aplica por defecto (esquema v2, con migración automática desde v1 preservando tus preferencias de auto-inicio, sonido y rutas):

- **Umbrales sostenidos**: `8.0 MB/s` por proceso o `50.0 MB/s` en disco `C:` mantenidos durante **`120 s`** continuos (tolerando micro-caídas <=5 s).
- **Ventana móvil de 15 minutos (`1500 MB`)**: solo alerta si el proceso **sigue escribiendo activamente** (`>= 0.5 MB/s`), acumuló `>= 1500 MB` nuevos desde el último aviso y lleva al menos 60 s activo.
- **Detector de fugas lentas en culpables conocidos**: vigila procesos **NVIDIA / Windows** de severidad Alta/Crítica que mantengan `>= 2.0 MB/s` sostenidos durante `>= 180 s`.
- **Filtro de popups y enfriamiento**: enfriamiento de `600 s` (10 min) y opción activa para mostrar avisos emergentes/sonido **solo en alertas Altas o Críticas**.
- **Lista recomendada de procesos silenciados**: excluye de alertas herramientas legítimas de escritura intensa (`steam`, `steamwebhelper`, `EpicGamesLauncher`, `Battle.net`, `RiotClientServices`, `LeagueClientUxRender`, `Antigravity`, `Code`, `devenv`, `msiexec`, `7z`, `WinRAR`, `obs64`, `qbittorrent`, etc.). Siguen visibles con el estado **Silenciado** y puedes silenciar o reactivar cualquier proceso en **1 clic** desde el panel de diagnóstico o la pestaña Alertas. **Nunca** silencia procesos de NVIDIA, servicios de Windows ni navegadores por defecto.

### Auto-inicio con Windows y persistencia

- Puedes activar **"Iniciar DiskWriteGuard automáticamente al encender Windows"** desde el botón **Umbrales** o directamente desde el menú contextual del icono en la bandeja del sistema.
- El auto-inicio se registra únicamente para el usuario actual en `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (valor `DiskWriteGuard`), sin requerir permisos de administrador (UAC).
- Por defecto se inicia minimizado en bandeja (`--minimized`) para vigilar sin molestar.
- Tus umbrales, rutas adicionales y preferencias se guardan automáticamente en `%APPDATA%\DiskWriteGuard\settings.json`.

### Registro histórico de bajo impacto SSD

Si está habilitado en **Umbrales**, la aplicación guarda un historial persistente en `%APPDATA%\DiskWriteGuard\logs` diseñado para no desgastar tu SSD:

- **`alerts.jsonl`**: una línea JSON compacta por cada alerta real detectada (se recarga automáticamente al abrir la app para no perder incidentes).
- **`diskwriteguard-yyyy-MM.log`**: bitácora mensual ligera de eventos de la app (arranque/parada, alertas, acciones de usuario y resúmenes).
- **`summaries-yyyy-MM.csv`**: resumen periódico (por defecto cada 15 min) que **solo escribe si hubo alertas o actividad significativa (`>= 10 MB`)**.
- Incluye rotación automática por retención (`30 días` por defecto) y límite de tamaño para `alerts.jsonl`.

### Modos por línea de comandos (CLI)

| Comando | Descripción |
| :--- | :--- |
| `DiskWriteGuard.exe` | Inicia la interfaz gráfica normal (DPI-aware, instancia única). |
| `DiskWriteGuard.exe --minimized` | Inicia la aplicación directamente oculta en la bandeja del sistema con el monitoreo activo. |
| `DiskWriteGuard.exe --self-test [--log <ruta>]` | Ejecuta pruebas automatizadas sin bloquear la UI: valida `known_culprits.json` (>=15 reglas, NVIDIA y otras categorías), 2 ciclos de `PollOnce()`, alerta sintética de `NVIDIA Share` (28.5 MB/s), exportación `.md`/`.csv` temporal, roundtrip de `SettingsStore` y `BuildAutoStartCommand` (sin tocar el Registro real). Guarda resultados en `<ruta>` (o `self-test.log` si se omite `--log`). Sale con código `0` si pasa o `1` si falla. |
| `DiskWriteGuard.exe --screenshot <ruta.png>` | Renderiza la ventana principal en vivo y la guarda como PNG. |
| `DiskWriteGuard.exe --screenshot-demo <ruta.png>` | Renderiza la ventana en modo demostración con una serie realista de 120 s y alerta activa de `NVIDIA Share` (28.5 MB/s). |
| `DiskWriteGuard.exe --screenshot-settings <ruta.png>` | Renderiza el diálogo de **Umbrales y Configuración** (incluyendo la sección de inicio con Windows) y lo guarda como PNG. |

---

## Investigación y fuentes

Consulta el informe técnico completo en [docs/investigacion-escritura-disco.md](docs/investigacion-escritura-disco.md) y la base de reglas en [data/known_culprits.json](data/known_culprits.json).
