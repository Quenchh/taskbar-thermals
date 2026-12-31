#Requires -Version 7.4
# Run after dotnet build -c Release. These checks do not open a GPU or require a specific adapter.
param([string]$AssemblyPath = (Join-Path $PSScriptRoot '../bin/Release/net8.0-windows/win-x64/TaskbarThermals.dll'))
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$adapterType = $assembly.GetType('TaskbarThermals.DisplayAdapter', $true)
$monitor = $assembly.GetType('TaskbarThermals.GpuActivityMonitor', $true)
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$selectGpu = $monitor.GetMethod('HybridGpu', $flags)
$matches = $monitor.GetMethod('Matches', $flags)

function New-Adapter([string]$id, $state = 1) {
    $power = [Nullable[uint32]]$state
    $adapterType.GetConstructors()[0].Invoke(@($id, 'GPU', [uint64]123, $power))
}

function Assert-Selection($devices, $expected) {
    $list = [Array]::CreateInstance($adapterType, $devices.Count)
    for ($i = 0; $i -lt $devices.Count; $i++) { $list.SetValue($devices[$i], $i) }
    if ($selectGpu.Invoke($null, (, $list)) -ne $expected) {
        throw "Unexpected selection for $($devices.DeviceId -join ', ')"
    }
}

function Assert-Match($device, [string]$id, [uint64]$luid, [bool]$expected) {
    if ($matches.Invoke($null, @($device, $id, $luid)) -ne $expected) {
        throw "Unexpected sensor permission for $id, LUID $luid, power $($device.PowerState)"
    }
}

$id = 'PCI\VEN_10DE&DEV_1'
$nv = New-Adapter $id
$amd = New-Adapter 'PCI\VEN_1002&DEV_2'
$intel = New-Adapter 'PCI\VEN_8086&DEV_3'
Assert-Selection @($nv, $amd) $nv
Assert-Selection @($intel, $nv) $nv
Assert-Selection @($nv, (New-Adapter 'ROOT\VEN_8086')) $null
Assert-Selection @($nv) $null
Assert-Selection @($amd, $intel) $null
Assert-Selection @($amd, $nv, (New-Adapter 'PCI\VEN_10DE&DEV_4')) $null
Assert-Match $nv $id 123 $true
Assert-Match (New-Adapter $id 4) $id 123 $false
Assert-Match (New-Adapter $id $null) $id 123 $false
Assert-Match $null $id 123 $false
Assert-Match $nv $id 0 $false
Assert-Match $nv $id 124 $false
Assert-Match $nv $amd.DeviceId 123 $false
'GPU selection and power-state checks passed.'
