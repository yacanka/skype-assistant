$ErrorActionPreference = 'Stop'
$runtime = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$exe = Join-Path ([IO.Path]::GetTempPath()) ('skype-incoming-test-' + [guid]::NewGuid().ToString('N') + '.exe')
$src = Join-Path $PSScriptRoot '..\..\src'
try {
    & (Join-Path $runtime 'csc.exe') /nologo /langversion:5 /platform:x64 /codepage:65001 "/out:$exe" (Join-Path $src 'Capture\WatchReading.cs') (Join-Path $src 'IncomingMessages.cs') (Join-Path $PSScriptRoot 'IncomingMessagesTests.cs')
    if ($LASTEXITCODE) { throw 'Incoming message tests compilation failed.' }
    & $exe
    if ($LASTEXITCODE) { throw 'Incoming message tests failed.' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
