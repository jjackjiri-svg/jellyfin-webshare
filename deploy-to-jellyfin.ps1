$ErrorActionPreference = 'Stop'
$SshHost = 'nas2'
$DllPath = Join-Path $PSScriptRoot 'bin\Release\net10.0\Jellyfin.Plugin.Webshare.dll'
$RemoteDirectory = '~/download'
$RemoteFile = 'Jellyfin.Plugin.Webshare.dll'

if (-not (Get-Command 'scp' -ErrorAction SilentlyContinue)) {
    throw "Could not find 'scp'. Install or enable the Windows OpenSSH Client first."
}

if (-not (Test-Path -LiteralPath $DllPath -PathType Leaf)) {
    throw "Plugin DLL not found: $DllPath`nBuild the plugin in Release mode first."
}

Write-Host "Copying $RemoteFile to $SshHost`:$RemoteDirectory (existing file will be overwritten)..."
& scp -- $DllPath "${SshHost}:~/download/${RemoteFile}"
if ($LASTEXITCODE -ne 0) {
    throw "SCP failed with exit code $LASTEXITCODE."
}

Write-Host "Upload complete: $SshHost`:$RemoteDirectory/$RemoteFile"
