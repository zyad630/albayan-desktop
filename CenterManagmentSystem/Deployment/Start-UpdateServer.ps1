# Start-UpdateServer.ps1
# A lightweight, zero-dependency HTTP server for hosting Velopack updates over Tailscale VPN.

$port = 5000
$updatesFolder = Join-Path $PSScriptRoot "updates"

if (-not (Test-Path $updatesFolder)) {
    New-Item -ItemType Directory -Path $updatesFolder -Force | Out-Null
}

# Auto-detect Tailscale IP address
$tailscaleIp = (Get-NetIPAddress | Where-Object { $_.InterfaceAlias -like "*Tailscale*" -and $_.AddressFamily -eq "InterNetwork" }) | Select-Object -First 1 -ExpandProperty IPAddress

if (-not $tailscaleIp) {
    # Fallback to all local IPs or active network card IP
    $tailscaleIp = (Get-NetIPAddress | Where-Object { $_.AddressState -eq "Preferred" -and $_.AddressFamily -eq "InterNetwork" -and $_.IPAddress -notlike "127.*" }) | Select-Object -First 1 -ExpandProperty IPAddress
}

$url = "http://$($tailscaleIp):$port/"
$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add($url)

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "🚀 Velopack Update Server is starting..." -ForegroundColor Green
Write-Host "📂 Serving updates from: $updatesFolder" -ForegroundColor Yellow
Write-Host "🌐 Listening on Tailscale URL: $url" -ForegroundColor Green
Write-Host "👉 Enter this URL in your application settings!" -ForegroundColor Cyan
Write-Host "Press [Ctrl + C] to stop the server at any time." -ForegroundColor Red
Write-Host "==========================================================" -ForegroundColor Cyan

try {
    $listener.Start()
} catch {
    Write-Host "❌ Error: Failed to start listener. Make sure you run PowerShell as Administrator or that port $port is not in use." -ForegroundColor Red
    Write-Host $_.Exception.Message -ForegroundColor DarkRed
    Exit
}

while ($listener.IsListening) {
    try {
        $context = $listener.GetContext()
        $request = $context.Request
        $response = $context.Response
        
        $relativeUrl = $request.Url.LocalPath.TrimStart('/')
        
        # Security check to prevent directory traversal
        if ($relativeUrl -like "..*" -or $relativeUrl -like "*/*") {
            $response.StatusCode = 400
            $response.Close()
            continue
        }
        
        # Default route to show status or file name
        if ([string]::IsNullOrWhiteSpace($relativeUrl)) {
            $response.ContentType = "text/html; charset=utf-8"
            $html = "<html><head><title>AlBayan Update Server</title></head><body style='font-family:sans-serif;text-align:center;padding:50px;'>"
            $html += "<h1 style='color:#2e7d32;'>🚀 AlBayan Velopack Update Server</h1>"
            $html += "<p>Server is running and listening successfully over Tailscale VPN!</p>"
            $html += "<p><b>Server URL:</b> <code style='background:#f5f5f5;padding:5px 10px;border-radius:4px;'>$url</code></p>"
            $html += "<h3>Available Files:</h3><ul style='list-style:none;padding:0;'>"
            
            $files = Get-ChildItem $updatesFolder
            if ($files.Count -eq 0) {
                $html += "<li style='color:gray;'>No update files found yet. Place your Velopack releases inside the 'updates' directory!</li>"
            } else {
                $files | ForEach-Object {
                    $html += "<li>📄 $($_.Name) ($([Math]::Round($_.Length / 1MB, 2)) MB)</li>"
                }
            }
            $html += "</ul></body></html>"
            $buffer = [System.Text.Encoding]::UTF8.GetBytes($html)
            $response.ContentLength64 = $buffer.Length
            $response.OutputStream.Write($buffer, 0, $buffer.Length)
            $response.Close()
            Write-Host "[$(Get-Date -Format 'HH:mm:ss')] 🌐 Accessed Root Dashboard from $($request.RemoteEndPoint)" -ForegroundColor Gray
            continue
        }
        
        $filePath = [System.IO.Path]::Combine($updatesFolder, $relativeUrl)
        
        if (Test-Path $filePath) {
            $fileExtension = [System.IO.Path]::GetExtension($filePath).ToLower()
            
            # Setup correct MIME Types for Velopack
            switch ($fileExtension) {
                ".nupkg" { $response.ContentType = "application/octet-stream" }
                default  { $response.ContentType = "text/plain; charset=utf-8" }
            }
            
            $fileBytes = [System.IO.File]::ReadAllBytes($filePath)
            $response.ContentLength64 = $fileBytes.Length
            $response.OutputStream.Write($fileBytes, 0, $fileBytes.Length)
            $response.Close()
            
            Write-Host "[$(Get-Date -Format 'HH:mm:ss')] ✅ Served file: $relativeUrl ($([Math]::Round($fileBytes.Length / 1MB, 2)) MB) to $($request.RemoteEndPoint)" -ForegroundColor Green
        } else {
            $response.StatusCode = 404
            $response.Close()
            Write-Host "[$(Get-Date -Format 'HH:mm:ss')] ❌ File Not Found: $relativeUrl (Requested by $($request.RemoteEndPoint))" -ForegroundColor Red
        }
    } catch {
        Write-Host "⚠️ Warning: Error processing request: $_" -ForegroundColor Yellow
    }
}
