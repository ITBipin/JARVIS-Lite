# Security Architecture & Known Limitations

## Security Design Principles

1. **Security Outside Speech/AI:** Speech recognition output is treated as untrusted user input. Every command passes through `CommandParser` and `PermissionEngine` before execution.
2. **Deny by Default:** Only the 9 exact commands hardcoded in `CommandCatalog` are executable. Configuration files (`appsettings.json`) cannot register new command handlers.
3. **Zero Shell Execution:** `cmd.exe`, `powershell.exe`, `pwsh.exe`, `bash.exe`, `wsl.exe`, scripting hosts, downloaders, and admin tools are explicitly listed in `SecurityConstants.ForbiddenExecutables` and blocked even if mistakenly added to config.
4. **No Arbitrary Arguments:** v1 accepts zero speech-derived command arguments. `WindowsApplicationLauncher` sets `UseShellExecute = false` by default and adds only pre-validated configured entries via `ProcessStartInfo.ArgumentList`.
5. **Executable Path Hardening:** `ExecutablePathValidator` rejects relative paths, `..` traversal, UNC paths (`\\server\share`), device paths (`\\?\`), alternate data streams, missing files, directories, filename mismatches, unapproved root directories, and unexpected reparse points/symlinks (allowing Windows 11 App Execution Aliases strictly for `mspaint.exe` inside `%LOCALAPPDATA%\Microsoft\WindowsApps`).
6. **Least Privilege:** `app.manifest` specifies `requestedExecutionLevel level="asInvoker"`. JARVIS Lite never requests Administrator elevation.
7. **Strict Privacy Defaults:** `ConfigurationValidator` refuses to start if `LocalOnlyMode=false`, `DisableNetworkAccess=false`, `AllowAudioRecording=true`, or `LogTranscripts=true`.
8. **Minimal Audit Logging:** `AuditSanitizer` forces `command_id` and `error_category` to strict bounded identifiers (`^[A-Za-z0-9_.\-]+$`, max 48 chars). Raw audio, transcripts, passwords, secrets, and file contents are never written to SQLite.
9. **Local-Only IPC:** No TCP/UDP sockets are bound — not even loopback.

## Threats Explicitly Mitigated

| Threat | Mitigation |
|---|---|
| Speech-to-shell injection (`"open notepad; powershell"`) | Metacharacter rejection + blocked intent check before exact allowlist matching + `UseShellExecute=false` |
| Compound intent injection (`"open notepad and delete files"`) | Blocked token scan runs prior to allowlist lookup |
| Config tampering (adding `cmd.exe` to allowlist) | Startup `ConfigurationValidator` + runtime `ForbiddenExecutables` check in `PermissionEngine`, `ExecutablePathValidator`, and `WindowsApplicationLauncher` |
| Symlink / path traversal hijack | `ExecutablePathValidator` checks normalized roots, traversal segments, UNC/ADS, and reparse points |
| Privacy leakage via logs/DB | Schema has no transcript/audio columns + `AuditSanitizer` rejects freeform strings |
| Silent model tampering | Optional SHA-256 hash verification in `appsettings.json` (`WakeWord.ModelSha256`) |
| Hidden microphone capture | Explicit user start required, persistent header indicator, listening timeout, `Ctrl+Shift+X` emergency stop |

## Honest Security Limitations (v1)

- **No speaker verification / voice biometrics:** Anyone within microphone range who says `"Hey Jarvis"` can trigger the 9 approved local commands.
- **No OS-level network firewall enforcement:** While JARVIS Lite contains zero network client code and disables offline Python hub flags, it does not programmatically create Windows Firewall rules. Security-sensitive users may add an outbound block rule manually in Windows Defender Firewall.
- **No Authenticode signature check on launched apps:** Path validation checks approved OS roots, filenames, and reparse points, but does not verify Microsoft/vendor digital signatures at launch time.
- **WindowsApps App Execution Alias exception:** On Windows 11, Paint resides at `%LOCALAPPDATA%\Microsoft\WindowsApps\mspaint.exe` as an OS-managed reparse point. This exception is scoped strictly to that folder and filename.
- **Manual model integrity pinning:** SHA-256 verification for `hey_jarvis_v0.1.onnx` is active only once you populate `WakeWord.ModelSha256` in `appsettings.json`.
- **Single-user workstation assumption:** SQLite database and rotating log files inherit standard Windows user folder permissions and are not encrypted at rest (no secrets or transcripts are stored in them).
- **Local TTS text display:** `Last Assistant Response` displays only JARVIS's short canned status/result message (and `Last Recognized Command` shows only the safe display label such as `"Blocked command request"` or `"Unrecognized command"`, never the raw spoken utterance).
