<#
.SYNOPSIS
    Inicia el ERP local en Windows con PostgreSQL y Redis en Docker.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\run-local.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\run-local.ps1 -ApiOnly
#>
[CmdletBinding()]
param(
    [switch] $ApiOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = $PSScriptRoot
$apiProject = 'src/Backend/ERP.Api'
$apiReadyUrl = 'https://localhost:7180/health/ready'

function Test-ApiReady {
    curl.exe --noproxy '*' --fail --silent --output NUL --max-time 2 $apiReadyUrl
    return ($LASTEXITCODE -eq 0)
}

Push-Location $root
$apiProcess = $null
try {
    & (Join-Path $root 'scripts\setup-local.ps1') -ReuseContainers

    dotnet dev-certs https --check --trust *> $null
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'Configurando el certificado HTTPS de desarrollo. Acepte el aviso de Windows si aparece.'
        dotnet dev-certs https --trust
        if ($LASTEXITCODE -ne 0) { throw 'No se pudo configurar el certificado HTTPS de desarrollo.' }
    }

    if (Test-ApiReady) {
        Write-Host 'La API ya esta disponible en https://localhost:7180.'
        if ($ApiOnly) { return }
    }
    elseif ($ApiOnly) {
        dotnet run --project $apiProject --launch-profile https
        if ($LASTEXITCODE -ne 0) { throw 'La API termino con un error. Revise la salida anterior.' }
        return
    }
    else {
        $logDir = Join-Path ([IO.Path]::GetTempPath()) ('orvix-api-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $logDir | Out-Null
        $apiProcess = Start-Process -FilePath 'dotnet' -ArgumentList 'run', '--project', $apiProject, '--launch-profile', 'https' `
            -WorkingDirectory $root -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput (Join-Path $logDir 'api.log') -RedirectStandardError (Join-Path $logDir 'api-error.log')

        Write-Host "Esperando a la API en $apiReadyUrl. Registros en $logDir"
        $deadline = (Get-Date).AddMinutes(3)
        while (-not (Test-ApiReady)) {
            if ($apiProcess.HasExited -or (Get-Date) -ge $deadline) {
                throw "La API no quedo lista. Revise api.log y api-error.log en $logDir."
            }
            Start-Sleep -Seconds 1
        }
    }

    Write-Host 'Abriendo Orvix...'
    dotnet run --project src/Frontend/ERP.Frontend
    if ($LASTEXITCODE -ne 0) { throw 'La aplicacion de escritorio termino con un error. Revise la salida anterior.' }
}
finally {
    if ($apiProcess -and -not $apiProcess.HasExited) {
        # dotnet run inicia la API como proceso hijo.
        taskkill.exe /PID $apiProcess.Id /T /F | Out-Null
    }
    Pop-Location
}
