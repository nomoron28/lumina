$ErrorActionPreference = 'Stop'
Install-ChocolateyPackage -PackageName 'lumina' -FileType 'exe' `
  -Url64bit 'https://github.com/nomoron28/lumina/releases/download/v0.4.0/Lumina-0.4.0-setup.exe' `
  -Checksum64 '31D4E5327658ECB921B57E13B5027D545AAE514D9D25B6E956103B1959A934AC' -ChecksumType64 'sha256' `
  -SilentArgs '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ALLUSERS' -ValidExitCodes @(0)
