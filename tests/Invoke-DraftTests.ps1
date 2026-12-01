$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$runner = Join-Path ([IO.Path]::GetTempPath()) ('SkypeDraftTests-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    $sources = (Join-Path $PSScriptRoot 'DraftTests.cs'), (Join-Path $PSScriptRoot '..\src\DraftForm.cs')
    & $compiler /nologo /codepage:65001 /target:exe /platform:x64 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/out:$runner" @sources
    if ($LASTEXITCODE) { throw 'Draft tests could not be compiled.' }
    & $runner
    if ($LASTEXITCODE) { throw 'Draft tests failed.' }
}
finally {
    if (Test-Path -LiteralPath $runner) { Remove-Item -LiteralPath $runner }
}
