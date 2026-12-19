namespace JarvisLite.Core.Security;

public static class SecurityConstants
{
    public const string BlockedCommandResponse =
        "I cannot perform that action because it is not permitted.";

    public const int MaxCommandInputLength = 200;

    /// <summary>
    /// Shells, scripting engines, network downloaders, and administrative utilities that must
    /// never be launched by JARVIS Lite, even if mistakenly added to configuration.
    /// </summary>
    public static readonly IReadOnlySet<string> ForbiddenExecutables = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe",
        "powershell.exe",
        "pwsh.exe",
        "bash.exe",
        "sh.exe",
        "wsl.exe",
        "python.exe",
        "pythonw.exe",
        "py.exe",
        "wscript.exe",
        "cscript.exe",
        "mshta.exe",
        "rundll32.exe",
        "reg.exe",
        "regedit.exe",
        "net.exe",
        "net1.exe",
        "sc.exe",
        "schtasks.exe",
        "taskkill.exe",
        "curl.exe",
        "wget.exe",
        "certutil.exe",
        "bitsadmin.exe",
        "msiexec.exe",
        "winget.exe",
        "explorer.exe",
        "control.exe",
        "mmc.exe",
        "diskpart.exe",
        "format.com",
        "icacls.exe",
        "takeown.exe",
        "ssh.exe",
        "scp.exe",
        "mstsc.exe"
    };
}
