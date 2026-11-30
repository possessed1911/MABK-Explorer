$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dir = $PSScriptRoot
$libDll = Join-Path $dir 'MabkLib.dll'
$outExe = Join-Path $dir 'MabkExplorer.exe'
$cliExe = Join-Path $dir 'mabk.exe'

& $csc /nologo /target:library /platform:anycpu `
    "/out:$libDll" `
    /r:System.Web.Extensions.dll `
    /r:System.Numerics.dll `
    (Join-Path $dir 'MabkLib.cs')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $csc /nologo /target:winexe /platform:anycpu `
    "/out:$outExe" `
    /r:System.Windows.Forms.dll `
    /r:System.Drawing.dll `
    /r:System.Web.Extensions.dll `
    "/r:$libDll" `
    (Join-Path $dir 'MabkExplorer.cs')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $csc /nologo /target:exe /platform:anycpu `
    "/out:$cliExe" `
    /r:System.Web.Extensions.dll `
    "/r:$libDll" `
    (Join-Path $dir 'mabk.cs')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Get-ChildItem $dir -File | Select-Object Name, Length
