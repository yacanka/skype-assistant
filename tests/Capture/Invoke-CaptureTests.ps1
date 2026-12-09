param([switch]$WithUI)
$ErrorActionPreference = 'Stop'
$runtime = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('skype-capture-test-' + [guid]::NewGuid().ToString('N'))
$exe = Join-Path $temp 'CaptureTests.exe'
$shortcut = Join-Path $temp 'lync.exe'
$references = 'WindowsBase','UIAutomationClient','UIAutomationTypes','PresentationCore','PresentationFramework' | ForEach-Object {
    '/reference:' + (Join-Path $runtime ("WPF\" + $_ + ".dll"))
}
$sources = (Get-ChildItem -File (Join-Path $PSScriptRoot '..\..\src\Capture\*.cs')).FullName
New-Item -ItemType Directory -Path $temp | Out-Null
try {
    & (Join-Path $runtime 'csc.exe') /nologo /langversion:5 /platform:x64 /codepage:65001 /r:System.Xaml.dll "/out:$exe" @references @sources (Join-Path $PSScriptRoot 'CaptureTests.cs')
    if ($LASTEXITCODE) { throw 'Capture tests compilation failed.' }
    if ($WithUI) { & $exe --ui } else { & $exe }
    if ($LASTEXITCODE) { throw 'Capture tests failed.' }
    if ($WithUI) {
        # The fixture uses the Skype for Business process name and a native conversation window.
        & (Join-Path $runtime 'csc.exe') /nologo /langversion:5 /platform:x64 /codepage:65001 /r:System.Xaml.dll "/out:$shortcut" @references @sources (Join-Path $PSScriptRoot 'ShortcutWindowTests.cs')
        if ($LASTEXITCODE) { throw 'Shortcut window tests compilation failed.' }
        & $shortcut --tab-host
        if ($LASTEXITCODE) { throw 'Tab host window tests failed.' }
        & $shortcut
        if ($LASTEXITCODE) { throw 'Shortcut window tests failed.' }
    }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
    if (Test-Path -LiteralPath $shortcut) { Remove-Item -LiteralPath $shortcut }
    Remove-Item -LiteralPath $temp
}
