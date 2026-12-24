param([Parameter(Mandatory=$true)][string]$BinaryPath)
$ErrorActionPreference = "Stop"
$command = '"' + $BinaryPath + '" "%1"'
New-Item -Path "HKCU:\Software\Classes\attoy" -Force | Out-Null
Set-ItemProperty -Path "HKCU:\Software\Classes\attoy" -Name "(Default)" -Value "URL:Attoy Protocol"
Set-ItemProperty -Path "HKCU:\Software\Classes\attoy" -Name "URL Protocol" -Value ""
New-Item -Path "HKCU:\Software\Classes\attoy\shell\open\command" -Force | Out-Null
Set-ItemProperty -Path "HKCU:\Software\Classes\attoy\shell\open\command" -Name "(Default)" -Value $command
New-Item -Path "HKCU:\Software\Classes\.xsh" -Force | Out-Null
Set-ItemProperty -Path "HKCU:\Software\Classes\.xsh" -Name "(Default)" -Value "Attoy.Xsh"
New-Item -Path "HKCU:\Software\Classes\Attoy.Xsh\shell\open\command" -Force | Out-Null
Set-ItemProperty -Path "HKCU:\Software\Classes\Attoy.Xsh\shell\open\command" -Name "(Default)" -Value $command
Write-Host "Registered attoy:// and .xsh for current user."
