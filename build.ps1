$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Push-Location $PSScriptRoot
try {
    & $compiler /nologo /platform:x64 /optimize+ /target:exe /out:ClawMode.exe ClawMode.cs
    if ($LASTEXITCODE -ne 0) { throw 'Build CLI fallita' }
    & $compiler /nologo /platform:x64 /optimize+ /define:TRAY_BUILD /target:winexe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /out:ClawModeTray.exe ClawMode.cs
    if ($LASTEXITCODE -ne 0) { throw 'Build tray fallita' }
} finally { Pop-Location }
