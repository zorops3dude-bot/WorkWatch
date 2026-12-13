param(
    [Parameter(Mandatory = $true)]
    [string]$ServerDirectory
)

$ErrorActionPreference = "Stop"
$serverExe = Join-Path $ServerDirectory "WorkWatch.Server.exe"
if (-not (Test-Path $serverExe)) {
    throw "Server executable not found: $serverExe"
}

$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("WorkWatchSmoke-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$stdout = Join-Path $testRoot "server.out.log"
$stderr = Join-Path $testRoot "server.err.log"
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
$randomBytes = New-Object byte[] 48
try { $rng.GetBytes($randomBytes) } finally { $rng.Dispose() }
$env:WorkWatch__AdminKey = [Convert]::ToBase64String($randomBytes)
[Array]::Clear($randomBytes, 0, $randomBytes.Length)
$env:WorkWatch__DatabasePath = Join-Path $testRoot "smoke.db"

$process = $null
$client = [System.Net.Http.HttpClient]::new()
$baseUrl = "http://127.0.0.1:5080/"

try {
    $process = Start-Process -FilePath $serverExe -WorkingDirectory $ServerDirectory -PassThru -NoNewWindow -RedirectStandardOutput $stdout -RedirectStandardError $stderr

    $healthy = $false
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if ($process.HasExited) {
            throw "Server exited during startup. $((Get-Content $stderr -Raw -ErrorAction SilentlyContinue))"
        }
        try {
            $health = $client.GetAsync($baseUrl + "api/health").GetAwaiter().GetResult()
            if ($health.IsSuccessStatusCode) { $healthy = $true; break }
        } catch { }
        Start-Sleep -Milliseconds 500
    }

    if (-not $healthy) { throw "Server did not become healthy within 20 seconds." }

    $badHostRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $baseUrl + "api/health")
    $badHostRequest.Headers.Host = "attacker.example"
    $badHostResponse = $client.SendAsync($badHostRequest).GetAwaiter().GetResult()
    if ([int]$badHostResponse.StatusCode -ne 400) { throw "Unexpected Host headers must be rejected." }

    $crossOriginRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/devices")
    $crossOriginRequest.Headers.Add("X-WorkWatch-Admin-Key", $env:WorkWatch__AdminKey)
    $crossOriginRequest.Headers.Add("Origin", "https://attacker.example")
    $crossOriginRequest.Content = [System.Net.Http.StringContent]::new('{"displayName":"Cross Origin Test"}', [System.Text.Encoding]::UTF8, "application/json")
    $crossOriginResponse = $client.SendAsync($crossOriginRequest).GetAwaiter().GetResult()
    if ([int]$crossOriginResponse.StatusCode -ne 403) { throw "Cross-origin browser requests must be rejected." }

    foreach ($header in @("X-Content-Type-Options", "X-Frame-Options", "Referrer-Policy", "Permissions-Policy", "Content-Security-Policy", "Cross-Origin-Opener-Policy", "Cross-Origin-Resource-Policy")) {
        if (-not $health.Headers.Contains($header)) { throw "Missing security response header: $header" }
    }
    $csp = [string]::Join(" ", $health.Headers.GetValues("Content-Security-Policy"))
    if ($csp -notmatch "script-src 'self'" -or $csp -match "script-src[^;]*unsafe-inline") {
        throw "Content Security Policy must restrict scripts to same-origin external files."
    }
    if ($csp -notmatch "style-src 'self'" -or $csp -match "style-src[^;]*unsafe-inline") {
        throw "Content Security Policy must restrict styles to same-origin external stylesheets."
    }

    $dashboardResponse = $client.GetAsync($baseUrl).GetAwaiter().GetResult()
    $dashboardHtml = $dashboardResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    if (-not $dashboardResponse.IsSuccessStatusCode -or $dashboardHtml -notmatch '<script src="/app.js" defer></script>' -or $dashboardHtml -notmatch '<link rel="stylesheet" href="/styles.css">') {
        throw "Dashboard must load its external JavaScript and stylesheet."
    }
    if (-not $dashboardResponse.Headers.CacheControl -or -not $dashboardResponse.Headers.CacheControl.NoStore) {
        throw "Dashboard HTML must include Cache-Control: no-store."
    }
    if ($dashboardHtml -match '<script>') { throw "Dashboard must not contain inline script blocks." }
    if ($dashboardHtml -match '\sstyle\s*=') { throw "Dashboard must not contain inline style attributes." }

    foreach ($asset in @("app.js", "styles.css")) {
        $assetResponse = $client.GetAsync($baseUrl + $asset).GetAwaiter().GetResult()
        if (-not $assetResponse.IsSuccessStatusCode) { throw "Dashboard asset failed to load: $asset" }
        if ($asset -eq "app.js") {
            $appJs = $assetResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if ($appJs -match '\.style\.') { throw "Dashboard JavaScript must use CSS classes instead of inline style assignments." }
            if ($appJs -match '\blocalStorage\b|\bsessionStorage\b') {
                throw "The administrator key and dashboard data must not be persisted in browser storage."
            }
            if ($appJs -match 'X-WorkWatch-Admin-Key[^\n]*\+\s*key[^\n]*[?&]') {
                throw "Administrator credentials must not be placed in request URLs."
            }
            if ($appJs -notmatch 'inactivityLimitMs=15\*60\*1000' -or $appJs -notmatch 'Dashboard automatically locked after 15 minutes of inactivity') {
                throw "Dashboard must automatically lock after 15 minutes of inactivity."
            }
            if ($appJs -notmatch 'rotate-token' -or $appJs -notmatch 'Rotate token') {
                throw "Dashboard must expose the device-token rotation control."
            }
            if (-not $appJs.Contains("historyList').textContent='Dashboard locked.") -or -not $appJs.Contains("registrationResult').replaceChildren()")) {
                throw "Locking the dashboard must clear revoked-device history and any displayed one-time device token."
            }
        }
    }

    if (-not $health.Headers.CacheControl -or -not $health.Headers.CacheControl.NoStore) {
        throw "API responses must include Cache-Control: no-store."
    }

    # Every administrator route must reject requests without the shared key.
    # This guards against accidentally leaving a management endpoint unauthenticated.
    $unauthenticatedRequests = @(
        @{ Method = [System.Net.Http.HttpMethod]::Get; Url = "api/devices"; Content = $null },
        @{ Method = [System.Net.Http.HttpMethod]::Get; Url = "api/audit"; Content = $null },
        @{ Method = [System.Net.Http.HttpMethod]::Get; Url = "api/devices/history"; Content = $null },
        @{ Method = [System.Net.Http.HttpMethod]::Post; Url = "api/devices"; Content = '{"displayName":"Unauthorised Test"}' },
        @{ Method = [System.Net.Http.HttpMethod]::Post; Url = "api/devices/test-device/rotate-token"; Content = $null },
        @{ Method = [System.Net.Http.HttpMethod]::Delete; Url = "api/devices/test-device"; Content = $null }
    )
    foreach ($route in $unauthenticatedRequests) {
        $request = [System.Net.Http.HttpRequestMessage]::new($route.Method, $baseUrl + $route.Url)
        if ($null -ne $route.Content) {
            $request.Content = [System.Net.Http.StringContent]::new(
                $route.Content, [System.Text.Encoding]::UTF8, "application/json")
        }
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        if ([int]$response.StatusCode -ne 401) {
            throw "Administrator route $($route.Method) $($route.Url) must reject unauthenticated requests."
        }
        $response.Dispose()
        $request.Dispose()
    }

    $client.DefaultRequestHeaders.Add("X-WorkWatch-Admin-Key", $env:WorkWatch__AdminKey)
    $oversizedBody = [System.Net.Http.StringContent]::new(('x' * 20000), [System.Text.Encoding]::UTF8, "application/json")
    $oversizedResponse = $client.PostAsync($baseUrl + "api/devices", $oversizedBody).GetAwaiter().GetResult()
    if ([int]$oversizedResponse.StatusCode -ne 413) { throw "Requests larger than 16 KB must be rejected with HTTP 413." }

    $wrongKeyRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $baseUrl + "api/devices")
    $wrongKeyRequest.Headers.Add("X-WorkWatch-Admin-Key", "incorrect-test-key")
    $wrongKeyResponse = $client.SendAsync($wrongKeyRequest).GetAwaiter().GetResult()
    if ([int]$wrongKeyResponse.StatusCode -ne 401) { throw "Invalid administrator key should return HTTP 401." }
    $longNameJson = '{"displayName":"' + ('A' * 101) + '"}'
    $longNameContent = [System.Net.Http.StringContent]::new($longNameJson, [System.Text.Encoding]::UTF8, "application/json")
    $longNameResponse = $client.PostAsync($baseUrl + "api/devices", $longNameContent).GetAwaiter().GetResult()
    if ([int]$longNameResponse.StatusCode -ne 400) { throw "Device names longer than 100 characters must be rejected with HTTP 400." }

    $registrationJson = '{"displayName":"CI Smoke Test Laptop"}'
    $registrationContent = [System.Net.Http.StringContent]::new($registrationJson, [System.Text.Encoding]::UTF8, "application/json")
    $registrationResponse = $client.PostAsync($baseUrl + "api/devices", $registrationContent).GetAwaiter().GetResult()
    if (-not $registrationResponse.IsSuccessStatusCode) { throw "Device registration failed: $([int]$registrationResponse.StatusCode)" }
    $registration = $registrationResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($registration.deviceToken)) { throw "Registration did not return a device token." }

    $client.DefaultRequestHeaders.Remove("X-WorkWatch-Admin-Key") | Out-Null
    $heartbeatRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/heartbeat")
    $heartbeatRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $registration.deviceToken)
    $heartbeatResponse = $client.SendAsync($heartbeatRequest).GetAwaiter().GetResult()
    if (-not $heartbeatResponse.IsSuccessStatusCode) { throw "Device heartbeat failed: $([int]$heartbeatResponse.StatusCode)" }

    $client.DefaultRequestHeaders.Add("X-WorkWatch-Admin-Key", $env:WorkWatch__AdminKey)
    $rotateResponse = $client.PostAsync($baseUrl + "api/devices/" + $registration.id + "/rotate-token", $null).GetAwaiter().GetResult()
    if (-not $rotateResponse.IsSuccessStatusCode) { throw "Device token rotation failed: $([int]$rotateResponse.StatusCode)" }
    $rotated = $rotateResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($rotated.deviceToken)) { throw "Token rotation did not return a replacement token." }

    $client.DefaultRequestHeaders.Remove("X-WorkWatch-Admin-Key") | Out-Null
    $oldTokenRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/heartbeat")
    $oldTokenRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $registration.deviceToken)
    $oldTokenResponse = $client.SendAsync($oldTokenRequest).GetAwaiter().GetResult()
    if ([int]$oldTokenResponse.StatusCode -ne 401) { throw "The previous token must stop working immediately after rotation." }

    $newTokenRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/heartbeat")
    $newTokenRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $rotated.deviceToken)
    $newTokenResponse = $client.SendAsync($newTokenRequest).GetAwaiter().GetResult()
    if (-not $newTokenResponse.IsSuccessStatusCode) { throw "Replacement device token should be accepted." }

    $client.DefaultRequestHeaders.Add("X-WorkWatch-Admin-Key", $env:WorkWatch__AdminKey)
    $devicesResponse = $client.GetAsync($baseUrl + "api/devices").GetAwaiter().GetResult()
    $devices = $devicesResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (-not $devicesResponse.IsSuccessStatusCode -or @($devices).Count -ne 1 -or -not $devices[0].online) {
        throw "Device list did not show the registered device as online."
    }

    $auditResponse = $client.GetAsync($baseUrl + "api/audit").GetAwaiter().GetResult()
    $events = $auditResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (-not $auditResponse.IsSuccessStatusCode -or @($events).Count -lt 2) {
        throw "Audit endpoint did not return expected registration and failed-authentication events."
    }
    $types = @($events | ForEach-Object { $_.eventType })
    if ($types -notcontains "device_registered" -or $types -notcontains "admin_auth_failed" -or $types -notcontains "device_token_rotated") {
        throw "Audit log is missing expected event types."
    }

    $revokeResponse = $client.DeleteAsync($baseUrl + "api/devices/" + $registration.id).GetAwaiter().GetResult()
    if (-not $revokeResponse.IsSuccessStatusCode) { throw "Device revocation failed: $([int]$revokeResponse.StatusCode)" }

    $revokedHeartbeatRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/heartbeat")
    $revokedHeartbeatRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $rotated.deviceToken)
    $revokedHeartbeat = $client.SendAsync($revokedHeartbeatRequest).GetAwaiter().GetResult()
    if ([int]$revokedHeartbeat.StatusCode -ne 401) { throw "A revoked device token should return HTTP 401." }

    $afterRevokeResponse = $client.GetAsync($baseUrl + "api/devices").GetAwaiter().GetResult()
    $afterRevoke = $afterRevokeResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (-not $afterRevokeResponse.IsSuccessStatusCode -or @($afterRevoke).Count -ne 0) {
        throw "Revoked device should no longer appear in the device list."
    }

    $historyResponse = $client.GetAsync($baseUrl + "api/devices/history").GetAwaiter().GetResult()
    $history = $historyResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (-not $historyResponse.IsSuccessStatusCode -or @($history).Count -ne 1 -or $history[0].id -ne $registration.id -or -not $history[0].revokedUtc) {
        throw "Revoked device history must retain the revoked device and its timestamp."
    }

    $finalAuditResponse = $client.GetAsync($baseUrl + "api/audit").GetAwaiter().GetResult()
    $finalEvents = $finalAuditResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (@($finalEvents | ForEach-Object { $_.eventType }) -notcontains "device_revoked") {
        throw "Audit log is missing device_revoked."
    }
    if (@($finalEvents | Where-Object { $_.eventType -eq "device_revoked" -and $_.targetDeviceId -eq $registration.id }).Count -ne 1) {
        throw "Revocation audit history must retain the revoked device ID."
    }

    $repeatRevoke = $client.DeleteAsync($baseUrl + "api/devices/" + $registration.id).GetAwaiter().GetResult()
    if ([int]$repeatRevoke.StatusCode -ne 404) {
        throw "A previously revoked device must not be revocable a second time."
    }

    Write-Host "PASS: health, strict CSP, request-size limits, input validation, admin authentication, registration, heartbeat, online status, audit history, device-token rotation, soft revocation, revoked-device history, and revoked-token rejection."
}
finally {
    $client.Dispose()
    if ($process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
        $process.WaitForExit()
    }
    Remove-Item Env:WorkWatch__AdminKey -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__DatabasePath -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}
