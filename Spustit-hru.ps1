[CmdletBinding()]
param(
    [switch]$CheckOnly,
    [switch]$ServicesOnly,
    [string]$Config
)

$ErrorActionPreference = 'Stop'
if (!$Config) { $Config = Join-Path $PSScriptRoot 'Spustit-hru.local.psd1' }
$settings = if (Test-Path -LiteralPath $Config -PathType Leaf) {
    Import-PowerShellDataFile -LiteralPath $Config
} else { @{} }

function Setting([string]$Name, [string]$DefaultValue = '') {
    if ($settings.ContainsKey($Name)) { return [string]$settings[$Name] }
    return $DefaultValue
}

function ProjectPath([string]$Candidate) {
    if ([string]::IsNullOrWhiteSpace($Candidate)) { return '' }
    $expanded = [Environment]::ExpandEnvironmentVariables($Candidate)
    if ([IO.Path]::IsPathRooted($expanded)) { return $expanded }
    return Join-Path $PSScriptRoot $expanded
}

function InstalledFile([string[]]$Candidates) {
    foreach ($candidate in $Candidates) {
        $path = ProjectPath $candidate
        if ($path -and (Test-Path -LiteralPath $path -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $path).Path
        }
    }
    return ''
}

function ServiceAddress([string]$Name, [string]$Value) {
    $address = [uri]$Value
    if (!$address.IsAbsoluteUri -or $address.Scheme -notin @('http','https') -or $address.UserInfo) {
        throw "Invalid URL for $Name. Use an HTTP(S) URL without embedded credentials."
    }
    return $address
}

function Api([string]$Url) {
    try { return Invoke-RestMethod -Uri $Url -UseBasicParsing -TimeoutSec 3 }
    catch { return $null }
}

function StartLocalService([string]$Name, [string]$Executable, [string[]]$Arguments, [string]$WorkingDirectory) {
    if (!$Executable) { return $null }
    $logs = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PlatformerAI\logs'
    [IO.Directory]::CreateDirectory($logs) | Out-Null
    $start = @{
        FilePath = $Executable
        ArgumentList = $Arguments
        WorkingDirectory = $WorkingDirectory
        WindowStyle = 'Hidden'
        PassThru = $true
        RedirectStandardOutput = (Join-Path $logs "$Name.out.log")
        RedirectStandardError = (Join-Path $logs "$Name.err.log")
    }
    return Start-Process @start
}

$projectVersion = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'ProjectSettings\ProjectVersion.txt') -TotalCount 1
$version = $projectVersion.Split(' ', [StringSplitOptions]::RemoveEmptyEntries)[-1]
$unityCommand = Get-Command Unity.exe -ErrorAction SilentlyContinue
$unity = InstalledFile @(
    (Setting 'UnityEditor'),
    "Unity\$version\Editor\Unity.exe",
    "$env:ProgramFiles\Unity\Hub\Editor\$version\Editor\Unity.exe",
    "$env:LOCALAPPDATA\Programs\Unity\Hub\Editor\$version\Editor\Unity.exe",
    $unityCommand.Source
)
if ($unity -and (Get-Item -LiteralPath $unity).VersionInfo.ProductVersion -notlike "$version*") {
    Write-Warning "Unity $version is required. Set UnityEditor to the matching executable in $Config."
    $unity = ''
}

$ollama = ServiceAddress 'Ollama' (Setting 'OllamaUrl' 'http://127.0.0.1:11434')
$sd = ServiceAddress 'Stable Diffusion' (Setting 'StableDiffusionUrl' 'http://127.0.0.1:7860')
$rembgSetting = Setting 'RembgUrl' 'http://127.0.0.1:7000'
$rembg = if ($rembgSetting -ne 'off') { ServiceAddress 'rembg' $rembgSetting }
$model = Setting 'OllamaModel' 'qwen3.5:2b-q4_K_M'
$checkpointName = Setting 'StableDiffusionCheckpoint' 'dreamshaper_8'
$env:PLATFORMER_OLLAMA_URL = $ollama.AbsoluteUri.TrimEnd('/') + '/api/chat'
$env:PLATFORMER_OLLAMA_MODEL = $model
$env:PLATFORMER_SD_URL = $sd.AbsoluteUri.TrimEnd('/')
$env:PLATFORMER_SD_CHECKPOINT = $checkpointName
$env:PLATFORMER_REMBG_URL = if ($rembg) { $rembg.AbsoluteUri.TrimEnd('/') } else { 'off' }
$env:PLATFORMER_SD_INTERRUPT = if (($settings.DedicatedStableDiffusion -eq $true) -and $sd.IsLoopback) { '1' } else { '0' }

$ollamaApi = $ollama.AbsoluteUri.TrimEnd('/') + '/api/tags'
$sdApi = $sd.AbsoluteUri.TrimEnd('/') + '/sdapi/v1/sd-models'
$rembgApi = if ($rembg) { $rembg.AbsoluteUri.TrimEnd('/') + '/api' }
$services = [ordered]@{ ollama = $null; stableDiffusion = $null; rembg = $null }

if (!$CheckOnly) {
    if ($ollama.IsLoopback -and $null -eq (Api $ollamaApi)) {
        $ollamaCommand = Get-Command ollama.exe -ErrorAction SilentlyContinue
        $ollamaExecutable = InstalledFile @(
            (Setting 'OllamaExecutable'), 'AI\Ollama\ollama.exe',
            $ollamaCommand.Source, "$env:LOCALAPPDATA\Programs\Ollama\ollama.exe"
        )
        $env:OLLAMA_HOST = $ollama.Authority
        $env:OLLAMA_NO_CLOUD = '1'
        $ollamaModels = ProjectPath (Setting 'OllamaModels')
        if ($ollamaModels) { $env:OLLAMA_MODELS = $ollamaModels }
        $gpuSettings = @{}
        if ($settings.OllamaCpuOnly -eq $true) {
            foreach ($variable in @('CUDA_VISIBLE_DEVICES', 'HIP_VISIBLE_DEVICES', 'OLLAMA_VULKAN')) {
                $gpuSettings[$variable] = [Environment]::GetEnvironmentVariable($variable)
                $value = if ($variable -eq 'OLLAMA_VULKAN') { '0' } else { '-1' }
                [Environment]::SetEnvironmentVariable($variable, $value)
            }
        }
        try { $services.ollama = StartLocalService 'ollama' $ollamaExecutable @('serve') $PSScriptRoot }
        finally {
            foreach ($variable in $gpuSettings.Keys) {
                [Environment]::SetEnvironmentVariable($variable, $gpuSettings[$variable])
            }
        }
    }

    if ($sd.IsLoopback -and $null -eq (Api $sdApi)) {
        $webui = ProjectPath (Setting 'WebUiRoot' 'AI\stable-diffusion-webui')
        $webuiPython = InstalledFile @((Setting 'WebUiPython'), (Join-Path $webui 'venv\Scripts\python.exe'))
        $weights = InstalledFile @(
            (Setting 'StableDiffusionWeights'),
            (Join-Path $webui ("models\Stable-diffusion\" + $checkpointName + '.safetensors'))
        )
        if ($webuiPython -and $weights -and (Test-Path -LiteralPath (Join-Path $webui 'launch.py') -PathType Leaf)) {
            $env:GRADIO_ANALYTICS_ENABLED = 'False'
            $env:HF_HUB_DISABLE_TELEMETRY = '1'
            $huggingFaceCache = ProjectPath (Setting 'HuggingFaceCache')
            if ($huggingFaceCache) { $env:HF_HOME = $huggingFaceCache }
            $services.stableDiffusion = StartLocalService 'stable-diffusion' $webuiPython @(
                '-u', 'launch.py', '--skip-prepare-environment', '--api', '--no-download-sd-model',
                '--port', [string]$sd.Port, '--ckpt', ('"' + $weights + '"'), '--opt-sdp-attention'
            ) $webui
            $env:PLATFORMER_SD_INTERRUPT = '1'
        }
    }

    if ($rembg -and $rembg.IsLoopback -and $null -eq (Api $rembgApi)) {
        $rembgCommand = Get-Command rembg.exe -ErrorAction SilentlyContinue
        $rembgExecutable = InstalledFile @(
            (Setting 'RembgExecutable'), 'AI\rembg\venv\Scripts\rembg.exe', $rembgCommand.Source
        )
        $rembgModels = ProjectPath (Setting 'RembgModels')
        if ($rembgModels) { $env:U2NET_HOME = $rembgModels }
        $services.rembg = StartLocalService 'rembg' $rembgExecutable @(
            's', '--host', '127.0.0.1', '--port', [string]$rembg.Port, '--no-ui', '--max-sessions', '1'
        ) $PSScriptRoot
    }
}

$known = @{ ollama = $false; stableDiffusion = $false; rembg = $false }
$clock = [Diagnostics.Stopwatch]::StartNew()
do {
    if (!$known.ollama) {
        $reply = Api $ollamaApi
        $known.ollama = $model -in $reply.models.name -or ($model + ':latest') -in $reply.models.name -or
            'mistral:7b' -in $reply.models.name
    }
    if (!$known.stableDiffusion) {
        $reply = Api $sdApi
        $known.stableDiffusion = $checkpointName -in $reply.model_name -or $checkpointName -in $reply.title
    }
    if ($rembg -and !$known.rembg) { $known.rembg = $null -ne (Api $rembgApi) }
    $waiting = $services.Keys | Where-Object { !$known[$_] -and $services[$_] -and !$services[$_].HasExited }
    if (!$waiting -or $clock.Elapsed.TotalSeconds -ge 120) { break }
    Start-Sleep -Seconds 2
} while ($true)

if ($unity) { Write-Host "Unity $version OK" } else { Write-Warning "Unity $version was not found. See Spustenie-hry.txt." }
if ($known.ollama) { Write-Host "Ollama OK. Requested model $model, optional backup mistral:7b." }
else { Write-Warning "Ollama or its configured model is unavailable. The game will use a local plan." }
if ($known.stableDiffusion) { Write-Host "Stable Diffusion OK. Checkpoint $checkpointName." }
else { Write-Warning "Stable Diffusion or checkpoint $checkpointName is unavailable. The game will use local artwork." }
if ($known.rembg) { Write-Host 'rembg OK' }
elseif (!$rembg) { Write-Host 'rembg disabled. The game will use local background removal.' }
else { Write-Warning 'rembg is unavailable. The game will use local background removal.' }

if ($CheckOnly -or $ServicesOnly) {
    if (($CheckOnly -and !$unity) -or !$known.ollama -or !$known.stableDiffusion) { exit 1 }
    exit 0
}
if (!$unity) { exit 1 }

Start-Process -FilePath $unity -ArgumentList @('-projectPath', ('"' + $PSScriptRoot + '"'),
    '-executeMethod', 'PortfolioStartup.OpenMainMenu')
Write-Host 'Unity is opening. Press Play in the MainMenu scene.'
