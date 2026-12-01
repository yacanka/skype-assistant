$ErrorActionPreference = 'Stop'
$runtime = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$exe = Join-Path ([IO.Path]::GetTempPath()) ('skype-flow-test-' + [guid]::NewGuid().ToString('N') + '.exe')
$src = Join-Path $PSScriptRoot '..\..\src'
try {
    & (Join-Path $runtime 'csc.exe') /nologo /langversion:5 /codepage:65001 "/out:$exe" (Join-Path $src 'Capture\WatchReading.cs') (Join-Path $src 'IncomingMessages.cs') (Join-Path $src 'AutomaticReplies.cs') (Join-Path $PSScriptRoot 'AutomaticFlowTests.cs')
    if ($LASTEXITCODE) { throw 'Automatic flow tests compilation failed.' }
    & $exe
    if ($LASTEXITCODE) { throw 'Automatic flow tests failed.' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
