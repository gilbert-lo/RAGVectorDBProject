#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs or updates the RAG app (a `dotnet publish` folder) as an IIS site.

.DESCRIPTION
    Safe to re-run: the first run creates the app pool and site, later runs update the files.
      1. (optional) Installs the .NET 10 Hosting Bundle and restarts IIS
      2. Creates the app pool (No Managed Code, no idle shutdown)
      3. Takes the site offline (app_offline.htm), copies the published files, brings it back
      4. Creates the site with an HTTP binding on the given port
      5. (optional) Stores settings from a KEY=VALUE file (e.g. ragapi.env) as environment
         variables in IIS's applicationHost.config, NOT in the site folder. Values are never printed.
         (optional) Removes settings that are no longer used (-RemoveSettings).
      6. Recycles the pool and checks /api/health

.EXAMPLE
    dotnet publish WebAPI -c Release -o publish
    .\deploy\install-iis.ps1 -PublishPath .\publish -EnvFile .\ragapi.env -InstallHostingBundle

.EXAMPLE
    # Update, and drop settings an older version used
    .\deploy\install-iis.ps1 -PublishPath .\publish -EnvFile .\ragapi.env -RemoveSettings Chroma__ApiKey,Chroma__TenantId
#>
param(
    [Parameter(Mandatory)] [string] $PublishPath,
    [string] $SiteName = "RagSite",
    [int]    $Port = 8090,
    [string] $SitePath = "C:\inetpub\RagSite",
    [string] $EnvFile,
    [string[]] $RemoveSettings,
    [switch] $InstallHostingBundle,
    [string] $LogPath
)

$ErrorActionPreference = 'Stop'
if ($LogPath) { Start-Transcript -Path $LogPath -Force | Out-Null }

$appcmd = "$env:windir\system32\inetsrv\appcmd.exe"
$pool   = "${SiteName}Pool"

function Invoke-AppCmd {
    $out = & $appcmd @args 2>&1
    if ($LASTEXITCODE -ne 0) { throw "appcmd $($args[0]) $($args[1]) failed: $out" }
    $out
}
function Test-AppCmdObject([string]$kind, [string]$name) {
    $out = & $appcmd list $kind $name 2>&1
    return ($LASTEXITCODE -eq 0 -and $out)
}

try {
    $PublishPath = (Resolve-Path $PublishPath).Path
    if (-not (Test-Path (Join-Path $PublishPath 'WebAPI.dll'))) { throw "WebAPI.dll not found in $PublishPath - run dotnet publish first." }
    if (-not (Test-Path (Join-Path $PublishPath 'wwwroot\index.html'))) { throw "wwwroot\index.html missing in $PublishPath - the frontend wasn't published." }

    # --- 1. Hosting bundle --------------------------------------------------
    if ($InstallHostingBundle) {
        Write-Host "==> Installing .NET 10 Hosting Bundle (skipped if already installed)"
        winget install --id Microsoft.DotNet.HostingBundle.10 --exact --silent --accept-source-agreements --accept-package-agreements | Out-Host
        # 0 = installed; 0x8A15002B = already installed / no newer version
        if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne -1978335189) { throw "Hosting Bundle install failed (winget exit $LASTEXITCODE)" }
        Write-Host "==> Restarting IIS so it loads the new ASP.NET Core Module"
        net stop was /y | Out-Host
        net start w3svc | Out-Host
    }

    # --- 2. App pool --------------------------------------------------------
    if (-not (Test-AppCmdObject apppool $pool)) {
        Write-Host "==> Creating app pool $pool"
        Invoke-AppCmd add apppool /name:$pool /managedRuntimeVersion:"" /managedPipelineMode:Integrated | Out-Null
    }
    # No idle shutdown: upload sessions live in memory
    Invoke-AppCmd set apppool $pool /processModel.idleTimeout:00:00:00 | Out-Null

    # --- 3. Files -----------------------------------------------------------
    $siteExists = Test-AppCmdObject site $SiteName
    New-Item -ItemType Directory -Force -Path $SitePath | Out-Null
    $offline = Join-Path $SitePath 'app_offline.htm'
    if ($siteExists) {
        Write-Host "==> Taking site offline for the update"
        Set-Content -Path $offline -Value '<html><body><h3>Updating, back in a moment...</h3></body></html>' -Encoding UTF8
        Start-Sleep -Seconds 3   # let ANCM shut the app down and release file locks
    }

    Write-Host "==> Copying files to $SitePath"
    robocopy $PublishPath $SitePath /MIR /XF app_offline.htm /XD logs /NFL /NDL /NJH /NJS /NP | Out-Host
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE" }

    New-Item -ItemType Directory -Force -Path (Join-Path $SitePath 'logs') | Out-Null
    icacls $SitePath /grant "IIS AppPool\${pool}:(OI)(CI)RX" | Out-Null
    icacls (Join-Path $SitePath 'logs') /grant "IIS AppPool\${pool}:(OI)(CI)M" | Out-Null

    # --- 4. Site ------------------------------------------------------------
    if (-not $siteExists) {
        Write-Host "==> Creating site $SiteName on port $Port"
        Invoke-AppCmd add site /name:$SiteName /physicalPath:$SitePath /bindings:"http/*:${Port}:" | Out-Null
    }
    Invoke-AppCmd set app "$SiteName/" /applicationPool:$pool | Out-Null

    # --- 5. Secrets -> applicationHost.config --------------------------------
    if ($EnvFile) {
        Write-Host "==> Storing settings from $(Split-Path $EnvFile -Leaf) in applicationHost.config"
        $pairs = Get-Content $EnvFile | Where-Object { $_ -match '^\s*[^#\s][^=]*=' }
        foreach ($line in $pairs) {
            $name, $value = $line -split '=', 2
            $name = $name.Trim(); $value = $value.Trim()
            if ($value -match "['\]`"]") { throw "The value of $name contains a quote or ']' which appcmd can't store safely." }
            # Remove any old value first (ignore 'not found'), then add - output discarded so values never reach the log
            & $appcmd set config $SiteName -section:system.webServer/aspNetCore /-"environmentVariables.[name='$name']" /commit:apphost 2>&1 | Out-Null
            & $appcmd set config $SiteName -section:system.webServer/aspNetCore /+"environmentVariables.[name='$name',value='$value']" /commit:apphost 2>&1 | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "Could not store setting $name (appcmd exit $LASTEXITCODE)." }
            Write-Host "    set $name"
        }
    }

    # Split on commas too: "powershell -File" passes "A,B" as one string
    foreach ($name in ($RemoveSettings -split ',')) {
        $name = $name.Trim()
        if (-not $name) { continue }
        # Fails harmlessly when the setting isn't there
        & $appcmd set config $SiteName -section:system.webServer/aspNetCore /-"environmentVariables.[name='$name']" /commit:apphost 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0) { Write-Host "    removed $name" } else { Write-Host "    $name was not set" }
    }

    # --- 6. Start + verify --------------------------------------------------
    Remove-Item $offline -ErrorAction SilentlyContinue
    & $appcmd start apppool $pool 2>&1 | Out-Null    # "already started" is fine
    & $appcmd recycle apppool $pool 2>&1 | Out-Null  # pick up new settings
    & $appcmd start site $SiteName 2>&1 | Out-Null

    Write-Host "==> Checking http://localhost:$Port/api/health"
    $health = $null
    for ($i = 0; $i -lt 20 -and -not $health; $i++) {
        try { $health = Invoke-RestMethod "http://localhost:$Port/api/health" -TimeoutSec 10 } catch { Start-Sleep -Seconds 2 }
    }
    if ($health) {
        Write-Host "    status=$($health.status) openAi=$($health.openAi.configured) vectorStore=$($health.vectorStore.status)"
    } else {
        Write-Warning "The site didn't answer. Enable stdoutLogEnabled in $SitePath\web.config and check $SitePath\logs."
    }
    Write-Host "==> Done: http://localhost:$Port"
}
catch {
    Write-Error $_
    exit 1
}
finally {
    if ($LogPath) { Stop-Transcript | Out-Null }
}
