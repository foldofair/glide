# Installs the latest release of Glide for the current user, or brings it up to date. No administrator needed.
#   irm https://raw.githubusercontent.com/foldofair/glide/main/install.ps1 | iex
# With -Uninstall it takes Glide away again. Your notes and settings in %LOCALAPPDATA%\Glide stay.
param(
    [string]$Folder = "$env:LOCALAPPDATA\Programs\Glide",
    [string]$From = 'https://github.com/foldofair/glide/releases/latest/download', # or a folder with the zip and SHA256SUMS
    [string]$StartMenu = [Environment]::GetFolderPath('Programs'),
    [switch]$Uninstall
)

& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue' # Windows PowerShell downloads many times slower with its progress bar.
    $name = 'Glide-windows-x64.zip'
    $files = 'Glide.Core.dll', 'Glide.exe', 'GlideSandbox.exe', 'Glide.exe.config', 'GlideSandbox.exe.config' # The library first: it cannot be replaced while any part of Glide runs.
    $exe = Join-Path $Folder 'Glide.exe'
    $link = Join-Path $StartMenu 'Glide.lnk'
    function Test-Open { [bool](Get-Process Glide -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) }

    if ($Uninstall) {
        if (Test-Open) {
            & $exe --quit
            for ($i = 0; $i -lt 50 -and (Test-Open); $i++) { Start-Sleep -Milliseconds 200 }
            if (Test-Open) { throw 'Glide is still open. Quit it with its icon next to the clock, then try again.' }
        }
        # Only what this script has put there, in case the folder holds anything else.
        foreach ($f in $files + 'LICENSE') { foreach ($p in "$Folder\$f", "$Folder\new\$f", "$Folder\old\$f") { if (Test-Path $p) { Remove-Item $p -Force } } }
        foreach ($d in "$Folder\new", "$Folder\old", $Folder) { if ((Test-Path $d) -and -not (Get-ChildItem $d -Force)) { Remove-Item $d } }
        if (Test-Path $link) { Remove-Item $link }
        Write-Host 'Glide is gone. Your notes and settings are still in %LOCALAPPDATA%\Glide. Delete that folder if you do not want them any more.'
        return
    }

    if (-not [Environment]::Is64BitOperatingSystem -or [Environment]::OSVersion.Version.Build -lt 19041) { throw 'Glide needs 64-bit Windows 10 version 2004 or later, or Windows 11.' }
    if ((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full').Release -lt 528040) { throw 'Glide needs .NET Framework 4.8. Windows Update brings it.' }

    $temp = Join-Path ([IO.Path]::GetTempPath()) ('glide-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $temp | Out-Null
    try {
        foreach ($f in $name, 'SHA256SUMS') {
            if (Test-Path $From) { Copy-Item (Join-Path $From $f) $temp }
            else {
                [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
                Invoke-WebRequest "$From/$f" -OutFile "$temp\$f" -UseBasicParsing
            }
        }
        $line = Get-Content "$temp\SHA256SUMS" | Where-Object { $_ -match "^[0-9a-f]{64}  $([regex]::Escape($name))$" }
        if (-not $line -or (Get-FileHash "$temp\$name" -Algorithm SHA256).Hash -ne $line.Split(' ')[0]) { throw 'The download is not the file that was released. Nothing was installed.' }
        Expand-Archive "$temp\$name" "$temp\files"
        foreach ($f in $files) { if (-not (Test-Path "$temp\files\$f")) { throw "$f is missing in the download. Nothing was installed." } }

        # While Glide is open, the new version waits next to it, and Glide changes over by itself when it is started again.
        $open = Test-Open
        $to = if ($open) { "$Folder\new" } else { $Folder }
        New-Item -ItemType Directory -Force $to | Out-Null
        foreach ($f in $files) { Copy-Item "$temp\files\$f" "$to\$f" -Force }
        Copy-Item "$temp\files\LICENSE" "$Folder\LICENSE" -Force

        $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
        $shortcut.TargetPath = $exe
        $shortcut.WorkingDirectory = $Folder
        $shortcut.Description = 'Say it, and Claude does it'
        $shortcut.Save()
    }
    finally { Remove-Item $temp -Recurse -Force }

    if ($open) { Write-Host 'The new version is ready. Start Glide once more, and it changes over by itself.' }
    else { Write-Host 'Glide is in the Start menu. When you start it, it opens your microphone and listens.' }
}
