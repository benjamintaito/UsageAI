# Perfiles de Claude Code en Windows

UsageAI consulta el perfil principal de Claude Code en `%USERPROFILE%\.claude` y descubre perfiles
adicionales autenticados cuyas carpetas se llamen `.claude-*`.

## Crear el perfil personal

Abrí una ventana nueva de PowerShell y ejecutá:

```powershell
$env:CLAUDE_CONFIG_DIR = "$env:USERPROFILE\.claude-personal"
claude
```

Si Claude Code no solicita iniciar sesión, escribí `/login`. Completá el acceso en el navegador con
la cuenta personal. Claude Code guardará esa sesión dentro de `.claude-personal`, separada de la
cuenta principal.

No hace falta definir la variable de forma permanente. Al limitarla a esa ventana, una terminal
normal continúa usando `%USERPROFILE%\.claude`, mientras la terminal configurada usa el perfil
personal. Para volver a abrir el perfil personal, repetí las dos líneas anteriores.

El archivo `Abrir Claude Code Personal.cmd` incluido en la raíz del proyecto realiza esos mismos
pasos y evita tener que escribirlos cada vez.

## Aparición en UsageAI

Después de que exista `%USERPROFILE%\.claude-personal\.credentials.json`, UsageAI agrega
**Claude Code (personal)** en la siguiente actualización, que ocurre como máximo en 60 segundos.
También se puede usar **Actualizar ahora** desde el menú del ícono. No hace falta reiniciar UsageAI.

Cada perfil conserva su propio estado de consulta y su propia espera cuando la API responde con
HTTP 429. Los porcentajes corresponden a la cuenta autenticada en cada carpeta. Si dos perfiles se
autentican por accidente con la misma cuenta, ambos mostrarán la misma cuota.

La ubicación de credenciales y el uso de `CLAUDE_CONFIG_DIR` están documentados por Anthropic en
[Autenticación de Claude Code](https://code.claude.com/docs/en/team).
