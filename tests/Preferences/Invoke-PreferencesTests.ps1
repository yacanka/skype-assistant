param([string]$PreviewPath)
$ErrorActionPreference = 'Stop'
$runtime = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$temp = [IO.Path]::GetTempPath()
$exe = Join-Path $temp ('skype-preferences-' + [guid]::NewGuid().ToString('N') + '.exe')
$references = 'WindowsBase','UIAutomationClient','UIAutomationTypes' | ForEach-Object {
    '/reference:' + (Join-Path $runtime ("WPF\" + $_ + ".dll"))
}
$sources = (Get-ChildItem -File -Recurse (Join-Path $PSScriptRoot '..\..\src')).FullName
try {
    & (Join-Path $runtime 'csc.exe') /nologo /langversion:5 /platform:x64 /codepage:65001 /reference:System.Configuration.dll /main:SkypeAssistant.PreferencesTests "/out:$exe" @references @sources (Join-Path $PSScriptRoot 'PreferencesTests.cs')
    if ($LASTEXITCODE) { throw 'Preferences tests compilation failed.' }
    & $exe $PreviewPath
    if ($LASTEXITCODE) { throw 'Preferences tests failed.' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
