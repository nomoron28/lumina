$ErrorActionPreference = 'Stop'
Install-ChocolateyPackage -PackageName 'lumina' -FileType 'exe' `
  -Url64bit 'https://github.com/nomoron28/lumina/releases/download/v0.5.0/Lumina-0.5.0-setup.exe' `
  -Checksum64 '82A0B4FA2A75268E492007006915D1A63A2DC7F20AD26D39A3C28A316536A3D3' -ChecksumType64 'sha256' `
  -SilentArgs '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ALLUSERS' -ValidExitCodes @(0)
