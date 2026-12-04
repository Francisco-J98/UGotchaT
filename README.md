# UGotchaT
Una aplicación sencilla para descargar vídeos y música para disfrute exclusivo personal.

## Binarios (yt-dlp / ffmpeg / ffprobe)
Al arrancar, la app copia los binarios que falten a `user://Binarios` (escribible y actualizable con el botón ACTUALIZAR). Busca el origen en este orden:
1. `Binarios/<BinariosWindowsBase|BinariosLinuxBase>/` **junto al ejecutable exportado** (recomendado: el `.pck` no engorda 350 MB).
2. `res://Binarios/...` cuando se ejecuta desde el editor.
3. `res://Binarios/...` dentro del `.pck` (requiere añadir `Binarios/*` en *Exportar → Recursos → Filtros para exportar archivos que no son recursos*).
