param(
    [Parameter(Mandatory = $true)]
    [string]$ServerDirectory
)

$ErrorActionPreference = "Stop"
$serverExe = Join-Path $ServerDirectory "WorkWatch.Server.exe"
if (-not (Test-Path $serverExe)) { throw "Server executable not found: $serverExe" }

$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("WorkWatchSmoke-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$stdout = Join-Path $testRoot "server.out.log"
$stderr = Join-Path $testRoot "server.err.log"
$env:WorkWatch__DatabasePath = Join-Path $testRoot "smoke.db"

$process = $null
$lanCertificate = $null
$lanPfxPath = $null
$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.CookieContainer = [System.Net.CookieContainer]::new()
$client = [System.Net.Http.HttpClient]::new($handler)
$viewerClient = $null
$baseUrl = "http://127.0.0.1:5080/"
$origin = "http://127.0.0.1:5080"

function Send-Request {
    param(
        [string]$Method,
        [string]$Path,
        [string]$Body = $null,
        [string]$Csrf = $null,
        [string]$RequestOrigin = $origin,
        [System.Net.Http.HttpClient]$HttpClient = $client
    )
    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), $baseUrl + $Path)
    if ($RequestOrigin) { $request.Headers.TryAddWithoutValidation("Origin", $RequestOrigin) | Out-Null }
    if ($Csrf) { $request.Headers.TryAddWithoutValidation("X-WorkWatch-CSRF", $Csrf) | Out-Null }
    if ($null -ne $Body) {
        $request.Content = [System.Net.Http.StringContent]::new($Body, [System.Text.Encoding]::UTF8, "application/json")
    }
    return $HttpClient.SendAsync($request).GetAwaiter().GetResult()
}

try {
    $process = Start-Process -FilePath $serverExe -WorkingDirectory $ServerDirectory -PassThru -NoNewWindow -RedirectStandardOutput $stdout -RedirectStandardError $stderr

    $healthy = $false
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if ($process.HasExited) { throw "Server exited during startup. $((Get-Content $stderr -Raw -ErrorAction SilentlyContinue))" }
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

    foreach ($header in @("X-Content-Type-Options", "X-Frame-Options", "Referrer-Policy", "Permissions-Policy", "Content-Security-Policy", "Cross-Origin-Opener-Policy", "Cross-Origin-Resource-Policy")) {
        if (-not $health.Headers.Contains($header)) { throw "Missing security response header: $header" }
    }
    $csp = [string]::Join(" ", $health.Headers.GetValues("Content-Security-Policy"))
    if ($csp -notmatch "script-src 'self'" -or $csp -match "script-src[^;]*unsafe-inline") { throw "CSP must restrict scripts to same-origin external files." }
    if ($csp -notmatch "style-src 'self'" -or $csp -match "style-src[^;]*unsafe-inline") { throw "CSP must restrict styles to same-origin stylesheets." }
    if ($csp -notmatch "img-src[^;]*blob:") { throw "CSP must permit temporary blob URLs used for live screen frames." }

    $dashboardResponse = $client.GetAsync($baseUrl).GetAwaiter().GetResult()
    $dashboardHtml = $dashboardResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    if (-not $dashboardResponse.IsSuccessStatusCode -or $dashboardHtml -notmatch '<script src="/app.js" defer></script>' -or $dashboardHtml -notmatch '<link rel="stylesheet" href="/styles.css">') {
        throw "Dashboard must load external JavaScript and CSS."
    }
    if (-not $dashboardResponse.Headers.CacheControl -or -not $dashboardResponse.Headers.CacheControl.NoStore) { throw "Dashboard HTML must include Cache-Control: no-store." }
    if ($dashboardHtml -match '<script>' -or $dashboardHtml -match '\sstyle\s*=') { throw "Dashboard must not contain inline scripts or styles." }

    # The dedicated TV viewer must also comply with the strict no-inline CSP.
    $tvResponse = $client.GetAsync($baseUrl + "tv.html").GetAwaiter().GetResult()
    $tvHtml = $tvResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    if (-not $tvResponse.IsSuccessStatusCode -or $tvHtml -notmatch '<script src="/tv.js" defer></script>' -or $tvHtml -notmatch '<link rel="stylesheet" href="/tv.css">') {
        throw "TV viewer must load its external JavaScript and stylesheet."
    }
    if ($tvHtml -match '<script>' -or $tvHtml -match '<style>' -or $tvHtml -match '\sstyle\s*=') { throw "TV viewer must not contain inline scripts or styles blocked by CSP." }
    foreach ($tvAsset in @("tv.js", "tv.css")) {
        $tvAssetResponse = $client.GetAsync($baseUrl + $tvAsset).GetAwaiter().GetResult()
        if (-not $tvAssetResponse.IsSuccessStatusCode) { throw "TV viewer asset failed to load: $tvAsset" }
    }

    $recoveryScriptPath = Join-Path $ServerDirectory "Reset-WorkWatch-Administrator.ps1"
    if (-not (Test-Path $recoveryScriptPath)) { throw "Packaged administrator recovery script is missing." }
    $recoveryTokens = $null
    $recoveryParseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($recoveryScriptPath, [ref]$recoveryTokens, [ref]$recoveryParseErrors) | Out-Null
    if ($recoveryParseErrors.Count -gt 0) { throw "Packaged administrator recovery script has PowerShell syntax errors: $($recoveryParseErrors -join '; ')" }
    $recoveryScriptText = Get-Content $recoveryScriptPath -Raw
    if ($recoveryScriptText -notmatch '--reset-admin' -or $recoveryScriptText -notmatch 'TcpClient') {
        throw "Packaged recovery script must invoke local recovery and refuse to run while the server is active."
    }


    foreach ($lanScriptName in @("New-WorkWatch-LanCertificate.ps1", "Start-WorkWatch-LAN.ps1")) {
        $lanScriptPath = Join-Path $ServerDirectory $lanScriptName
        if (-not (Test-Path $lanScriptPath)) { throw "Packaged LAN setup script is missing: $lanScriptName" }
        $lanTokens = $null
        $lanParseErrors = $null
        [System.Management.Automation.Language.Parser]::ParseFile($lanScriptPath, [ref]$lanTokens, [ref]$lanParseErrors) | Out-Null
        if ($lanParseErrors.Count -gt 0) { throw "Packaged LAN script has PowerShell syntax errors: $lanScriptName $($lanParseErrors -join '; ')" }
    }

    foreach ($asset in @("app.js", "styles.css")) {
        $assetResponse = $client.GetAsync($baseUrl + $asset).GetAwaiter().GetResult()
        if (-not $assetResponse.IsSuccessStatusCode) { throw "Dashboard asset failed to load: $asset" }
        if ($asset -eq "app.js") {
            $appJs = $assetResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if ($appJs -match '\.style\.' -or $appJs -match '\blocalStorage\b|\bsessionStorage\b') { throw "Dashboard must not use inline style assignments or browser storage." }
            if ($appJs -match 'X-WorkWatch-Admin-Key') { throw "Dashboard must not use the retired shared administrator key." }
            if ($appJs -notmatch 'inactivityLimitMs=15\*60\*1000' -or $appJs -notmatch 'Dashboard automatically locked after 15 minutes of inactivity') { throw "Dashboard must automatically lock after 15 minutes." }
            if ($appJs -notmatch 'rotate-token' -or $appJs -notmatch 'Rotate token') { throw "Dashboard must expose device-token rotation." }
            if ($appJs -notmatch 'ww_admin_session|api/auth/session') { throw "Dashboard must use administrator sessions." }
            if ($appJs -notmatch 'Request screen view' -or $appJs -notmatch 'screenShareButton') { throw "Dashboard must expose the employee-approved screen-view request." }
        }
    }

    if (-not $health.Headers.CacheControl -or -not $health.Headers.CacheControl.NoStore) { throw "API responses must include Cache-Control: no-store." }

    # Before setup, all management routes must reject anonymous requests.
    foreach ($route in @("api/devices", "api/audit", "api/devices/history")) {
        $response = Send-Request -Method "GET" -Path $route
        if ([int]$response.StatusCode -ne 401) { throw "Anonymous GET $route must return 401." }
    }

    $statusResponse = Send-Request -Method "GET" -Path "api/auth/status"
    $status = $statusResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (-not $status.setupRequired) { throw "Fresh database must require first administrator setup." }

    $setupText = Get-Content $stdout -Raw
    $secretMatch = [regex]::Match($setupText, 'first-run administrator setup secret[^\r\n]*\r?\n([A-Za-z0-9_-]{43})')
    if (-not $secretMatch.Success) { throw "One-time setup secret was not printed to the local server console." }
    $setupSecret = $secretMatch.Groups[1].Value

    $wrongSetupBody = @{ setupSecret = ("A" * 43); username = "ci-admin"; password = "CI-Smoke-Password-2026!" } | ConvertTo-Json -Compress
    $wrongSetupResponse = Send-Request -Method "POST" -Path "api/auth/setup" -Body $wrongSetupBody
    if ([int]$wrongSetupResponse.StatusCode -ne 400) { throw "An incorrect first-run secret must be rejected." }

    $setupBody = @{ setupSecret = $setupSecret; username = "ci-admin"; password = "CI-Smoke-Password-2026!" } | ConvertTo-Json -Compress
    $setupResponse = Send-Request -Method "POST" -Path "api/auth/setup" -Body $setupBody
    if (-not $setupResponse.IsSuccessStatusCode) { throw "First administrator setup failed: $([int]$setupResponse.StatusCode)" }
    $setupData = $setupResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    $csrf = $setupData.csrfToken
    if ([string]::IsNullOrWhiteSpace($csrf)) { throw "Setup did not issue a CSRF token." }
    $setCookieHeaders = @($setupResponse.Headers.GetValues("Set-Cookie"))
    $sessionCookieHeader = @($setCookieHeaders | Where-Object { $_ -like "ww_admin_session=*" }) | Select-Object -First 1
    if (-not $sessionCookieHeader -or $sessionCookieHeader -notmatch "HttpOnly" -or $sessionCookieHeader -notmatch "SameSite=Strict" -or $sessionCookieHeader -notmatch "Path=/") {
        throw "Administrator session cookie must be HttpOnly, SameSite=Strict, and Path=/."
    }

    $statusAfterSetup = (Send-Request -Method "GET" -Path "api/auth/status").Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if ($statusAfterSetup.setupRequired) { throw "First-run setup must close after creating an administrator." }
    $repeatSetup = Send-Request -Method "POST" -Path "api/auth/setup" -Body $setupBody
    if ([int]$repeatSetup.StatusCode -ne 409) { throw "First administrator setup must not be repeatable." }


    $adminAccountsResponse = Send-Request -Method "GET" -Path "api/admin-users"
    if (-not $adminAccountsResponse.IsSuccessStatusCode) { throw "Administrator account list failed." }
    $adminAccounts = $adminAccountsResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    $primaryAccount = @($adminAccounts | Where-Object { $_.username -eq "ci-admin" }) | Select-Object -First 1
    if (-not $primaryAccount -or $primaryAccount.role -ne "Administrator") { throw "The signed-in administrator must appear in the account list." }
    $selfDisableResponse = Send-Request -Method "DELETE" -Path ("api/admin-users/" + $primaryAccount.id) -Csrf $csrf
    if ([int]$selfDisableResponse.StatusCode -ne 409) { throw "An administrator must not be able to disable their own active account." }

    $viewerCreateBody = @{ username = "ci-viewer"; password = "CI-ReadOnly-Password-2026!"; role = "ReadOnly" } | ConvertTo-Json -Compress
    $viewerCreateResponse = Send-Request -Method "POST" -Path "api/admin-users" -Body $viewerCreateBody -Csrf $csrf
    if (-not $viewerCreateResponse.IsSuccessStatusCode) { throw "Administrator could not create a ReadOnly account: $([int]$viewerCreateResponse.StatusCode)" }
    $viewerAccount = $viewerCreateResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json

    $viewerHandler = [System.Net.Http.HttpClientHandler]::new()
    $viewerHandler.CookieContainer = [System.Net.CookieContainer]::new()
    $viewerClient = [System.Net.Http.HttpClient]::new($viewerHandler)
    $viewerLoginBody = @{ username = "CI-VIEWER"; password = "CI-ReadOnly-Password-2026!" } | ConvertTo-Json -Compress
    $viewerLoginRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/auth/login")
    $viewerLoginRequest.Headers.TryAddWithoutValidation("Origin", $origin) | Out-Null
    $viewerLoginRequest.Content = [System.Net.Http.StringContent]::new($viewerLoginBody, [System.Text.Encoding]::UTF8, "application/json")
    $viewerLoginResponse = $viewerClient.SendAsync($viewerLoginRequest).GetAwaiter().GetResult()
    if (-not $viewerLoginResponse.IsSuccessStatusCode) { throw "ReadOnly account could not sign in." }
    $viewerLoginData = $viewerLoginResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json

    $viewerDevices = $viewerClient.GetAsync($baseUrl + "api/devices").GetAwaiter().GetResult()
    if (-not $viewerDevices.IsSuccessStatusCode) { throw "ReadOnly account should be able to view device status." }
    $viewerAdminList = $viewerClient.GetAsync($baseUrl + "api/admin-users").GetAwaiter().GetResult()
    if ([int]$viewerAdminList.StatusCode -ne 403) { throw "ReadOnly account must not be able to list administrator accounts." }

    $viewerMutation = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/devices")
    $viewerMutation.Headers.TryAddWithoutValidation("Origin", $origin) | Out-Null
    $viewerMutation.Headers.TryAddWithoutValidation("X-WorkWatch-CSRF", $viewerLoginData.csrfToken) | Out-Null
    $viewerMutation.Content = [System.Net.Http.StringContent]::new('{"displayName":"ReadOnly Must Not Register"}', [System.Text.Encoding]::UTF8, "application/json")
    $viewerMutationResponse = $viewerClient.SendAsync($viewerMutation).GetAwaiter().GetResult()
    if ([int]$viewerMutationResponse.StatusCode -ne 403) { throw "ReadOnly account must not be able to mutate devices." }

    $disableViewerResponse = Send-Request -Method "DELETE" -Path ("api/admin-users/" + $viewerAccount.id) -Csrf $csrf
    if (-not $disableViewerResponse.IsSuccessStatusCode) { throw "Administrator could not disable the ReadOnly account." }
    $disabledViewerSession = $viewerClient.GetAsync($baseUrl + "api/auth/session").GetAwaiter().GetResult()
    if ([int]$disabledViewerSession.StatusCode -ne 401) { throw "Disabling an account must invalidate its existing browser session." }
    $viewerClient.Dispose()
    $viewerClient = $null

    $badPasswordBody = @{ username = "ci-admin"; password = "not-the-correct-password" } | ConvertTo-Json -Compress
    $badPasswordResponse = Send-Request -Method "POST" -Path "api/auth/login" -Body $badPasswordBody
    if ([int]$badPasswordResponse.StatusCode -ne 401) { throw "Incorrect administrator credentials must return a generic 401." }
    $malformedUsernameBody = @{ username = "invalid<script>"; password = "some-password" } | ConvertTo-Json -Compress
    $malformedUsernameResponse = Send-Request -Method "POST" -Path "api/auth/login" -Body $malformedUsernameBody
    if ([int]$malformedUsernameResponse.StatusCode -ne 401) { throw "Malformed usernames must fail as a generic login rejection." }

    $unauthenticatedClient = [System.Net.Http.HttpClient]::new()
    $legacyRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $baseUrl + "api/devices")
    $legacyRequest.Headers.TryAddWithoutValidation("X-WorkWatch-Admin-Key", ("A" * 48)) | Out-Null
    $legacyResponse = $unauthenticatedClient.SendAsync($legacyRequest).GetAwaiter().GetResult()
    if ([int]$legacyResponse.StatusCode -ne 401) { throw "The retired shared administrator key must not authorise API access." }
    $unauthenticatedClient.Dispose()

    $noCsrf = Send-Request -Method "POST" -Path "api/devices" -Body '{"displayName":"CSRF Test"}'
    if ([int]$noCsrf.StatusCode -ne 403) { throw "Administrator mutations without a CSRF token must return 403." }
    $crossOrigin = Send-Request -Method "POST" -Path "api/devices" -Body '{"displayName":"Cross Origin"}' -Csrf $csrf -RequestOrigin "https://attacker.example"
    if ([int]$crossOrigin.StatusCode -ne 403) { throw "Cross-origin administrator mutations must return 403." }

    $oversizedBody = '{"displayName":"' + ('x' * 20000) + '"}'
    $oversizedResponse = Send-Request -Method "POST" -Path "api/devices" -Body $oversizedBody -Csrf $csrf
    if ([int]$oversizedResponse.StatusCode -ne 413) { $oversizedDetail = $oversizedResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult(); throw "Requests larger than 16 KB must return HTTP 413; received $([int]$oversizedResponse.StatusCode): $oversizedDetail" }

    $registrationBody = @{ displayName = "CI Smoke Test Laptop" } | ConvertTo-Json -Compress
    $registrationResponse = Send-Request -Method "POST" -Path "api/devices" -Body $registrationBody -Csrf $csrf
    if (-not $registrationResponse.IsSuccessStatusCode) { throw "Device registration failed: $([int]$registrationResponse.StatusCode)" }
    $registration = $registrationResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($registration.deviceToken)) { throw "Registration did not return a device token." }

    $heartbeatRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/heartbeat")
    $heartbeatRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $registration.deviceToken)
    $heartbeatResponse = $client.SendAsync($heartbeatRequest).GetAwaiter().GetResult()
    if (-not $heartbeatResponse.IsSuccessStatusCode) { throw "Device heartbeat failed: $([int]$heartbeatResponse.StatusCode)" }


    # Screen viewing is an Administrator request followed by an explicit device-side approval.
    $screenShareBody = @{ deviceId = $registration.id } | ConvertTo-Json -Compress
    $screenShareCreate = Send-Request -Method "POST" -Path "api/screen-share/sessions" -Body $screenShareBody -Csrf $csrf
    if (-not $screenShareCreate.IsSuccessStatusCode) { throw "Administrator screen-share request failed: $([int]$screenShareCreate.StatusCode)" }
    $screenShare = $screenShareCreate.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json

    $pendingRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $baseUrl + "api/screen-share/device/pending")
    $pendingRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $registration.deviceToken)
    $pendingResponse = $client.SendAsync($pendingRequest).GetAwaiter().GetResult()
    if (-not $pendingResponse.IsSuccessStatusCode) { throw "Registered device could not retrieve its pending consent request." }
    $pendingShare = $pendingResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if ($pendingShare.sessionId -ne $screenShare.id -or [string]::IsNullOrWhiteSpace($pendingShare.sessionToken)) {
        throw "Pending screen-share request did not match the target device or include its session token."
    }

    $sampleFrame = [byte[]](0xFF, 0xD8, 0xFF, 0xD9)
    $preApprovalFrame = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/screen-share/device/sessions/" + $screenShare.id + "/frame")
    $preApprovalFrame.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $registration.deviceToken)
    $preApprovalFrame.Headers.TryAddWithoutValidation("X-WorkWatch-Screen-Token", $pendingShare.sessionToken) | Out-Null
    $preApprovalFrame.Content = [System.Net.Http.ByteArrayContent]::new($sampleFrame)
    $preApprovalFrame.Content.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new("image/jpeg")
    $preApprovalResponse = $client.SendAsync($preApprovalFrame).GetAwaiter().GetResult()
    if ([int]$preApprovalResponse.StatusCode -ne 409) { throw "A device must approve a screen-share request before it can send frames." }

    $decisionBody = @{ accept = $true; sessionToken = $pendingShare.sessionToken } | ConvertTo-Json -Compress
    $decisionRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/screen-share/device/sessions/" + $screenShare.id + "/decision")
    $decisionRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $registration.deviceToken)
    $decisionRequest.Content = [System.Net.Http.StringContent]::new($decisionBody, [System.Text.Encoding]::UTF8, "application/json")
    $decisionResponse = $client.SendAsync($decisionRequest).GetAwaiter().GetResult()
    if (-not $decisionResponse.IsSuccessStatusCode) { throw "Device approval of the screen-share request failed." }

    $frameRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/screen-share/device/sessions/" + $screenShare.id + "/frame")
    $frameRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $registration.deviceToken)
    $frameRequest.Headers.TryAddWithoutValidation("X-WorkWatch-Screen-Token", $pendingShare.sessionToken) | Out-Null
    $frameRequest.Content = [System.Net.Http.ByteArrayContent]::new($sampleFrame)
    $frameRequest.Content.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new("image/jpeg")
    $frameResponse = $client.SendAsync($frameRequest).GetAwaiter().GetResult()
    if ([int]$frameResponse.StatusCode -ne 204) { throw "Approved device frame upload failed: $([int]$frameResponse.StatusCode)" }

    $viewFrame = Send-Request -Method "GET" -Path ("api/screen-share/sessions/" + $screenShare.id + "/frame")
    if (-not $viewFrame.IsSuccessStatusCode) { throw "Administrator could not retrieve the approved live frame." }
    $returnedFrame = $viewFrame.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
    if ([Convert]::ToBase64String($returnedFrame) -ne [Convert]::ToBase64String($sampleFrame)) {
        throw "Screen-share viewer did not receive the latest in-memory frame."
    }

    $stopShare = Send-Request -Method "POST" -Path ("api/screen-share/sessions/" + $screenShare.id + "/stop") -Csrf $csrf
    if (-not $stopShare.IsSuccessStatusCode) { throw "Administrator could not stop the screen-sharing session." }
    $afterStopFrame = Send-Request -Method "GET" -Path ("api/screen-share/sessions/" + $screenShare.id + "/frame")
    if ([int]$afterStopFrame.StatusCode -ne 204) { throw "Stopped screen-sharing session must discard its latest frame." }

    $rotateResponse = Send-Request -Method "POST" -Path ("api/devices/" + $registration.id + "/rotate-token") -Csrf $csrf
    if (-not $rotateResponse.IsSuccessStatusCode) { throw "Device token rotation failed: $([int]$rotateResponse.StatusCode)" }
    $rotated = $rotateResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($rotated.deviceToken)) { throw "Token rotation did not return a replacement token." }

    $oldTokenRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/heartbeat")
    $oldTokenRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $registration.deviceToken)
    $oldTokenResponse = $client.SendAsync($oldTokenRequest).GetAwaiter().GetResult()
    if ([int]$oldTokenResponse.StatusCode -ne 401) { throw "The previous device token must stop working after rotation." }

    $newTokenRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/heartbeat")
    $newTokenRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $rotated.deviceToken)
    $newTokenResponse = $client.SendAsync($newTokenRequest).GetAwaiter().GetResult()
    if (-not $newTokenResponse.IsSuccessStatusCode) { throw "Replacement device token should be accepted." }

    $devicesResponse = Send-Request -Method "GET" -Path "api/devices"
    $devices = $devicesResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (-not $devicesResponse.IsSuccessStatusCode -or @($devices).Count -ne 1 -or -not $devices[0].online) { throw "Device list did not show the registered device as online." }

    $auditResponse = Send-Request -Method "GET" -Path "api/audit"
    $events = $auditResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    $types = @($events | ForEach-Object { $_.eventType })
    if (-not $auditResponse.IsSuccessStatusCode -or $types -notcontains "admin_account_created" -or $types -notcontains "admin_signed_in" -or $types -notcontains "device_registered" -or $types -notcontains "device_token_rotated" -or $types -notcontains "screen_share_requested" -or $types -notcontains "screen_share_approved_by_user" -or $types -notcontains "screen_share_stopped_by_administrator") {
        throw "Audit endpoint is missing expected account, sign-in, registration, or rotation events."
    }

    $revokeResponse = Send-Request -Method "DELETE" -Path ("api/devices/" + $registration.id) -Csrf $csrf
    if (-not $revokeResponse.IsSuccessStatusCode) { throw "Device revocation failed: $([int]$revokeResponse.StatusCode)" }
    $revokedHeartbeatRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, $baseUrl + "api/heartbeat")
    $revokedHeartbeatRequest.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $rotated.deviceToken)
    $revokedHeartbeat = $client.SendAsync($revokedHeartbeatRequest).GetAwaiter().GetResult()
    if ([int]$revokedHeartbeat.StatusCode -ne 401) { throw "A revoked device token must return HTTP 401." }

    $historyResponse = Send-Request -Method "GET" -Path "api/devices/history"
    $history = $historyResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (-not $historyResponse.IsSuccessStatusCode -or @($history).Count -ne 1 -or $history[0].id -ne $registration.id -or -not $history[0].revokedUtc) {
        throw "Revoked device history must retain the device and timestamp."
    }

    $logoutResponse = Send-Request -Method "POST" -Path "api/auth/logout" -Csrf $csrf
    if (-not $logoutResponse.IsSuccessStatusCode) { throw "Administrator logout failed: $([int]$logoutResponse.StatusCode)" }
    $afterLogout = Send-Request -Method "GET" -Path "api/devices"
    if ([int]$afterLogout.StatusCode -ne 401) { throw "A logged-out session must no longer access administrator routes." }

    $loginBody = @{ username = "CI-ADMIN"; password = "CI-Smoke-Password-2026!" } | ConvertTo-Json -Compress
    $loginResponse = Send-Request -Method "POST" -Path "api/auth/login" -Body $loginBody
    if (-not $loginResponse.IsSuccessStatusCode) { throw "Administrator login failed after logout." }
    $loginData = $loginResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($loginData.csrfToken)) { throw "Login did not issue a CSRF token." }
    $sessionCheck = Send-Request -Method "GET" -Path "api/auth/session"
    if (-not $sessionCheck.IsSuccessStatusCode) {
        $sessionDetail = $sessionCheck.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        throw "Login response did not establish a valid session cookie: $([int]$sessionCheck.StatusCode): $sessionDetail"
    }
    $postLoginDevices = Send-Request -Method "GET" -Path "api/devices"
    if (-not $postLoginDevices.IsSuccessStatusCode) {
        $deviceDetail = $postLoginDevices.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        throw "New login session did not restore administrator access: $([int]$postLoginDevices.StatusCode): $deviceDetail"
    }

    # Signing in again from the same browser must revoke its previous session.
    $oldSessionCookie = @($loginResponse.Headers.GetValues("Set-Cookie") | Where-Object { $_ -like "ww_admin_session=*" }) | Select-Object -First 1
    if (-not $oldSessionCookie) { throw "Login did not issue a session cookie for rotation testing." }
    $oldSessionValue = ([regex]::Match($oldSessionCookie, '^ww_admin_session=([^;]+)')).Groups[1].Value
    $secondLogin = Send-Request -Method "POST" -Path "api/auth/login" -Body $loginBody
    if (-not $secondLogin.IsSuccessStatusCode) { throw "A second administrator login failed." }
    $oldCookieClient = [System.Net.Http.HttpClient]::new()
    $oldCookieRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $baseUrl + "api/auth/session")
    $oldCookieRequest.Headers.TryAddWithoutValidation("Cookie", "ww_admin_session=$oldSessionValue") | Out-Null
    $oldCookieResponse = $oldCookieClient.SendAsync($oldCookieRequest).GetAwaiter().GetResult()
    $oldCookieClient.Dispose()
    if ([int]$oldCookieResponse.StatusCode -ne 401) { throw "Re-authentication must revoke the previous browser session." }

    # The auth limiter allows ten setup/login requests per minute per source IP.
    # Seven auth requests have already been made in this smoke test; the next
    # three should be rejected as ordinary credential failures and the fourth
    # must be throttled with HTTP 429.
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        $throttleBody = @{ username = "ci-admin"; password = "wrong-throttle-password" } | ConvertTo-Json -Compress
        $throttleResponse = Send-Request -Method "POST" -Path "api/auth/login" -Body $throttleBody
        if ([int]$throttleResponse.StatusCode -ne 401) {
            throw "Invalid credentials below the auth limit must return 401, not $([int]$throttleResponse.StatusCode)."
        }
    }
    $rateLimitedBody = @{ username = "ci-admin"; password = "wrong-throttle-password" } | ConvertTo-Json -Compress
    $rateLimitedResponse = Send-Request -Method "POST" -Path "api/auth/login" -Body $rateLimitedBody
    if ([int]$rateLimitedResponse.StatusCode -ne 429) {
        throw "The eleventh setup/login request in one minute must be rate limited with HTTP 429."
    }

    # Offline database backup must also refuse to run while the server is active.
    $activeBackupPath = Join-Path $testRoot "must-not-be-created.db"
    $activeBackupInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $activeBackupInfo.FileName = $serverExe
    $activeBackupInfo.Arguments = "--backup-db `"$activeBackupPath`""
    $activeBackupInfo.WorkingDirectory = $ServerDirectory
    $activeBackupInfo.UseShellExecute = $false
    $activeBackupInfo.CreateNoWindow = $true
    $activeBackupInfo.RedirectStandardOutput = $true
    $activeBackupInfo.RedirectStandardError = $true
    $activeBackupInfo.EnvironmentVariables["WorkWatch__DatabasePath"] = $env:WorkWatch__DatabasePath
    $activeBackupProcess = [System.Diagnostics.Process]::new()
    $activeBackupProcess.StartInfo = $activeBackupInfo
    [void]$activeBackupProcess.Start()
    $activeBackupProcess.WaitForExit()
    if ($activeBackupProcess.ExitCode -ne 3 -or (Test-Path $activeBackupPath)) {
        throw "Database backup must refuse to run while the WorkWatch server is active."
    }
    $activeBackupProcess.Dispose()

    # Recovery must refuse to run while the normal server is still listening.
    $unsafeRecoveryInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $unsafeRecoveryInfo.FileName = $serverExe
    $unsafeRecoveryInfo.Arguments = "--reset-admin"
    $unsafeRecoveryInfo.WorkingDirectory = $ServerDirectory
    $unsafeRecoveryInfo.UseShellExecute = $false
    $unsafeRecoveryInfo.CreateNoWindow = $true
    $unsafeRecoveryInfo.RedirectStandardOutput = $true
    $unsafeRecoveryInfo.RedirectStandardError = $true
    $unsafeRecoveryInfo.EnvironmentVariables["WorkWatch__DatabasePath"] = $env:WorkWatch__DatabasePath
    $unsafeRecoveryProcess = [System.Diagnostics.Process]::new()
    $unsafeRecoveryProcess.StartInfo = $unsafeRecoveryInfo
    [void]$unsafeRecoveryProcess.Start()
    $unsafeRecoveryProcess.WaitForExit()
    $unsafeRecoveryOutput = $unsafeRecoveryProcess.StandardOutput.ReadToEnd()
    $unsafeRecoveryError = $unsafeRecoveryProcess.StandardError.ReadToEnd()
    if ($unsafeRecoveryProcess.ExitCode -ne 3) {
        throw "Recovery mode must refuse to run while the WorkWatch server is active: $unsafeRecoveryOutput $unsafeRecoveryError"
    }
    $unsafeRecoveryProcess.Dispose()

    # Exercise the explicit local recovery path. Stop the server before resetting accounts.
    Stop-Process -Id $process.Id -Force
    $process.WaitForExit()
    $process = $null

    # With the server stopped, create a new verified backup without overwriting
    # an existing file. The CLI performs SQLite integrity_check before success.
    $backupPath = Join-Path $testRoot "workwatch-smoke-backup.db"
    $backupInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $backupInfo.FileName = $serverExe
    $backupInfo.Arguments = "--backup-db `"$backupPath`""
    $backupInfo.WorkingDirectory = $ServerDirectory
    $backupInfo.UseShellExecute = $false
    $backupInfo.CreateNoWindow = $true
    $backupInfo.RedirectStandardOutput = $true
    $backupInfo.RedirectStandardError = $true
    $backupInfo.EnvironmentVariables["WorkWatch__DatabasePath"] = $env:WorkWatch__DatabasePath
    $backupProcess = [System.Diagnostics.Process]::new()
    $backupProcess.StartInfo = $backupInfo
    [void]$backupProcess.Start()
    $backupOutput = $backupProcess.StandardOutput.ReadToEnd()
    $backupError = $backupProcess.StandardError.ReadToEnd()
    $backupProcess.WaitForExit()
    if ($backupProcess.ExitCode -ne 0 -or -not (Test-Path $backupPath) -or (Get-Item $backupPath).Length -le 0) {
        throw "Offline database backup failed: $backupOutput $backupError"
    }
    $backupProcess.Dispose()

    $recoveryInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $recoveryInfo.FileName = $serverExe
    $recoveryInfo.Arguments = "--reset-admin"
    $recoveryInfo.WorkingDirectory = $ServerDirectory
    $recoveryInfo.UseShellExecute = $false
    $recoveryInfo.CreateNoWindow = $true
    $recoveryInfo.RedirectStandardInput = $true
    $recoveryInfo.RedirectStandardOutput = $true
    $recoveryInfo.RedirectStandardError = $true
    $recoveryInfo.EnvironmentVariables["WorkWatch__DatabasePath"] = $env:WorkWatch__DatabasePath
    $recoveryProcess = [System.Diagnostics.Process]::new()
    $recoveryProcess.StartInfo = $recoveryInfo
    [void]$recoveryProcess.Start()
    $recoveryProcess.StandardInput.WriteLine("RESET ADMIN")
    $recoveryProcess.StandardInput.Close()
    $recoveryOutput = $recoveryProcess.StandardOutput.ReadToEnd()
    $recoveryError = $recoveryProcess.StandardError.ReadToEnd()
    $recoveryProcess.WaitForExit()
    if ($recoveryProcess.ExitCode -ne 0) { throw "Local administrator recovery failed: $recoveryOutput $recoveryError" }
    $recoveryProcess.Dispose()

    $recoveredStdout = Join-Path $testRoot "server-recovered.out.log"
    $recoveredStderr = Join-Path $testRoot "server-recovered.err.log"
    $process = Start-Process -FilePath $serverExe -WorkingDirectory $ServerDirectory -PassThru -NoNewWindow -RedirectStandardOutput $recoveredStdout -RedirectStandardError $recoveredStderr
    $recoveredHealthy = $false
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if ($process.HasExited) { throw "Server failed to restart after recovery. $((Get-Content $recoveredStderr -Raw -ErrorAction SilentlyContinue))" }
        try {
            $recoveredHealth = $client.GetAsync($baseUrl + "api/health").GetAwaiter().GetResult()
            if ($recoveredHealth.IsSuccessStatusCode) { $recoveredHealthy = $true; break }
        } catch { }
        Start-Sleep -Milliseconds 500
    }
    if (-not $recoveredHealthy) { throw "Server did not restart after administrator recovery." }

    $recoveredStatus = (Send-Request -Method "GET" -Path "api/auth/status").Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (-not $recoveredStatus.setupRequired) { throw "Recovery must reopen first-run setup." }
    $oldSession = Send-Request -Method "GET" -Path "api/auth/session"
    if ([int]$oldSession.StatusCode -ne 401) { throw "Recovery must invalidate all previous administrator sessions." }

    $recoveredOutput = Get-Content $recoveredStdout -Raw
    $recoveredSecretMatch = [regex]::Match($recoveredOutput, 'first-run administrator setup secret[^\r\n]*\r?\n([A-Za-z0-9_-]{43})')
    if (-not $recoveredSecretMatch.Success) { throw "Recovery restart did not issue a new one-time setup secret." }
    $recoveredSetupBody = @{ setupSecret = $recoveredSecretMatch.Groups[1].Value; username = "ci-admin-recovered"; password = "CI-Smoke-Password-2026!" } | ConvertTo-Json -Compress
    $recoveredSetup = Send-Request -Method "POST" -Path "api/auth/setup" -Body $recoveredSetupBody
    if (-not $recoveredSetup.IsSuccessStatusCode) { throw "Creating the replacement administrator after recovery failed." }

    $preservedHistoryResponse = Send-Request -Method "GET" -Path "api/devices/history"
    $preservedHistory = $preservedHistoryResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (-not $preservedHistoryResponse.IsSuccessStatusCode -or @($preservedHistory).Count -ne 1) {
        throw "Administrator recovery must preserve revoked-device history."
    }
    $preservedAuditResponse = Send-Request -Method "GET" -Path "api/audit"
    $preservedAudit = $preservedAuditResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    if (@($preservedAudit | ForEach-Object { $_.eventType }) -notcontains "admin_recovery_reset") {
        throw "Administrator recovery must append an audit event while preserving previous audit history."
    }


    # Exercise opt-in HTTPS LAN binding. The ordinary local HTTP mode was tested above.
    Stop-Process -Id $process.Id -Force
    $process.WaitForExit()
    $process = $null
    Start-Sleep -Milliseconds 500

    $lanPfxPath = Join-Path $testRoot "lan-smoke.pfx"
    $lanCerPath = Join-Path $testRoot "lan-smoke-trust.cer"
    $lanPasswordText = "CI-Only-LAN-PFX-Password-2026!"
    $lanPasswordSecure = ConvertTo-SecureString $lanPasswordText -AsPlainText -Force
    $certificateScriptPath = Join-Path $ServerDirectory "New-WorkWatch-LanCertificate.ps1"
    $lanThumbprint = & $certificateScriptPath -DnsName "localhost" -PfxPath $lanPfxPath -TrustCertificatePath $lanCerPath -PfxPassword $lanPasswordSecure | Select-Object -Last 1
    if ([string]::IsNullOrWhiteSpace([string]$lanThumbprint)) { throw "LAN certificate creation script did not return a certificate thumbprint." }
    $lanCertificate = Get-Item ("Cert:\LocalMachine\My\" + [string]$lanThumbprint)

    $env:WorkWatch__LanCertificatePath = $lanPfxPath
    $env:WorkWatch__LanCertificatePassword = $lanPasswordText
    $env:WorkWatch__LanHostNames = "localhost"
    $lanStdout = Join-Path $testRoot "server-lan.out.log"
    $lanStderr = Join-Path $testRoot "server-lan.err.log"
    $process = Start-Process -FilePath $serverExe -WorkingDirectory $ServerDirectory -PassThru -NoNewWindow -RedirectStandardOutput $lanStdout -RedirectStandardError $lanStderr

    $httpsHandler = [System.Net.Http.HttpClientHandler]::new()
    $httpsHandler.ServerCertificateCustomValidationCallback = [System.Net.Http.HttpClientHandler]::DangerousAcceptAnyServerCertificateValidator
    $httpsClient = [System.Net.Http.HttpClient]::new($httpsHandler)
    $httpsHealthy = $false
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if ($process.HasExited) { throw "HTTPS LAN server exited during startup. $((Get-Content $lanStderr -Raw -ErrorAction SilentlyContinue))" }
        try {
            $httpsHealth = $httpsClient.GetAsync("https://localhost:5080/api/health").GetAwaiter().GetResult()
            if ($httpsHealth.IsSuccessStatusCode) { $httpsHealthy = $true; break }
        } catch { }
        Start-Sleep -Milliseconds 500
    }
    if (-not $httpsHealthy) { throw "Opt-in LAN mode did not start a healthy HTTPS endpoint." }

    $plainHttpBlocked = $false
    try {
        $plainHttpResponse = $httpsClient.GetAsync("http://127.0.0.1:5080/api/health").GetAwaiter().GetResult()
        $plainHttpBlocked = -not $plainHttpResponse.IsSuccessStatusCode
    } catch { $plainHttpBlocked = $true }
    if (-not $plainHttpBlocked) { throw "LAN mode must not accept plain HTTP connections." }

    $spoofedLanHost = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, "https://localhost:5080/api/health")
    $spoofedLanHost.Headers.Host = "attacker.example"
    $spoofedLanResponse = $httpsClient.SendAsync($spoofedLanHost).GetAwaiter().GetResult()
    if ([int]$spoofedLanResponse.StatusCode -ne 400) { throw "LAN mode must reject Host headers outside the explicit allowlist." }
    $httpsClient.Dispose()

    Stop-Process -Id $process.Id -Force
    $process.WaitForExit()
    $process = $null
    Remove-Item Env:WorkWatch__LanCertificatePath -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__LanCertificatePassword -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__LanHostNames -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath ("Cert:\LocalMachine\My\" + $lanCertificate.Thumbprint) -Force
    Remove-Item -LiteralPath ("Cert:\LocalMachine\Root\" + $lanCertificate.Thumbprint) -Force -ErrorAction SilentlyContinue
    $lanCertificate = $null
    $lanPasswordText = $null
    $lanPasswordSecure = $null

    Write-Host "PASS: first-run setup, password login, secure cookie sessions, logout/revocation, CSRF, rate limits, legacy-key rejection, dashboard assets, device registration, heartbeat, employee-approved screen sharing, in-memory frame delivery and stop cleanup, HTTPS LAN binding and host allowlist, audit, token rotation, revocation, history preservation, local administrator recovery, and verified offline database backup."
}
finally {
    $client.Dispose()
    if ($viewerClient) { $viewerClient.Dispose() }
    if ($process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
        $process.WaitForExit()
    }
    Remove-Item Env:WorkWatch__DatabasePath -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__LanCertificatePath -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__LanCertificatePassword -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__LanHostNames -ErrorAction SilentlyContinue
    if ($lanCertificate) {
        Remove-Item -LiteralPath ("Cert:\LocalMachine\My\" + $lanCertificate.Thumbprint) -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath ("Cert:\LocalMachine\Root\" + $lanCertificate.Thumbprint) -Force -ErrorAction SilentlyContinue
    }
    if ($lanPfxPath -and (Test-Path $lanPfxPath)) { Remove-Item -LiteralPath $lanPfxPath -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}
