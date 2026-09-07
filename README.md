# UsageAI

UsageAI es una app de bandeja del sistema (system tray) para Windows que muestra, en todo momento,
cuánto uso te queda en **Claude Code** y **Codex**, sin tener que abrir una terminal ni una web.
Es un port no oficial, para Windows, de un proyecto similar de macOS.

![Panel de UsageAI con datos de ejemplo](docs/images/preview.png)

## Qué soporta

- **Claude Code (organización)** — lee el perfil principal en `%USERPROFILE%\.claude` y descubre
  perfiles adicionales autenticados en `%USERPROFILE%\.claude-*` (por ejemplo `.claude-personal`).
  Cada perfil consulta por separado el mismo endpoint que usa `claude /usage`
  (`GET /api/oauth/usage`). Muestra la sesión de 5 horas, el límite semanal general y los límites
  semanales por modelo que la API incluya. Consulta como máximo cada 5 minutos; si recibe HTTP 429
  respeta `Retry-After` y aplica una espera progresiva (5, 10, 20 y 30 minutos) si el error se repite.
- **Codex** — lee `%USERPROFILE%\.codex\auth.json` y llama a `chatgpt.com/backend-api/wham/usage`.
  Muestra sus ventanas principal (normalmente 5 horas) y secundaria (normalmente semanal).
- **Antigravity** — la implementación existe en el código pero está desactivada: no se consulta ni
  aparece en el panel.

No soporta (todavía) Cursor, GLM, Grok ni OpenCode. Se pueden agregar siguiendo el mismo patrón que
los providers existentes en [`src/UsageAI/Providers`](src/UsageAI/Providers).

## Instalación

### Requisitos

- Windows 10/11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### 1. Clonar el repositorio

```bash
git clone https://github.com/benjamintaito/UsageAI.git
cd UsageAI
```

### 2. Compilar y ejecutar directamente

Para probarlo sin generar un instalador:

```bash
dotnet build
dotnet run --project src/UsageAI/UsageAI.csproj
```

El ícono aparece en la bandeja del sistema (puede quedar dentro del área de íconos ocultos; se
puede arrastrar a la bandeja visible si preferís tenerlo siempre a la vista).

### 3. Generar un `.exe` standalone (recomendado para uso diario)

Para no depender de `dotnet run` cada vez, publicá un ejecutable único que no necesita el runtime
de .NET instalado en la máquina destino:

```bash
dotnet publish src/UsageAI/UsageAI.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist
```

El resultado queda en `dist/UsageAI.exe`. Copialo donde quieras (por ejemplo
`%LOCALAPPDATA%\UsageAI\UsageAI.exe`) y ejecutalo.

### 4. (Opcional) Iniciar con Windows

Desde el menú del ícono (click derecho) elegí **"Iniciar con Windows"** para que UsageAI arranque
automáticamente al iniciar sesión.

> Si ya tenías una instancia corriendo, cerrala desde **Salir** antes de reemplazar el `.exe` —
> Windows bloquea el archivo mientras el proceso sigue vivo.

## Cómo se usa

Un ícono en la bandeja dibuja un anillo con el color según cuánto uso queda (verde/ámbar/rojo) del
proveedor más comprometido.

- **Click izquierdo** abre un panel con el detalle de cada proveedor: cada herramienta muestra todas
  las ventanas que su API reporta, con una barra y su reinicio. Si el proveedor no publica un
  límite, se conserva el conteo sin fabricar un porcentaje.
- **Click derecho** da acceso a "Actualizar ahora", "Iniciar con Windows" y "Salir".

El orden del panel es fijo: **Codex**, `Claude Code (personal)` y `Claude Code (organización)`. Los
perfiles adicionales usan el nombre de su carpeta. Las barras muestran **porcentaje usado** (pista
vacía al 0%, verde por debajo del 70%, ámbar desde 70%, rojo desde 90%). El panel se cierra con
Escape o al hacer click afuera, se adapta al DPI del monitor y permite scroll cuando hay muchos
datos.

## Usar varias cuentas de Claude

Para agregar una cuenta personal sin cerrar la sesión actual, abrí una ventana nueva de PowerShell
y ejecutá:

```powershell
$env:CLAUDE_CONFIG_DIR = "$env:USERPROFILE\.claude-personal"
claude
```

Si Claude Code no inicia el acceso automáticamente, escribí `/login` y elegí la cuenta personal en
el navegador. La variable solo afecta esa ventana de PowerShell: correr `claude` en otra terminal
sigue usando el perfil principal de `%USERPROFILE%\.claude`.

Cuando Claude Code crea `.claude-personal\.credentials.json`, UsageAI lo descubre en la siguiente
actualización (sin reiniciarse) y lo muestra como **Claude Code (personal)**. También podés forzarlo
con **Actualizar ahora** desde el menú del ícono. El archivo
[`Abrir Claude Code Personal.cmd`](Abrir%20Claude%20Code%20Personal.cmd) automatiza esas dos líneas.
Guía completa en [docs/claude-profiles.md](docs/claude-profiles.md).

## Comprobaciones (para desarrollo)

```powershell
dotnet build tests/UsageAI.Checks -p:Platform=x64
dotnet tests/UsageAI.Checks/bin/x64/Debug/net8.0-windows/UsageAI.Checks.dll --check
```

No requiere paquetes de test adicionales. Verifica geometría de monitores y bordes, cambios de
altura, separación del texto y las barras, espacio para scroll, representación de porcentajes y
ausencia del handle del panel al construirlo. También prueba el descubrimiento y la identidad
estable de los perfiles de Claude Code, sus reintentos, la espera tras reiniciar y las consultas
simultáneas.

Sin `--check`, abre una ventana de revisión con botones para datos simulados y lecturas reales.
`--check --render` guarda `artifacts/flyout-layout.png` con datos simulados;
`--check --render-live` consulta los providers reales y guarda `artifacts/flyout-live.png`. Estas
imágenes son renderizados del propio panel, no capturas de pantalla del escritorio.

## Arquitectura (para quien quiera extenderlo)

- [`Providers/IUsageProvider.cs`](src/UsageAI/Providers/IUsageProvider.cs) — la interfaz que
  implementa cada proveedor.
- `Providers/ClaudeCodeProvider.cs`, `CodexProvider.cs`, `AntigravityProvider.cs` — un archivo por
  herramienta; cada uno sabe dónde vive su credencial y qué endpoint consultar. El primero descubre
  una instancia por cada perfil `.claude-*` autenticado. Antigravity permanece implementado pero
  desactivado en `UsageStore.cs`.
- `Providers/UsageBackoffProvider.cs` — limita las consultas de uso de Claude Code; conserva la
  espera de un 429 en `%LOCALAPPDATA%\UsageAI\claude-usage-cooldown.json` (solo fecha y contador, sin
  credenciales). Tanto el timer como "Actualizar ahora" respetan la espera.
- `Providers/AntigravityBridge.cs` + `Interop/ProcessCommandLines.cs` + `Interop/TcpTable.cs` —
  encuentran el *language server* de Antigravity (que elige un puerto al azar en cada arranque y no
  lo escribe en ningún lado) leyendo la línea de comandos vía WMI y mapeando su PID a los puertos TCP
  que tiene abiertos.
- `Interop/WindowsCredentialManager.cs` — wrapper de `CredEnumerate`/`CredFree` para leer (nunca
  escribir) del Administrador de Credenciales de Windows.
- `UsageStore.cs` — sondea todos los providers cada 60 segundos y guarda la última lectura de cada
  uno; un proveedor que falla no borra la lectura anterior de los demás.
- `UI/TrayIconRenderer.cs` / `UI/FlyoutForm.cs` — dibujan el ícono y el panel.

Ningún provider escribe ni refresca una credencial: si el token expiró, se muestra como "pendiente"
y se espera a que la propia herramienta (Claude Code o Codex) lo renueve la próxima vez que se use.

## Limitaciones conocidas

- Un HTTP 429 al consultar el uso de Claude Code no confirma que la cuota de conversación se haya
  agotado: la consulta del porcentaje puede estar limitada mientras el CLI sigue respondiendo. Hay
  [reportes de ese comportamiento](https://github.com/anthropics/claude-code/issues/30930). UsageAI
  muestra el próximo reintento; no puede garantizar cuándo Anthropic volverá a entregar los datos.
  Los demás providers continúan actualizándose cada 60 segundos.
- No hay auto-actualización — hay que recompilar (o descargar una nueva versión) y reemplazar el
  `.exe`.

## Contribuir

Los pull requests son bienvenidos. Para agregar un provider nuevo, mirá
[`src/UsageAI/Providers/IUsageProvider.cs`](src/UsageAI/Providers/IUsageProvider.cs) y un provider
existente como referencia, y corré las comprobaciones antes de abrir el PR.

## Licencia

[MIT](LICENSE)
