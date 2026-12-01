param([switch]$WithUI)
$ErrorActionPreference = 'Stop'
$runtime = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$exe = Join-Path ([IO.Path]::GetTempPath()) ('skype-capture-test-' + [guid]::NewGuid().ToString('N') + '.exe')
$references = 'WindowsBase','UIAutomationClient','UIAutomationTypes','PresentationCore','PresentationFramework' | ForEach-Object {
    '/reference:' + (Join-Path $runtime ("WPF\" + $_ + ".dll"))
}
$sources = (Get-ChildItem -File (Join-Path $PSScriptRoot '..\..\src\Capture\*.cs')).FullName
try {
    & (Join-Path $runtime 'csc.exe') /nologo /langversion:5 /platform:x64 /codepage:65001 /r:System.Xaml.dll "/out:$exe" @references @sources (Join-Path $PSScriptRoot 'CaptureTests.cs')
    if ($LASTEXITCODE) { throw 'Capture tests compilation failed.' }
    if ($WithUI) { & $exe --ui } else { & $exe }
    if ($LASTEXITCODE) { throw 'Capture tests failed.' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
