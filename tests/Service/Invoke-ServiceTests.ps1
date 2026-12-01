$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$temp = Join-Path $PSScriptRoot ('skype-service-tests-' + [Guid]::NewGuid().ToString('N'))
$deploy = Join-Path $temp 'Outlook'
New-Item -ItemType Directory -Path $deploy -Force | Out-Null
try {
    $dependency = Join-Path $deploy 'FakeDependency.dll'
    $addon = Join-Path $deploy 'Ask.ai.dll'
    $exe = Join-Path $temp 'ServiceTests.exe'
    $key = Join-Path $temp 'fixture.snk'
    $parameters = [System.Security.Cryptography.CspParameters]::new()
    $parameters.KeyNumber = [System.Security.Cryptography.KeyNumber]::Signature
    $rsa = [System.Security.Cryptography.RSACryptoServiceProvider]::new(1024, $parameters)
    try {
        $rsa.PersistKeyInCsp = $false
        [IO.File]::WriteAllBytes($key, $rsa.ExportCspBlob($true))
    } finally { $rsa.Dispose() }
    & $compiler /nologo /langversion:5 /target:library "/keyfile:$key" "/out:$dependency" (Join-Path $PSScriptRoot 'FakeDependency.cs')
    if ($LASTEXITCODE) { throw 'Fake dependency build failed.' }
    & $compiler /nologo /langversion:5 /target:library "/out:$addon" "/reference:$dependency" (Join-Path $PSScriptRoot 'FakeTransport.cs')
    if ($LASTEXITCODE) { throw 'Fake provider build failed.' }
    & $compiler /nologo /langversion:5 /target:library /define:DEPLOYED "/keyfile:$key" "/out:$dependency" (Join-Path $PSScriptRoot 'FakeDependency.cs')
    if ($LASTEXITCODE) { throw 'Deployment dependency build failed.' }
    $token = ([BitConverter]::ToString([Reflection.AssemblyName]::GetAssemblyName($dependency).GetPublicKeyToken())).Replace('-', '').ToLowerInvariant()
    $config = $addon + '.config'
    [IO.File]::WriteAllText($config, @"
<configuration><runtime><assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1">
  <dependentAssembly><assemblyIdentity name="FakeDependency" publicKeyToken="$token" culture="neutral"/>
  <bindingRedirect oldVersion="1.0.0.0" newVersion="2.0.0.0"/></dependentAssembly>
</assemblyBinding></runtime></configuration>
"@)
    & $compiler /nologo /langversion:5 /reference:System.Xml.Linq.dll "/out:$exe" (Join-Path $PSScriptRoot 'ReplyServiceTests.cs') (Join-Path $PSScriptRoot '..\..\src\Service\ReplyService.cs')
    if ($LASTEXITCODE) { throw 'Service tests build failed.' }
    Move-Item -LiteralPath $config -Destination ($config + '.unused')
    & $exe $addon missing-redirect
    if ($LASTEXITCODE) { throw 'Missing dependency redirect test failed.' }
    Move-Item -LiteralPath ($config + '.unused') -Destination $config
    & $exe $addon selected
    if ($LASTEXITCODE) { throw 'Selected DLL test failed.' }
    Copy-Item -LiteralPath $addon,$dependency,$config -Destination $temp
    & $exe $addon default
    if ($LASTEXITCODE) { throw 'Default DLL test failed.' }
}
finally {
    $root = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')
    $target = [IO.Path]::GetFullPath($temp)
    if ([IO.Path]::GetDirectoryName($target) -eq $root -and [IO.Path]::GetFileName($target) -match '^skype-service-tests-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
