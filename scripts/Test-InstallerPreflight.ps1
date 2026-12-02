[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Iscc
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$output=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $output){throw 'Choose a new output directory to preserve previous fixture evidence.'}
if(-not $Iscc){
    $Iscc=@(
        (Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue).Source
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    ) | Where-Object {$_ -and (Test-Path -LiteralPath $_ -PathType Leaf)} | Select-Object -First 1
}
if(-not $Iscc){throw 'Inno Setup 6 is required for the isolated preflight fixture.'}
[void][IO.Directory]::CreateDirectory($output)
$childOutput=Join-Path $output 'native-child-x64'
& dotnet build (Join-Path $root 'tests\InstallerPreflightChild\InstallerPreflightChild.csproj') --configuration Release --output $childOutput -warnaserror
if($LASTEXITCODE -ne 0){throw 'The isolated x64 native child did not compile.'}
$nativeChild=Join-Path $childOutput 'LinkFlow.PreflightChild.exe'
& $Iscc '/Q' '/DPreflightFixture' ('/O'+$output) (Join-Path $root 'tests\InstallerPreflightFixture.iss')
if($LASTEXITCODE -ne 0){throw 'Installer preflight fixture did not compile.'}
$fixture=Join-Path $output 'LinkFlow.PreflightFixture.exe'
$report=Join-Path $output 'results.json'
$arguments='/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NATIVECHILD="'+$nativeChild+'" /REPORT="'+$report+'" /LOG="'+(Join-Path $output 'fixture.log')+'"'
$process=Start-Process -FilePath $fixture -ArgumentList $arguments -WorkingDirectory $output -WindowStyle Hidden -PassThru
try{
    if(-not $process.WaitForExit(60000)){
        $process.Kill()
        [void]$process.WaitForExit(5000)
        throw 'The owned fixture exceeded its external deadline.'
    }
    if($process.ExitCode -ne 0 -or -not(Test-Path -LiteralPath $report)){throw 'Installer preflight fixture failed; inspect the isolated report/log.'}
    $result=Get-Content -LiteralPath $report -Raw|ConvertFrom-Json
    if($result.passed -ne 28 -or $result.failed -ne 0 -or $result.productHardwareOrServiceActions -ne $false -or
        @($result.cases).Count -ne 28 -or @($result.cases|Where-Object passed -ne $true).Count -ne 0){throw 'Installer fixture did not prove all expected cases.'}
    Write-Output 'Installer preflight: 28/28 passed; x64 native process proof included; no product hardware/service actions.'
}
finally{$process.Dispose()}
