$ErrorActionPreference = 'Stop'
$epdDir = Join-Path $PSScriptRoot 'bin'
$epdTool = Get-ChildItem -LiteralPath "$env:LOCALAPPDATA/Arduino15/packages/esp32/tools/esptool_py" -Directory |
    ForEach-Object { Get-Item -LiteralPath (Join-Path $_.FullName 'esptool.exe') -ErrorAction SilentlyContinue } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (!$epdTool) { throw 'Install the ESP32 board package in Arduino IDE first.' }
Write-Host 'ESP32-C3 Bluetooth firmware. Uploading replaces the current sketch.'
Write-Host ('Windows serial ports: ' + ([IO.Ports.SerialPort]::GetPortNames() -join ', '))
$epdPort = (Read-Host 'Enter the ESP32 USB port (e.g. COM6), or press Enter to cancel').Trim()
if (!$epdPort) { return }
if ($epdPort -notmatch '^COM[0-9]+$' -or $epdPort -notin [IO.Ports.SerialPort]::GetPortNames()) { throw 'Port not found.' }
& $epdTool.FullName --chip esp32c3 --port $epdPort --baud 460800 write-flash 0x0 "$epdDir/ble_receiver.ino.bootloader.bin" 0x8000 "$epdDir/ble_receiver.ino.partitions.bin" 0xe000 "$epdDir/boot_app0.bin" 0x10000 "$epdDir/ble_receiver.ino.bin"
if ($LASTEXITCODE -ne 0) { throw "Upload failed: $LASTEXITCODE" }
Write-Host 'Upload verified. After reboot, hold BOOT for 5 seconds to pair.'

