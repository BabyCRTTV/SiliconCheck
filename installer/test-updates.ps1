param(
    [Parameter(Mandatory)][string]$InstallDirectory,
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$TestDirectory
)

$ErrorActionPreference = 'Stop'
$registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SiliconCheck'
$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$fixtures = Join-Path (Split-Path $TestDirectory) 'SiliconCheckUpdateFixtures'
$old = Join-Path $fixtures 'previous-app'
dotnet build src/SiliconCheck/SiliconCheck.csproj -c Release -r win-x64 -o $old -p:Version=0.0.1 -p:RestoreLockedMode=true
if ($LASTEXITCODE -ne 0) { throw 'The previous-version test build failed.' }

function Find-SiliconCheck($Executable) {
    Get-Process -Name SiliconCheck -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $Executable } |
        Select-Object -First 1
}

function Wait-TestWindow($Process) {
    if (-not $Process) { throw 'SiliconCheck did not start.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $Process.Refresh()
        if ($Process.HasExited) { throw "SiliconCheck closed while opening with exit code $($Process.ExitCode)." }
        if ($Process.MainWindowHandle -ne [IntPtr]::Zero) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'SiliconCheck did not open its main window.'
}

function Stop-TestApp($Process) {
    if (-not $Process -or $Process.HasExited) { return }
    Wait-TestWindow $Process
    if (-not $Process.CloseMainWindow() -or -not $Process.WaitForExit(10000)) {
        throw 'SiliconCheck did not close cleanly after the update test.'
    }
}

function Test-Update($Directory, $Package, $Installed) {
    $exe = Join-Path $Directory 'SiliconCheck.exe'
    Copy-Item (Join-Path $old 'SiliconCheck.exe') $exe -Force
    $sentinel = Join-Path $Directory 'my-notes.txt'
    Set-Content -LiteralPath $sentinel -Value 'keep this personal file'
    if ($Installed) { Set-ItemProperty $registry DisplayVersion '0.0.1' }

    $folder = Join-Path "$env:LOCALAPPDATA\SiliconCheck\Updates" ([Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $folder -Force
    $previous = $null
    $runner = $null
    try {
        Copy-Item (Join-Path $Directory 'SiliconCheck.Updater.exe') $folder
        Copy-Item $Package $folder
        $previous = Start-Process $exe '--demo' -WorkingDirectory $Directory -PassThru
        Wait-TestWindow $previous

        $job = @{
            Target = $Directory
            CurrentVersion = '0.0.1'
            NewVersion = $version
            AssetName = (Split-Path $Package -Leaf)
            Digest = 'sha256:' + (Get-FileHash $Package -Algorithm SHA256).Hash
            Size = (Get-Item $Package).Length
            ParentId = $previous.Id
            ParentStartedUtc = $previous.StartTime.ToUniversalTime().Ticks
            Demo = $true
        }
        $job | ConvertTo-Json | Set-Content (Join-Path $folder 'job.json') -Encoding utf8NoBOM
        $runner = Start-Process (Join-Path $folder 'SiliconCheck.Updater.exe') '--quiet' -WorkingDirectory $folder -PassThru
        Start-Sleep -Milliseconds 250
        if ($runner.HasExited -or ([Reflection.AssemblyName]::GetAssemblyName($exe).Version.ToString(3) -ne '0.0.1')) {
            throw 'The update did not wait for the old app to exit.'
        }
        Stop-TestApp $previous
        if (-not $runner.WaitForExit(65000)) { throw 'The in-app updater timed out.' }
        if ($runner.ExitCode -ne 0) {
            $message = Get-Content (Join-Path $folder 'error.txt') -Raw -ErrorAction SilentlyContinue
            throw "The in-app updater failed: $message"
        }

        if (([Reflection.AssemblyName]::GetAssemblyName($exe).Version.ToString(3)) -ne $version) {
            throw 'The installed executable did not change to the new version.'
        }
        if ($Installed -and (Get-ItemPropertyValue $registry DisplayVersion) -ne $version) {
            throw 'The Windows installation entry did not get the new version.'
        }
        Wait-TestWindow (Find-SiliconCheck $exe)
        if ((Get-Content -LiteralPath $sentinel -Raw).Trim() -ne 'keep this personal file') {
            throw 'The updater altered a personal file.'
        }
        Write-Output "In-place update and restart passed for $Directory."
    } finally {
        if ($runner -and -not $runner.HasExited) { Stop-Process -Id $runner.Id -Force }
        $remaining = Find-SiliconCheck $exe
        try { Stop-TestApp $remaining }
        catch { if ($remaining -and -not $remaining.HasExited) { Stop-Process -Id $remaining.Id -Force -ErrorAction SilentlyContinue } }
        if (Test-Path (Join-Path $folder 'error.txt')) {
            Copy-Item (Join-Path $folder 'error.txt') (Join-Path $TestDirectory "update-$Installed-error.txt")
        }
        Remove-Item -LiteralPath $sentinel -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Test-Update $InstallDirectory $Setup $true
$zip = (Resolve-Path 'out/SiliconCheck-Windows-x64-Portable.zip').Path
$portable = Join-Path $fixtures 'Portable app'
Expand-Archive -LiteralPath $zip -DestinationPath $portable
Test-Update $portable $zip $false
