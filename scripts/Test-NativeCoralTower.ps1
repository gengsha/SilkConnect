[CmdletBinding()]
param(
    [string]$HostProfile = 'native-bell-a',
    [string]$GuestProfile = 'native-bell-b',
    [int]$Port = 28572,
    [switch]$UsePrebuilt
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CoralTowerCase.ps1')
$profiles = @($HostProfile, $GuestProfile)
$started = [Collections.Generic.List[string]]::new()
try {
    $roomCase = Initialize-RoomTestCase $profiles $fixtures $Port 'coral-full' $fixture $false $started -SkipBuild ([bool]$UsePrebuilt) -SequentialJoin $true
    Test-CoralTowerFlow
} finally {
    Stop-RoomTestClients $started
}
