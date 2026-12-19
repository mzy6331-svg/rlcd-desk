# Rust-based Codex does not automatically inherit Windows' manual proxy.
# Keep explicit environment settings; scope this fallback to the current process.
if (-not $env:HTTPS_PROXY) {
    $proxy = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue
    if ($proxy.ProxyEnable -eq 1 -and $proxy.ProxyServer -match '^([a-zA-Z0-9.-]+):(\d+)$') {
        $env:HTTPS_PROXY = 'http://' + $proxy.ProxyServer
        if (-not $env:HTTP_PROXY) { $env:HTTP_PROXY = $env:HTTPS_PROXY }
        if (-not $env:NO_PROXY) { $env:NO_PROXY = 'localhost,127.0.0.1,::1' }
    }
}
