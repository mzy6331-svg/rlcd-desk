param([switch]$Preview)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $Preview -and -not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    # This window configures one local-subnet firewall rule for the companion.
    Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', ('"' + $PSCommandPath + '"'))
    exit
}
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$settingsPath = Join-Path $projectRoot '.local\settings.json'
$settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
$form = [Windows.Forms.Form]::new()
$form.Text = 'RLCD 桌面助手 · Wi-Fi 配网'
$form.ClientSize = [Drawing.Size]::new(570, 425)
$form.StartPosition = 'CenterScreen'
$form.FormBorderStyle = 'FixedDialog'
$form.MaximizeBox = $false
$form.Font = [Drawing.Font]::new('Microsoft YaHei UI', 10)
function Add-Label([string]$Text, [int]$Y) {
    $label = [Windows.Forms.Label]::new()
    $label.Text = $Text; $label.Location = [Drawing.Point]::new(22, $Y)
    $label.Size = [Drawing.Size]::new(520, 40); $form.Controls.Add($label)
}
function Add-Input([string]$Title, [int]$Y, [string]$Value) {
    $label = [Windows.Forms.Label]::new(); $label.Text = $Title
    $label.Location = [Drawing.Point]::new(22, $Y + 3); $label.Size = [Drawing.Size]::new(145, 26)
    $form.Controls.Add($label)
    $inputBox = [Windows.Forms.TextBox]::new(); $inputBox.Text = $Value
    $inputBox.Location = [Drawing.Point]::new(175, $Y); $inputBox.Size = [Drawing.Size]::new(365, 28)
    $form.Controls.Add($inputBox); return $inputBox
}
Add-Label '保持开发板 USB 连接，填写同一路由器的 2.4 GHz 网络。' 18
$ssidBox = Add-Input 'Wi-Fi 网络名' 68 ''
$passwordBox = Add-Input 'Wi-Fi 密码' 111 ''; $passwordBox.UseSystemPasswordChar = $true
$privateAddresses = @(Get-NetIPAddress -AddressFamily IPv4 | Where-Object {
    $_.IPAddress -match '^(10\.|192\.168\.|172\.(1[6-9]|2[0-9]|3[01])\.)' -and $_.AddressState -eq 'Preferred'
} | Sort-Object InterfaceMetric)
$suggestedAddress = if ($privateAddresses.Count) { $privateAddresses[0].IPAddress } else { '' }
$hostBox = Add-Input '电脑局域网 IPv4' 154 $suggestedAddress
$portBox = Add-Input '开发板 USB 端口' 197 $settings.usbPort
Add-Label '密码只通过 USB 写入开发板；电脑不保存 Wi-Fi 密码。配网时会短暂重启助手和开发板。' 242
$button = [Windows.Forms.Button]::new(); $button.Text = '写入并连接'
$button.Location = [Drawing.Point]::new(22, 300); $button.Size = [Drawing.Size]::new(160, 36)
$form.Controls.Add($button)
$resultLabel = [Windows.Forms.Label]::new(); $resultLabel.Location = [Drawing.Point]::new(22, 348)
$resultLabel.Size = [Drawing.Size]::new(520, 64); $resultLabel.Text = '首次连接后保留 USB，先确认 Wi-Fi 已连接电脑。'
$form.Controls.Add($resultLabel)
$timer = [Windows.Forms.Timer]::new(); $timer.Interval = 2000
$script:pollCount = 0
$timer.Add_Tick({
    $script:pollCount++
    try {
        $state = Invoke-RestMethod ('http://127.0.0.1:' + $settings.port + '/api/state') -TimeoutSec 1
        $wifiStatus = $state.device.wifi
        $texts = @{ connected='Wi-Fi 已连接电脑。当前优先使用 USB，可在保持开发板供电时拔掉数据线测试无线显示。'; joining='正在连接 Wi-Fi…'; connecting_pc='Wi-Fi 已获取地址，正在连接电脑…'; pc_unreachable='尚未连接电脑，请检查电脑 IPv4 和局域网隔离设置。'; network_not_found='未找到网络，请检查网络名和 2.4 GHz 设置。'; wifi_disconnected='Wi-Fi 未连上或已断开，请检查密码与信号。'; storage_error='开发板配置存储不可用，请返回开发任务排查。' }
        if ($texts.ContainsKey([string]$wifiStatus)) { $resultLabel.Text = $texts[[string]$wifiStatus] }
        if ($wifiStatus -eq 'connected') { $timer.Stop(); $button.Enabled = $true }
    } catch { $resultLabel.Text = '正在等待电脑助手和开发板恢复连接…' }
    if ($script:pollCount -ge 30) { $timer.Stop(); $button.Enabled = $true; $resultLabel.Text += ' 可修改后重新写入。' }
})
$button.Add_Click({
    $process = $null
    $restartNeeded = $false
    try {
        $ssid = $ssidBox.Text; $password = $passwordBox.Text; $hostAddress = $hostBox.Text.Trim(); $serialPort = $portBox.Text.Trim().ToUpperInvariant()
        $ssidBytes = [Text.Encoding]::UTF8.GetByteCount($ssid); $passwordBytes = [Text.Encoding]::UTF8.GetByteCount($password)
        $parsedAddress = $null
        if ($ssidBytes -lt 1 -or $ssidBytes -gt 32) { throw '网络名需为 1–32 个 UTF-8 字节。' }
        if ($passwordBytes -lt 8 -or $passwordBytes -gt 63) { throw '此版本支持 WPA2/WPA3 个人网络，密码需为 8–63 个 UTF-8 字节。' }
        if (-not [Net.IPAddress]::TryParse($hostAddress, [ref]$parsedAddress) -or $hostAddress -notmatch '^(10\.|192\.168\.|172\.(1[6-9]|2[0-9]|3[01])\.)') { throw '请填写电脑实际使用的局域网 IPv4。' }
        if ($serialPort -notmatch '^COM[0-9]+$') { throw '串口格式应为 COM3。' }
        $button.Enabled = $false; $timer.Stop(); $resultLabel.Text = '正在写入配置，请保持 USB 连接…'; [Windows.Forms.Application]::DoEvents()
        & (Join-Path $PSScriptRoot 'Stop.ps1'); $restartNeeded = $true
        Start-Sleep -Seconds 3
        $python = Join-Path $projectRoot '.tools\espressif\python_env\idf5.5_py3.12_env\Scripts\python.exe'
        $helper = Join-Path $PSScriptRoot 'Provision-Wifi.py'
        $info = [Diagnostics.ProcessStartInfo]::new($python, ('"' + $helper + '"'))
        $info.UseShellExecute = $false; $info.CreateNoWindow = $true
        $info.RedirectStandardInput = $true; $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
        $info.EnvironmentVariables['PYTHONUTF8'] = '1'
        $process = [Diagnostics.Process]::Start($info)
        $config = @{ serialPort=$serialPort; ssid=$ssid; password=$password; host=$hostAddress; port=$settings.port; token=$settings.deviceToken }
        # Windows PowerShell 5.1 lacks ProcessStartInfo.StandardInputEncoding.
        $bytes = [Text.Encoding]::UTF8.GetBytes(($config | ConvertTo-Json -Compress) + "`n")
        $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length); $process.StandardInput.Close()
        [Array]::Clear($bytes, 0, $bytes.Length)
        $config.password = ''; $password = ''; $passwordBox.Clear()
        if (-not $process.WaitForExit(15000)) { $process.Kill(); throw '开发板未及时响应，请确认已刷入支持 Wi-Fi 的固件。' }
        $reply = $process.StandardOutput.ReadToEnd().Trim()
        if ($process.ExitCode -ne 0 -or $reply -ne 'saved') { throw '未收到写入确认。请检查 USB 端口、固件版本，或关闭占用串口的其他程序。' }
        $dotnet = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
        $ruleName = 'RLCD-Desk-LocalSubnet-' + $settings.port
        if (-not (Get-NetFirewallRule -Name $ruleName -ErrorAction SilentlyContinue)) {
            New-NetFirewallRule -Name $ruleName -DisplayName 'RLCD 桌面助手 · 局域网设备' -Direction Inbound -Action Allow -Profile Any -Protocol TCP -LocalPort $settings.port -RemoteAddress LocalSubnet -Program $dotnet | Out-Null
        }
        $settings | Add-Member -NotePropertyName enableLan -NotePropertyValue $true -Force
        $settings | Add-Member -NotePropertyName usbPort -NotePropertyValue $serialPort -Force
        [IO.File]::WriteAllText($settingsPath, ($settings | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
        $resultLabel.Text = '配置已写入，正在等待 Wi-Fi 连接…'
        $script:pollCount = 0; $timer.Start()
    } catch {
        $resultLabel.Text = $_.Exception.Message; $button.Enabled = $true
    } finally {
        if ($process) { $process.Dispose() }
        if ($restartNeeded) { & (Join-Path $PSScriptRoot 'Start.ps1') -Background }
    }
})
$form.Add_FormClosed({ $timer.Stop(); $timer.Dispose() })
if ($Preview) {
    $form.StartPosition = 'Manual'; $form.Location = [Drawing.Point]::new(-32000, -32000)
    $form.ShowInTaskbar = $false; $form.Show(); [Windows.Forms.Application]::DoEvents()
    $bitmap = [Drawing.Bitmap]::new($form.Width, $form.Height)
    $form.DrawToBitmap($bitmap, [Drawing.Rectangle]::new(0, 0, $form.Width, $form.Height))
    $bitmap.Save((Join-Path $projectRoot '.local\wifi-setup-preview.png'))
    $bitmap.Dispose(); $form.Close(); $form.Dispose()
} else { [void]$form.ShowDialog() }
