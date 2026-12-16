# Comet

*(antes «CorsairLink Controller»; el repositorio y los archivos internos conservan ese nombre para que las instalaciones existentes sigan actualizándose.)*

Una sola app de Windows para controlar tu equipo Corsair **sin iCUE y sin Fan Control**: ventiladores y bomba con curvas, iluminación RGB, pantalla LCD del Titan y actualizaciones automáticas. No es un plugin de nada: se instala y funciona sola.

## Qué hace
- **Ventiladores y bomba**: curvas (por temperatura o mezcla de varios sensores), calibración de cada ventilador, perfiles y arranque con Windows. Un **vigilante** sube todo al 100 % si CPU, GPU o líquido se calientan demasiado ("modo bestia").
- **Iluminación**: efectos (arcoíris, degradados, temperatura y movimiento: ola, escáner, cometa, destellos, fuego), **escenas listas** con un clic, **capas** con mezcla y opacidad, elementos agrupados o independientes y la luz de la gráfica MSI RTX 40 (experimental).
- **Pantalla LCD** del iCUE LINK Titan: editor de diseños con datos en vivo y **fondos animados** (GIF, carpetas de imágenes o vídeo; los vídeos usan ffmpeg una sola vez).
- **Bandeja del sistema** y **actualizaciones desde GitHub** con aviso y un clic para instalar.

Hardware: Corsair iCUE **Commander CORE** y **iCUE LINK System Hub** (ventiladores, bomba, anillos), pantalla LCD del Titan y, opcional, MSI RTX 40. Desarrollada y probada con Commander CORE + iCUE LINK + Titan 360 LCD + RTX 4090.

## Instalación
1. Descarga `Comet-Setup-<versión>.exe` de [Releases](https://github.com/SegadFirst/CorsairLinkController/releases/latest) y ejecútalo.
2. El instalador deja **todo listo**: la app con su propio .NET (no hace falta instalar nada más), el componente WebView2 de Microsoft si te falta (lo descarga y solo lo ejecuta si está firmado por Microsoft), el arranque con Windows (opcional) y **ffmpeg** para los fondos de vídeo de la LCD (opcional, con winget). Crea el acceso directo y el desinstalador.
3. Abre la app. En el primer arranque, si no hay Fan Control, crea unas curvas por defecto (CPU, GPU, líquido) y te ofrece cada ventilador que encuentre.

Pide permisos de administrador porque controla el hardware. Las versiones siguientes las instala la propia app (Ajustes → Buscar actualizaciones). Si prefieres sin instalador, `Comet-<versión>.zip` es la misma app para descomprimir donde quieras.

## Si vienes de Fan Control o de iCUE
- **Cierra Fan Control del todo** antes de abrir la app: los dos competirían por los ventiladores. La app te avisa y puede desactivar su arranque con Windows.
- Si tienes el plugin *CorsairLink* instalado en Fan Control, ya no hace falta: bórralo de su carpeta `Plugins`.
- La app **importa tus curvas de Fan Control** la primera vez (lee su carpeta `Configurations`).
- Con iCUE instalado, desactiva su servicio para que no sobrescriba la iluminación ni los ventiladores.

## Datos
Todo se guarda en `C:\ProgramData\FanControl.CorsairLink` (el nombre viene de la historia del proyecto; se mantiene para no perder tu configuración): `fans.json`, `lighting.json`, `lcd.json`, diseños de la LCD, perfiles y `controller.log`. `lighting.example.json` y `lighting.efectos.example.json` documentan el formato de `lighting.json` por si quieres editarlo a mano.

## Compilar
```powershell
dotnet build src/CorsairLinkController.sln -c Release
dotnet test test/CorsairLink.Tests
.\installer\build.ps1        # publica la app autocontenida y genera releases\<versión>\ (zip + instalador)
```
Requiere el SDK de .NET 8 y [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`). Para publicar una release: sube a GitHub el `.zip` (lo usa el actualizador) y el `-Setup-.exe`, con la etiqueta `v<versión>`; la versión se sube en `src/CorsairLink.Controller/CorsairLink.Controller.csproj`.

## Créditos
El protocolo de los dispositivos Corsair parte del trabajo de código abierto de Evan Mulawski, [FanControl.CorsairLink](https://github.com/EvanMulawski/FanControl.CorsairLink), y de [OpenLinkHub](https://github.com/jurkovic-nikola/OpenLinkHub) para la pantalla LCD. Esta app no está afiliada a Corsair.
