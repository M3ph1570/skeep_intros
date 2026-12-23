# Jellyfin.Plugin.NativeIntroSkipper

Native Jellyfin plugin that detects and skips **series intros only**. Movies, music, books, and other item types are ignored. Analysis runs on the server CPU with FFmpeg and Chromaprint. No external service or Docker container is required.

Repository: [https://github.com/M3ph1570/skeep_intros](https://github.com/M3ph1570/skeep_intros)

Maintainer: [M3ph1570](https://github.com/M3ph1570)

---

## English

### What the plugin does

Native Intro Skipper scans series episodes, stores intro start and end timestamps, and lets Jellyfin Web skip that segment. Official apps can also read the same timestamps through Jellyfin Media Segments.

Only `Series` and `Episode` items are scanned. Movie, music, book, and other libraries are left out of the library picker and out of the scan.

This tree targets **Jellyfin 12.4** (`Jellyfin.Controller` / `Jellyfin.Model` `12.4.0`, `net10.0`, `targetAbi` `12.4.0.0`). To build for another Jellyfin release:

1. Set the `Jellyfin.Controller` and `Jellyfin.Model` package versions in `Jellyfin.Plugin.NativeIntroSkipper.csproj` to that server version.
2. Set `TargetFramework` to the runtime used by that release (`net8.0` for 10.9–10.10, `net9.0` for 10.11, `net10.0` for 12.x).
3. Set `targetAbi` in `build.yaml` and `manifest.json` to the four-part server version (`10.11.0` → `10.11.0.0`, `12.4.0` → `12.4.0.0`).

Jellyfin loads a plugin when its `targetAbi` is less than or equal to the server version.

### Requirements

- Jellyfin with a matching plugin ABI
- FFmpeg available to the Jellyfin service
- `fpcalc` from Chromaprint (`chromaprint-tools` / `libchromaprint-tools`)

If `fpcalc` is missing or fails, the plugin falls back to a PCM fingerprint built from an FFmpeg mono 8 kHz extract of the same opening minutes.

On Debian or Ubuntu:

```bash
sudo apt install ffmpeg libchromaprint-tools
```

### Administration

Dashboard → Plugins → Native Intro Skipper:

- The library list comes from `ILibraryManager.GetVirtualFolders()`. A folder is shown when its collection type is TV shows, or when it contains at least one `Series` item. Newly added series libraries appear automatically.
- The administrator checks exactly which series libraries are scanned. The default selection is empty, so nothing is scanned until libraries are saved.
- `AnalysisStartSeconds` (default 0, clamped to 0–600) is the estimated second of the episode where intro music review begins.
- `AnalysisDurationMinutes` (default 10, clamped to 1–60) limits fingerprinting to that many minutes after `AnalysisStartSeconds`.
- `ScanStartTime` (default `03:00`) is the local daily time of the scheduled **Scan Series Intros** task. Saving the plugin page writes a daily trigger at that time.
- `MinIntroDurationSeconds` (default 15) and `MaxIntroDurationSeconds` (default 180) bound the accepted intro length.
- `FFmpegThreads` (default 2, clamped to 1–16) is passed to the PCM fallback extract. This keeps CPU-only servers under control.
- `AutoSkipMode` is `button` by default. `autoskip` seeks past the intro without a click.
- `SkipKey` defaults to `s`. `Enter` also skips while the button is visible.
- The results list shows analyzed episodes. An administrator can edit `introStart` / `introEnd` or delete a row. Deleting a row lets that episode be scanned again.

Dashboard → Scheduled Tasks → **Scan Series Intros** runs the same scan for the libraries selected above. The default trigger is daily at `ScanStartTime`.

### Scan algorithm

1. Collect non-virtual `Episode` items from the selected libraries, or from one library, series, or season when a manual scan asks for it.
2. Skip episodes already marked processed in storage.
3. If the media file is missing, store status `missing-file`.
4. Build an audio fingerprint of `AnalysisDurationMinutes` starting at `AnalysisStartSeconds`. When the start second is greater than 0, FFmpeg extracts that window first. `fpcalc -raw -length <seconds>` then fingerprints the window. If that fails, extract PCM with FFmpeg using `FFmpegThreads` and build a lightweight energy / zero-crossing fingerprint. Detected timestamps are shifted back by `AnalysisStartSeconds`.
5. Group pending episodes by series and season number. A season needs at least two new fingerprints; otherwise those episodes are stored as `need-more-episodes`.
6. Compare every pair of fingerprints in the season. Two Chromaprint points match when the bit difference is at most 6. The longest matching run inside the configured intro length wins.
7. For each episode, take the median start and median end of the pair matches. Store `detected` with those seconds, or `no-intro` when no pair matched.
8. Fingerprint failures are stored as `fingerprint-failed`. Manual edits are stored as `manual`.

Processed episodes are not fingerprinted again until their stored row is deleted.

Results are written as JSON to `<Jellyfin data path>/native-intro-skipper/intros.json`. Each row stores `SeriesId`, season number, `EpisodeId`, series name, episode name, intro start, intro end, processed flag, and status.

Only one scan runs at a time.

### Playback

Jellyfin Web loads `GET /NativeIntroSkipper/skip-button.js` because the plugin injects that script into `/web/` HTML responses. Server web files are not modified. The injector asks Jellyfin for uncompressed HTML and strips `Content-Encoding` before writing the page, so browsers that request gzip still receive readable markup.

During playback the script watches `PlaybackInfo` requests to learn the current item id, then calls `GET /NativeIntroSkipper/Episode/{episodeId}`. The endpoint returns timestamps only for `Episode` items that have both values.

While the video is playing and `currentTime` is inside `[introStart, introEnd)`:

- in `button` mode a **Skip Intro** button appears
- in `autoskip` mode the player seeks to `introEnd` once for that item
- clicking the button, pressing the configured skip key, or pressing `Enter` seeks to `introEnd`

The button stays hidden when playback is paused or outside the intro window.

`IMediaSegmentProvider` publishes the same intro as a Jellyfin Media Segment of type Intro, with start and end converted to ticks. Official apps can show their native Skip Intro action after the server media-segment task reads that provider. The provider supports `Episode` items only.

### API

| Method | Path | Access | Purpose |
| --- | --- | --- | --- |
| GET | `/NativeIntroSkipper/Libraries` | Administrator | Series libraries and whether each one is selected |
| GET | `/NativeIntroSkipper/Configuration` | Administrator | Current scan and playback settings |
| POST | `/NativeIntroSkipper/Configuration` | Administrator | Save libraries and settings |
| GET | `/NativeIntroSkipper/Results` | Administrator | Stored episode results |
| GET | `/NativeIntroSkipper/ClientSettings` | Signed-in user | `autoSkipMode` and `skipKey` for the web script |
| GET | `/NativeIntroSkipper/Episode/{episodeId}` | Signed-in user | `{ introStart, introEnd }` when a detection exists |
| POST | `/NativeIntroSkipper/Episode/{episodeId}` | Administrator | Save or correct timestamps |
| DELETE | `/NativeIntroSkipper/Episode/{episodeId}` | Administrator | Delete stored timestamps |
| POST | `/NativeIntroSkipper/Scan` | Administrator | Start a background scan |
| GET | `/NativeIntroSkipper/skip-button.js` | Public | Jellyfin Web skip script |

`POST /NativeIntroSkipper/Scan` accepts optional `libraryId`, `seriesId`, or `seasonId`. With an empty body it scans the libraries selected in configuration. The response is `202 Accepted` with `{ "started": true }`.

`GET /NativeIntroSkipper/Episode/{episodeId}` returns `404` when the item is not an episode or when no intro timestamps are stored.

### Build

```bash
dotnet publish Jellyfin.Plugin.NativeIntroSkipper.csproj -c Release -o ./publish
```

Copy `publish/Jellyfin.Plugin.NativeIntroSkipper.dll` into a folder under the Jellyfin plugins directory, for example `plugins/NativeIntroSkipper_1.0.0.0/`, add `meta.json` with GUID `3c9a7e14-2b60-4f18-9d55-71a0c8e4b2f6` and `targetAbi` `12.4.0.0`, then restart Jellyfin.

### Plugin repository

1. Open Dashboard → Plugins → Repositories.
2. Add `https://raw.githubusercontent.com/M3ph1570/skeep_intros/main/manifest.json`.
3. Install **Native Intro Skipper** from the catalog and restart Jellyfin.

The catalog image comes from `imageUrl` in `manifest.json`, which points to `images/logo.png` on `main`. Tagged releases are built by `.github/workflows/release.yml`. The workflow publishes the DLL, creates the zip, writes the MD5 checksum, and updates `manifest.json`.

### License

MIT. See `LICENSE`.

---

## Español

### Qué hace el plugin

Native Intro Skipper analiza episodios de series, guarda el inicio y el final de la intro y permite que Jellyfin Web salte ese tramo. Las aplicaciones oficiales también pueden leer las mismas marcas mediante Media Segments de Jellyfin.

Solo se analizan ítems `Series` y `Episode`. Las bibliotecas de películas, música, libros y otros tipos quedan fuera del selector y fuera del escaneo.

Este árbol apunta a **Jellyfin 12.4** (`Jellyfin.Controller` / `Jellyfin.Model` `12.4.0`, `net10.0`, `targetAbi` `12.4.0.0`). Para compilar otra versión de Jellyfin:

1. Ponga las versiones de `Jellyfin.Controller` y `Jellyfin.Model` en `Jellyfin.Plugin.NativeIntroSkipper.csproj` iguales a esa versión del servidor.
2. Ponga `TargetFramework` en el runtime de esa versión (`net8.0` para 10.9–10.10, `net9.0` para 10.11, `net10.0` para 12.x).
3. Ponga `targetAbi` en `build.yaml` y `manifest.json` con la versión del servidor en cuatro partes (`10.11.0` → `10.11.0.0`, `12.4.0` → `12.4.0.0`).

Jellyfin carga un plugin cuando su `targetAbi` es menor o igual que la versión del servidor.

### Requisitos

- Jellyfin con un ABI de plugin compatible
- FFmpeg disponible para el servicio de Jellyfin
- `fpcalc` de Chromaprint (`chromaprint-tools` / `libchromaprint-tools`)

Si `fpcalc` no está o falla, el plugin usa una huella PCM construida con un extracto mono a 8 kHz de FFmpeg de los mismos minutos iniciales.

En Debian o Ubuntu:

```bash
sudo apt install ffmpeg libchromaprint-tools
```

### Administración

Dashboard → Plugins → Native Intro Skipper:

- La lista de bibliotecas sale de `ILibraryManager.GetVirtualFolders()`. Se muestra una carpeta cuando su tipo de colección es series, o cuando contiene al menos un ítem `Series`. Las bibliotecas de series nuevas aparecen solas.
- El administrador marca exactamente qué bibliotecas de series se escanean. La selección inicial está vacía, así que no se escanea nada hasta guardar bibliotecas.
- `AnalysisStartSeconds` (por defecto 0, limitado a 0–600) es el segundo estimado del episodio en el que empieza la revisión de la música del intro.
- `AnalysisDurationMinutes` (por defecto 10, limitado a 1–60) limita la huella a esos minutos a partir de `AnalysisStartSeconds`.
- `ScanStartTime` (por defecto `03:00`) es la hora local diaria de la tarea programada **Scan Series Intros**. Al guardar la página del plugin se escribe un disparador diario a esa hora.
- `MinIntroDurationSeconds` (por defecto 15) y `MaxIntroDurationSeconds` (por defecto 180) delimitan la duración aceptada de la intro.
- `FFmpegThreads` (por defecto 2, limitado a 1–16) se pasa al extracto PCM de respaldo. Así un servidor solo con CPU se mantiene bajo control.
- `AutoSkipMode` vale `button` por defecto. `autoskip` adelanta la reproducción sin pulsar el botón.
- `SkipKey` vale `s` por defecto. `Enter` también salta mientras el botón está visible.
- La lista de resultados muestra los episodios analizados. Un administrador puede editar `introStart` / `introEnd` o borrar una fila. Al borrar la fila, ese episodio puede volver a escanearse.

Dashboard → Scheduled Tasks → **Scan Series Intros** ejecuta el mismo escaneo sobre las bibliotecas seleccionadas. El disparador por defecto es diario a la hora `ScanStartTime`.

### Algoritmo de escaneo

1. Reúne episodios no virtuales de las bibliotecas seleccionadas, o de una biblioteca, serie o temporada cuando el escaneo manual lo pide.
2. Omite los episodios ya marcados como procesados en el almacenamiento.
3. Si falta el archivo de medios, guarda el estado `missing-file`.
4. Genera una huella de audio de `AnalysisDurationMinutes` a partir de `AnalysisStartSeconds`. Si el segundo de inicio es mayor que 0, FFmpeg extrae primero esa ventana. Luego `fpcalc -raw -length <segundos>` calcula la huella. Si eso falla, extrae PCM con FFmpeg usando `FFmpegThreads` y construye una huella ligera de energía y cruces por cero. Las marcas detectadas se desplazan de nuevo por `AnalysisStartSeconds`.
5. Agrupa los episodios pendientes por serie y número de temporada. Una temporada necesita al menos dos huellas nuevas; si no, esos episodios se guardan como `need-more-episodes`.
6. Compara cada par de huellas de la temporada. Dos puntos de Chromaprint coinciden cuando la diferencia de bits es como máximo 6. Gana la racha coincidente más larga dentro de la duración de intro configurada.
7. Para cada episodio toma la mediana del inicio y la mediana del final de las coincidencias. Guarda `detected` con esos segundos, o `no-intro` si ningún par coincidió.
8. Los fallos de huella se guardan como `fingerprint-failed`. Las ediciones manuales se guardan como `manual`.

Los episodios procesados no se vuelven a analizar hasta que se borra su fila.

Los resultados se escriben en JSON en `<ruta de datos de Jellyfin>/native-intro-skipper/intros.json`. Cada fila guarda `SeriesId`, número de temporada, `EpisodeId`, nombre de la serie, nombre del episodio, inicio de intro, final de intro, marca de procesado y estado.

Solo corre un escaneo a la vez.

### Reproducción

Jellyfin Web carga `GET /NativeIntroSkipper/skip-button.js` porque el plugin inyecta ese script en las respuestas HTML de `/web/`. No se modifican los archivos web del servidor. El inyector pide a Jellyfin el HTML sin comprimir y quita `Content-Encoding` antes de escribir la página, para que los navegadores que piden gzip sigan recibiendo marcado legible.

Durante la reproducción el script observa las peticiones `PlaybackInfo` para conocer el id del ítem actual y luego llama a `GET /NativeIntroSkipper/Episode/{episodeId}`. El endpoint devuelve marcas solo para ítems `Episode` que tienen ambos valores.

Mientras el vídeo se reproduce y `currentTime` está dentro de `[introStart, introEnd)`:

- en modo `button` aparece el botón **Skip Intro**
- en modo `autoskip` el reproductor salta a `introEnd` una vez para ese ítem
- pulsar el botón, la tecla configurada o `Enter` adelanta a `introEnd`

El botón permanece oculto si la reproducción está en pausa o fuera de la ventana de la intro.

`IMediaSegmentProvider` publica la misma intro como un Media Segment de Jellyfin de tipo Intro, con inicio y final convertidos a ticks. Las apps oficiales pueden mostrar su acción nativa Skip Intro cuando la tarea de segmentos del servidor lee ese proveedor. El proveedor admite solo ítems `Episode`.

### API

| Método | Ruta | Acceso | Función |
| --- | --- | --- | --- |
| GET | `/NativeIntroSkipper/Libraries` | Administrador | Bibliotecas de series y si cada una está seleccionada |
| GET | `/NativeIntroSkipper/Configuration` | Administrador | Ajustes actuales de escaneo y reproducción |
| POST | `/NativeIntroSkipper/Configuration` | Administrador | Guarda bibliotecas y ajustes |
| GET | `/NativeIntroSkipper/Results` | Administrador | Resultados guardados por episodio |
| GET | `/NativeIntroSkipper/ClientSettings` | Usuario autenticado | `autoSkipMode` y `skipKey` para el script web |
| GET | `/NativeIntroSkipper/Episode/{episodeId}` | Usuario autenticado | `{ introStart, introEnd }` si hay detección |
| POST | `/NativeIntroSkipper/Episode/{episodeId}` | Administrador | Guarda o corrige las marcas |
| DELETE | `/NativeIntroSkipper/Episode/{episodeId}` | Administrador | Borra las marcas guardadas |
| POST | `/NativeIntroSkipper/Scan` | Administrador | Inicia un escaneo en segundo plano |
| GET | `/NativeIntroSkipper/skip-button.js` | Público | Script de salto de Jellyfin Web |

`POST /NativeIntroSkipper/Scan` acepta `libraryId`, `seriesId` o `seasonId` opcionales. Con el cuerpo vacío escanea las bibliotecas seleccionadas en la configuración. La respuesta es `202 Accepted` con `{ "started": true }`.

`GET /NativeIntroSkipper/Episode/{episodeId}` devuelve `404` cuando el ítem no es un episodio o cuando no hay marcas de intro guardadas.

### Compilación

```bash
dotnet publish Jellyfin.Plugin.NativeIntroSkipper.csproj -c Release -o ./publish
```

Copie `publish/Jellyfin.Plugin.NativeIntroSkipper.dll` a una carpeta del directorio de plugins de Jellyfin, por ejemplo `plugins/NativeIntroSkipper_1.0.0.0/`, añada `meta.json` con el GUID `3c9a7e14-2b60-4f18-9d55-71a0c8e4b2f6` y `targetAbi` `12.4.0.0`, y reinicie Jellyfin.

### Repositorio de plugins

1. Abra Dashboard → Plugins → Repositories.
2. Agregue `https://raw.githubusercontent.com/M3ph1570/skeep_intros/main/manifest.json`.
3. Instale **Native Intro Skipper** desde el catálogo y reinicie Jellyfin.

La imagen del catálogo sale de `imageUrl` en `manifest.json`, que apunta a `images/logo.png` en `main`. Las publicaciones etiquetadas las construye `.github/workflows/release.yml`. El flujo publica la DLL, genera el zip, calcula el MD5 y actualiza `manifest.json`.

### Licencia

MIT. Vea `LICENSE`.
