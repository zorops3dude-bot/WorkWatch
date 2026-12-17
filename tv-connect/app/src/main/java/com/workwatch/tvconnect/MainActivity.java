package com.workwatch.tvconnect;

import android.app.Activity;
import android.app.AlertDialog;
import android.media.projection.MediaProjectionManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.content.Intent;
import android.net.Uri;
import android.provider.Settings;
import android.provider.Settings.Secure;
import android.graphics.Color;
import android.graphics.Typeface;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;
import androidx.core.content.FileProvider;
import org.json.JSONArray;
import java.io.File;
import java.io.FileOutputStream;
import java.util.HashSet;
import java.util.Set;
import android.webkit.MimeTypeMap;

import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.SocketTimeoutException;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.security.SecureRandom;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/** TV companion pairing screen. Network access is HTTPS-only and uses the
 * Android platform trust store; certificate validation is never bypassed. */
public final class MainActivity extends Activity {
    private static final String PREFS = "ww_tv_secure";
    private static final String KEY_ALIAS = "workwatch_tv_token_key";
    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private ScheduledExecutorService heartbeatExecutor;
    private volatile String pairedServer;
    private volatile String pairedToken;
    private EditText serverInput;
    private EditText codeInput;
    private TextView status;
    private TextView controlStatus;
    private Button pairButton;
    private Button discoverButton;
    private LinearLayout discoveryResults;
    private LinearLayout receivedFiles;
    private final Set<String> downloadedTransferIds = new HashSet<>();
    private final Set<String> processedControlCommandIds = new HashSet<>();
    private static final int SCREEN_CAPTURE_REQUEST = 4201;
    private volatile String pendingScreenSessionId;
    private volatile String pendingScreenToken;
    private boolean screenPromptVisible;
    private volatile String pendingControlSessionId;
    private volatile String pendingControlToken;
    private volatile String activeControlSessionId;
    private volatile String activeControlToken;
    private boolean controlPromptVisible;
    private ScheduledExecutorService controlPollExecutor;
    private Button stopControlButton;

    private int dp(float value) {
        return (int) (value * getResources().getDisplayMetrics().density + 0.5f);
    }

    private TextView text(String value, float size, int color, boolean bold) {
        TextView view = new TextView(this);
        view.setText(value);
        view.setTextSize(size);
        view.setTextColor(color);
        view.setGravity(Gravity.CENTER_VERTICAL);
        if (bold) view.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        return view;
    }

    private void addGap(LinearLayout root, int heightDp) {
        View gap = new View(this);
        root.addView(gap, new LinearLayout.LayoutParams(1, dp(heightDp)));
    }

    private EditText field(String hint, String value) {
        EditText input = new EditText(this);
        input.setSingleLine(true);
        input.setText(value);
        input.setHint(hint);
        input.setTextColor(Color.WHITE);
        input.setHintTextColor(Color.rgb(140, 150, 175));
        input.setBackgroundTintList(android.content.res.ColorStateList.valueOf(Color.rgb(130, 112, 220)));
        input.setPadding(dp(12), dp(8), dp(12), dp(8));
        input.setTextSize(18);
        return input;
    }

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().setStatusBarColor(Color.rgb(16, 19, 29));
        getWindow().setNavigationBarColor(Color.rgb(16, 19, 29));

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setGravity(Gravity.TOP);
        root.setPadding(dp(48), dp(24), dp(48), dp(24));
        root.setBackgroundColor(Color.rgb(16, 19, 29));

        root.addView(text("WorkWatch TV Connect", 30, Color.WHITE, true));
        addGap(root, 6);
        root.addView(text("Pair this TV with your WorkWatch dashboard", 17, Color.rgb(164, 175, 205), false));
        addGap(root, 24);

        root.addView(text("Find your WorkWatch PC", 18, Color.WHITE, true));
        discoverButton = new Button(this);
        discoverButton.setText("Scan local network");
        discoverButton.setOnClickListener(v -> discoverServers());
        root.addView(discoverButton, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, dp(48)));
        discoveryResults = new LinearLayout(this);
        discoveryResults.setOrientation(LinearLayout.VERTICAL);
        root.addView(discoveryResults, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        addGap(root, 12);

        root.addView(text("Or enter WorkWatch HTTPS address manually", 15, Color.WHITE, true));
        serverInput = field("https://workwatch-pc.local:5080", "");
        root.addView(serverInput, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(54)));
        addGap(root, 12);

        root.addView(text("8-digit pairing code", 15, Color.WHITE, true));
        codeInput = field("Enter the code shown on your PC", "");
        codeInput.setInputType(android.text.InputType.TYPE_CLASS_NUMBER);
        root.addView(codeInput, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(54)));
        addGap(root, 18);

        pairButton = new Button(this);
        pairButton.setText("Pair with WorkWatch");
        pairButton.setTextSize(17);
        root.addView(pairButton, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, dp(54)));
        pairButton.setOnClickListener(v -> pair());

        addGap(root, 14);
        status = text("Not paired. Generate a code in the WorkWatch PC dashboard first.", 15, Color.rgb(164, 175, 205), false);
        root.addView(status, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        addGap(root, 18);
        root.addView(text("Remote control permission", 19, Color.WHITE, true));
        controlStatus = text("Checking Android accessibility permission…", 14, Color.rgb(164, 175, 205), false);
        root.addView(controlStatus, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        Button accessibilityButton = new Button(this);
        accessibilityButton.setText("Open Android accessibility settings");
        accessibilityButton.setOnClickListener(v -> new AlertDialog.Builder(this)
                .setTitle("Enable WorkWatch remote control")
                .setMessage("Only enable this service if you want this paired WorkWatch PC to control the TV during a session you approve on the TV. WorkWatch does not collect accessibility event contents.")
                .setPositiveButton("Open settings", (dialog, which) ->
                        startActivity(new Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)))
                .setNegativeButton("Cancel", null).show());
        root.addView(accessibilityButton, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, dp(48)));
        stopControlButton = new Button(this);
        stopControlButton.setText("Stop remote control");
        stopControlButton.setVisibility(View.GONE);
        stopControlButton.setOnClickListener(v -> stopTvControl());
        root.addView(stopControlButton, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, dp(48)));

        addGap(root, 18);
        root.addView(text("Device: " + Build.MODEL + "  ·  Android " + Build.VERSION.RELEASE,
                13, Color.rgb(130, 142, 170), false));

        addGap(root, 24);
        root.addView(text("Files received from your PC", 20, Color.WHITE, true));
        addGap(root, 8);
        receivedFiles = new LinearLayout(this);
        receivedFiles.setOrientation(LinearLayout.VERTICAL);
        root.addView(receivedFiles, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        setContentView(root);
        String savedToken = loadToken();
        String savedServer = getSharedPreferences(PREFS, MODE_PRIVATE).getString("server_url", null);
        if (savedToken != null && savedServer != null) {
            pairedToken = savedToken;
            pairedServer = savedServer;
            status.setText("Paired. Connecting to WorkWatch…");
            codeInput.setEnabled(false);
            pairButton.setEnabled(false);
            pairButton.setText("Paired");
            startHeartbeat();
        }
    }

    // Discovery returns only a candidate URL. TLS certificate validation is
    // still performed normally when the user pairs with the selected server.
    private void discoverServers() {
        discoverButton.setEnabled(false);
        discoveryResults.removeAllViews();
        status.setText("Scanning the local network for WorkWatch…");
        executor.execute(() -> {
            java.util.LinkedHashMap<String, String> found = new java.util.LinkedHashMap<>();
            try (DatagramSocket socket = new DatagramSocket()) {
                socket.setBroadcast(true);
                socket.setSoTimeout(500);
                byte[] request = "WORKWATCH_DISCOVER_V1".getBytes(StandardCharsets.UTF_8);
                socket.send(new DatagramPacket(request, request.length,
                        InetAddress.getByName("255.255.255.255"), 5081));
                long deadline = System.currentTimeMillis() + 4500;
                byte[] buffer = new byte[2048];
                while (System.currentTimeMillis() < deadline) {
                    try {
                        DatagramPacket response = new DatagramPacket(buffer, buffer.length);
                        socket.receive(response);
                        JSONObject item = new JSONObject(new String(response.getData(), response.getOffset(),
                                response.getLength(), StandardCharsets.UTF_8));
                        if ("workwatch-tv".equals(item.optString("service")) && item.optInt("version") == 1) {
                            String candidate = item.optString("httpsUrl");
                            URL parsed = new URL(candidate);
                            if ("https".equalsIgnoreCase(parsed.getProtocol()) &&
                                    parsed.getUserInfo() == null && parsed.getQuery() == null && parsed.getRef() == null) {
                                found.put(candidate, item.optString("serverName", response.getAddress().getHostAddress()));
                            }
                        }
                    } catch (SocketTimeoutException timeout) {
                        // Continue listening until the scan deadline.
                    }
                }
            } catch (Exception ex) {
                String message = ex.getMessage() == null ? "Network scan failed." : ex.getMessage();
                runOnUiThread(() -> status.setText("Network scan failed: " + message));
            }
            runOnUiThread(() -> {
                discoverButton.setEnabled(true);
                discoveryResults.removeAllViews();
                if (found.isEmpty()) {
                    status.setText("No WorkWatch PC found. Check that the PC LAN server is running on the same network.");
                } else {
                    status.setText("Select your WorkWatch PC, then enter the pairing code.");
                    for (java.util.Map.Entry<String, String> entry : found.entrySet()) {
                        Button result = new Button(this);
                        result.setText(entry.getValue() + " · " + entry.getKey());
                        result.setOnClickListener(v -> {
                            serverInput.setText(entry.getKey());
                            status.setText("Server selected. Enter the 8-digit code from your PC.");
                        });
                        discoveryResults.addView(result, new LinearLayout.LayoutParams(
                                ViewGroup.LayoutParams.WRAP_CONTENT, dp(48)));
                    }
                }
            });
        });
    }

    private void pair() {
        final String base = serverInput.getText().toString().trim();
        final String code = codeInput.getText().toString().trim();
        if (!base.startsWith("https://") || base.length() > 300 || code.length() != 8) {
            status.setText("Enter an HTTPS WorkWatch address and the 8-digit code.");
            return;
        }
        final String endpoint;
        try {
            URL parsed = new URL(base);
            if (!"https".equalsIgnoreCase(parsed.getProtocol()) ||
                    parsed.getUserInfo() != null || parsed.getQuery() != null || parsed.getRef() != null) {
                status.setText("Use a valid HTTPS address only.");
                return;
            }
            endpoint = base.replaceAll("/+$", "") + "/api/tv-connect/pair";
        } catch (Exception ex) {
            status.setText("The WorkWatch address is invalid.");
            return;
        }

        pairButton.setEnabled(false);
        status.setText("Connecting securely to WorkWatch…");
        executor.execute(() -> {
            HttpURLConnection connection = null;
            try {
                JSONObject body = new JSONObject();
                body.put("pairingCode", code);
                body.put("displayName", "Ematic AGT419 TV");
                connection = (HttpURLConnection) new URL(endpoint).openConnection();
                connection.setRequestMethod("POST");
                connection.setConnectTimeout(8000);
                connection.setReadTimeout(8000);
                connection.setDoOutput(true);
                connection.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                connection.setRequestProperty("Accept", "application/json");
                byte[] payload = body.toString().getBytes(StandardCharsets.UTF_8);
                connection.setFixedLengthStreamingMode(payload.length);
                try (OutputStream output = connection.getOutputStream()) { output.write(payload); }
                int statusCode = connection.getResponseCode();
                InputStream stream = statusCode >= 200 && statusCode < 300
                        ? connection.getInputStream() : connection.getErrorStream();
                StringBuilder responseText = new StringBuilder();
                if (stream != null) {
                    try (BufferedReader reader = new BufferedReader(new InputStreamReader(stream, StandardCharsets.UTF_8))) {
                        String line;
                        while ((line = reader.readLine()) != null) responseText.append(line);
                    }
                }
                if (statusCode < 200 || statusCode >= 300) {
                    JSONObject error = new JSONObject(responseText.toString());
                    throw new Exception(error.optString("error", "Pairing failed (HTTP " + statusCode + ")."));
                }
                JSONObject result = new JSONObject(responseText.toString());
                String token = result.getString("deviceToken");
                saveToken(token);
                getSharedPreferences(PREFS, MODE_PRIVATE).edit().putString("server_url", base.replaceAll("/+$", "")).apply();
                pairedToken = token;
                pairedServer = base.replaceAll("/+$", "");
                runOnUiThread(() -> {
                    status.setText("Paired. Checking the connection to WorkWatch…");
                    codeInput.setEnabled(false);
                    pairButton.setText("Paired");
                });
                startHeartbeat();
            } catch (javax.net.ssl.SSLException ex) {
                runOnUiThread(() -> status.setText("Secure connection failed. Check that the TV trusts the WorkWatch HTTPS certificate and that the PC address is correct."));
            } catch (Exception ex) {
                final String message = ex.getMessage() == null ? "Pairing failed." : ex.getMessage();
                runOnUiThread(() -> {
                    status.setText(message);
                    pairButton.setEnabled(true);
                });
            } finally {
                if (connection != null) connection.disconnect();
            }
        });
    }

    // Heartbeats run only while this companion app is open on the TV.
    @Override protected void onResume() {
        super.onResume();
        refreshControlPermissionStatus();
        // If the TV owner opened Android settings to enable Accessibility,
        // resume the same pending consent prompt when they return.
        if (pendingControlSessionId != null && isAccessibilityServiceEnabled() && !controlPromptVisible) {
            String id = pendingControlSessionId;
            String token = pendingControlToken;
            if (token != null) showTvControlPrompt(id, token);
        }
    }

    private void refreshControlPermissionStatus() {
        if (controlStatus == null) return;
        boolean enabled = TvRemoteAccessibilityService.isConnected() || isAccessibilityServiceEnabled();
        if (activeControlSessionId != null) return;
        controlStatus.setText(enabled
                ? "Enabled · TV approval is required for every remote-control session"
                : "Not enabled · No remote control is possible");
    }

    private boolean isAccessibilityServiceEnabled() {
        String expected = getPackageName() + "/" + TvRemoteAccessibilityService.class.getName();
        String enabled = Secure.getString(getContentResolver(), Secure.ENABLED_ACCESSIBILITY_SERVICES);
        return enabled != null && java.util.Arrays.stream(enabled.split(":"))
                .anyMatch(item -> item.equalsIgnoreCase(expected));
    }

    private void pollTvControlRequest() {
        if (pairedServer == null || pairedToken == null || controlPromptVisible || activeControlSessionId != null) return;
        HttpURLConnection connection = null;
        try {
            connection = (HttpURLConnection) new URL(pairedServer + "/api/tv-control/device/pending").openConnection();
            connection.setConnectTimeout(4000);
            connection.setReadTimeout(4000);
            connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
            int code = connection.getResponseCode();
            if (code == 204) { pendingControlSessionId = null; pendingControlToken = null; return; }
            if (code < 200 || code >= 300) return;
            StringBuilder body = new StringBuilder();
            try (BufferedReader reader = new BufferedReader(new InputStreamReader(connection.getInputStream(), StandardCharsets.UTF_8))) {
                String line; while ((line = reader.readLine()) != null) body.append(line);
            }
            JSONObject request = new JSONObject(body.toString());
            String id = request.getString("sessionId");
            String token = request.getString("sessionToken");
            if (id.equals(pendingControlSessionId)) return;
            pendingControlSessionId = id;
            pendingControlToken = token;
            runOnUiThread(() -> showTvControlPrompt(id, token));
        } catch (Exception ignored) {
            // Retry on the next companion polling cycle.
        } finally {
            if (connection != null) connection.disconnect();
        }
    }

    private void showTvControlPrompt(String id, String token) {
        if (isFinishing() || controlPromptVisible) return;
        controlPromptVisible = true;
        if (!isAccessibilityServiceEnabled()) {
            new AlertDialog.Builder(this)
                    .setTitle("Remote control permission needed")
                    .setMessage("WorkWatch is requesting control of this TV, but Android Accessibility permission is not enabled. Enable it first, then the request can be approved.")
                    .setCancelable(false)
                    .setPositiveButton("Open settings", (dialog, which) -> {
                        controlPromptVisible = false;
                        startActivity(new Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS));
                    })
                    .setNegativeButton("Decline", (dialog, which) -> {
                        controlPromptVisible = false;
                        submitTvControlDecision(id, token, false);
                    }).show();
            return;
        }
        new AlertDialog.Builder(this)
                .setTitle("WorkWatch remote-control request")
                .setMessage("An administrator wants to control this TV using a touchpad, Back, Home and text entry. Allow only if you recognise and trust this WorkWatch PC. You can stop the session here at any time.")
                .setCancelable(false)
                .setPositiveButton("Allow control", (dialog, which) -> {
                    controlPromptVisible = false;
                    submitTvControlDecision(id, token, true);
                })
                .setNegativeButton("Decline", (dialog, which) -> {
                    controlPromptVisible = false;
                    submitTvControlDecision(id, token, false);
                }).show();
    }

    private void submitTvControlDecision(String id, String token, boolean accept) {
        executor.execute(() -> {
            HttpURLConnection connection = null;
            try {
                JSONObject body = new JSONObject();
                body.put("sessionToken", token);
                body.put("accept", accept);
                connection = (HttpURLConnection) new URL(pairedServer +
                        "/api/tv-control/device/sessions/" + id + "/decision").openConnection();
                connection.setRequestMethod("POST");
                connection.setConnectTimeout(5000);
                connection.setReadTimeout(5000);
                connection.setDoOutput(true);
                connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
                connection.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                byte[] payload = body.toString().getBytes(StandardCharsets.UTF_8);
                connection.setFixedLengthStreamingMode(payload.length);
                try (OutputStream output = connection.getOutputStream()) { output.write(payload); }
                int code = connection.getResponseCode();
                if (code < 200 || code >= 300) throw new Exception("The TV control request expired.");
                if (accept) {
                    activeControlSessionId = id;
                    activeControlToken = token;
                    runOnUiThread(() -> {
                        controlStatus.setText("ACTIVE · This TV is allowing remote control. Stop it here at any time.");
                        stopControlButton.setVisibility(View.VISIBLE);
                    });
                    startControlPolling();
                } else {
                    pendingControlSessionId = null;
                    pendingControlToken = null;
                    runOnUiThread(() -> controlStatus.setText("Remote-control request declined."));
                }
            } catch (Exception ex) {
                runOnUiThread(() -> controlStatus.setText(ex.getMessage() == null ? "Could not approve remote control." : ex.getMessage()));
            } finally {
                if (connection != null) connection.disconnect();
            }
        });
    }

    private void startControlPolling() {
        stopControlPolling();
        processedControlCommandIds.clear();
        controlPollExecutor = Executors.newSingleThreadScheduledExecutor();
        controlPollExecutor.scheduleWithFixedDelay(this::pollTvControlCommands, 0, 600, TimeUnit.MILLISECONDS);
    }

    private void pollTvControlCommands() {
        String id = activeControlSessionId;
        String token = activeControlToken;
        if (id == null || token == null || pairedServer == null || pairedToken == null) return;
        HttpURLConnection connection = null;
        try {
            connection = (HttpURLConnection) new URL(pairedServer +
                    "/api/tv-control/device/sessions/" + id + "/commands").openConnection();
            connection.setConnectTimeout(3000);
            connection.setReadTimeout(3000);
            connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
            connection.setRequestProperty("X-WorkWatch-Control-Token", token);
            int code = connection.getResponseCode();
            if (code == 409 || code == 401 || code == 404) {
                runOnUiThread(() -> finishLocalControl("Remote-control session ended."));
                return;
            }
            if (code < 200 || code >= 300) return;
            StringBuilder body = new StringBuilder();
            try (BufferedReader reader = new BufferedReader(new InputStreamReader(connection.getInputStream(), StandardCharsets.UTF_8))) {
                String line; while ((line = reader.readLine()) != null) body.append(line);
            }
            JSONArray commands = new JSONArray(body.toString());
            for (int i = 0; i < commands.length(); i++) {
                JSONObject command = commands.getJSONObject(i);
                String commandId = command.getString("id");
                // The server retains a command until its acknowledgement arrives. If
                // an executed command's acknowledgement is lost, retry only the ack.
                if (processedControlCommandIds.contains(commandId)) {
                    acknowledgeTvCommand(id, token, commandId);
                    continue;
                }
                String action = command.getString("action");
                boolean executed;
                switch (action) {
                    case "tap":
                        executed = TvRemoteAccessibilityService.tapNormalized(command.optInt("x"), command.optInt("y"));
                        break;
                    case "swipe":
                        executed = TvRemoteAccessibilityService.swipeNormalized(command.optInt("x"), command.optInt("y"),
                                command.optInt("endX"), command.optInt("endY"), command.optLong("durationMs", 350));
                        break;
                    case "back":
                        executed = TvRemoteAccessibilityService.back();
                        break;
                    case "home":
                        executed = TvRemoteAccessibilityService.home();
                        break;
                    case "text":
                        executed = TvRemoteAccessibilityService.setFocusedText(command.optString("text", ""));
                        break;
                    default:
                        executed = false;
                        break;
                }
                // Do not acknowledge a command that Android could not execute.
                // It remains available for retry and expires on the server after 15 seconds.
                if (executed) {
                    processedControlCommandIds.add(commandId);
                    acknowledgeTvCommand(id, token, commandId);
                }
            }
        } catch (Exception ignored) {
            // Temporary network errors are retried; commands expire server-side after 15 seconds.
        } finally {
            if (connection != null) connection.disconnect();
        }
    }

    private void acknowledgeTvCommand(String sessionId, String token, String commandId) {
        HttpURLConnection ack = null;
        try {
            ack = (HttpURLConnection) new URL(pairedServer + "/api/tv-control/device/sessions/" +
                    sessionId + "/commands/" + commandId + "/complete").openConnection();
            ack.setRequestMethod("POST");
            ack.setConnectTimeout(2500);
            ack.setReadTimeout(2500);
            ack.setRequestProperty("Authorization", "Bearer " + pairedToken);
            ack.setRequestProperty("X-WorkWatch-Control-Token", token);
            ack.getResponseCode();
        } catch (Exception ignored) {
        } finally {
            if (ack != null) ack.disconnect();
        }
    }

    private void stopControlPolling() {
        if (controlPollExecutor != null) {
            controlPollExecutor.shutdownNow();
            controlPollExecutor = null;
        }
    }

    private void finishLocalControl(String message) {
        stopControlPolling();
        activeControlSessionId = null;
        activeControlToken = null;
        processedControlCommandIds.clear();
        pendingControlSessionId = null;
        pendingControlToken = null;
        stopControlButton.setVisibility(View.GONE);
        controlStatus.setText(message);
    }

    private void stopTvControl() {
        String id = activeControlSessionId;
        String token = activeControlToken;
        if (id == null || token == null) return;
        stopControlPolling();
        activeControlSessionId = null;
        activeControlToken = null;
        executor.execute(() -> {
            HttpURLConnection connection = null;
            try {
                connection = (HttpURLConnection) new URL(pairedServer +
                        "/api/tv-control/device/sessions/" + id + "/stop").openConnection();
                connection.setRequestMethod("POST");
                connection.setConnectTimeout(4000);
                connection.setReadTimeout(4000);
                connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
                connection.setRequestProperty("X-WorkWatch-Control-Token", token);
                connection.getResponseCode();
            } catch (Exception ignored) {
            } finally {
                if (connection != null) connection.disconnect();
            }
        });
        finishLocalControl("Remote control stopped on this TV.");
    }

    private void startHeartbeat() {
        if (heartbeatExecutor != null) heartbeatExecutor.shutdownNow();
        heartbeatExecutor = Executors.newSingleThreadScheduledExecutor();
        heartbeatExecutor.scheduleAtFixedRate(() -> { sendHeartbeat(); pollTransfers(); pollScreenShareRequest(); pollTvControlRequest(); }, 0, 20, TimeUnit.SECONDS);
    }

    // A TV owner must approve the request, then approve Android's own capture dialog.
    private void pollScreenShareRequest() {
        if (pairedServer == null || pairedToken == null || screenPromptVisible) return;
        HttpURLConnection connection = null;
        try {
            connection = (HttpURLConnection) new URL(pairedServer + "/api/screen-share/device/pending").openConnection();
            connection.setConnectTimeout(5000);
            connection.setReadTimeout(5000);
            connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
            int code = connection.getResponseCode();
            if (code == 204) { pendingScreenSessionId = null; pendingScreenToken = null; return; }
            if (code < 200 || code >= 300) return;
            StringBuilder body = new StringBuilder();
            try (BufferedReader reader = new BufferedReader(new InputStreamReader(connection.getInputStream(), StandardCharsets.UTF_8))) {
                String line; while ((line = reader.readLine()) != null) body.append(line);
            }
            JSONObject request = new JSONObject(body.toString());
            String sessionId = request.getString("sessionId");
            String sessionToken = request.getString("sessionToken");
            if (sessionId.equals(pendingScreenSessionId)) return;
            pendingScreenSessionId = sessionId;
            pendingScreenToken = sessionToken;
            runOnUiThread(() -> showScreenSharePrompt(sessionId, sessionToken));
        } catch (Exception ignored) {
            // Poll again on the next heartbeat cycle.
        } finally {
            if (connection != null) connection.disconnect();
        }
    }

    private void showScreenSharePrompt(String sessionId, String sessionToken) {
        if (isFinishing() || screenPromptVisible) return;
        screenPromptVisible = true;
        new AlertDialog.Builder(this)
                .setTitle("WorkWatch screen-share request")
                .setMessage("An administrator is requesting to view this TV screen. If you allow it, Android will show a second system permission prompt. Your screen is not shared unless you approve both prompts.")
                .setCancelable(false)
                .setPositiveButton("Continue", (dialog, which) -> {
                    status.setText("Waiting for Android screen-capture permission…");
                    MediaProjectionManager manager = (MediaProjectionManager)
                            getSystemService(MEDIA_PROJECTION_SERVICE);
                    startActivityForResult(manager.createScreenCaptureIntent(), SCREEN_CAPTURE_REQUEST);
                })
                .setNegativeButton("Decline", (dialog, which) -> {
                    screenPromptVisible = false;
                    submitScreenDecision(sessionId, sessionToken, false, null, 0);
                    status.setText("Screen-share request declined.");
                })
                .show();
    }

    @Override protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != SCREEN_CAPTURE_REQUEST) return;
        screenPromptVisible = false;
        String sessionId = pendingScreenSessionId;
        String sessionToken = pendingScreenToken;
        if (sessionId == null || sessionToken == null) {
            status.setText("The screen-share request is no longer available.");
            return;
        }
        if (resultCode != RESULT_OK || data == null) {
            submitScreenDecision(sessionId, sessionToken, false, null, 0);
            status.setText("Android screen capture was not allowed. Nothing was shared.");
            return;
        }
        status.setText("Screen sharing approved. Starting secure live view…");
        submitScreenDecision(sessionId, sessionToken, true, data, resultCode);
    }

    private void submitScreenDecision(String sessionId, String sessionToken,
                                      boolean accept, Intent captureData, int resultCode) {
        executor.execute(() -> {
            HttpURLConnection connection = null;
            try {
                JSONObject body = new JSONObject();
                body.put("sessionToken", sessionToken);
                body.put("accept", accept);
                connection = (HttpURLConnection) new URL(pairedServer +
                        "/api/screen-share/device/sessions/" + sessionId + "/decision").openConnection();
                connection.setRequestMethod("POST");
                connection.setConnectTimeout(6000);
                connection.setReadTimeout(6000);
                connection.setDoOutput(true);
                connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
                connection.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                byte[] payload = body.toString().getBytes(StandardCharsets.UTF_8);
                connection.setFixedLengthStreamingMode(payload.length);
                try (OutputStream output = connection.getOutputStream()) { output.write(payload); }
                int code = connection.getResponseCode();
                if (code < 200 || code >= 300) throw new Exception("Screen-share request expired or could not be approved.");
                if (accept && captureData != null) {
                    Intent service = new Intent(this, TvScreenCaptureService.class);
                    service.putExtra(TvScreenCaptureService.EXTRA_SERVER, pairedServer);
                    service.putExtra(TvScreenCaptureService.EXTRA_DEVICE_TOKEN, pairedToken);
                    service.putExtra(TvScreenCaptureService.EXTRA_SESSION_ID, sessionId);
                    service.putExtra(TvScreenCaptureService.EXTRA_SESSION_TOKEN, sessionToken);
                    service.putExtra(TvScreenCaptureService.EXTRA_RESULT_CODE, resultCode);
                    service.putExtra(TvScreenCaptureService.EXTRA_RESULT_DATA, captureData);
                    if (Build.VERSION.SDK_INT >= 26) startForegroundService(service);
                    else startService(service);
                    runOnUiThread(() -> status.setText("LIVE · Your TV screen is being shared. Stop by closing this app or using Android's active screen-sharing controls."));
                }
            } catch (Exception ex) {
                runOnUiThread(() -> status.setText(ex.getMessage() == null ? "Could not update screen-share approval." : ex.getMessage()));
            } finally {
                if (connection != null) connection.disconnect();
                if (!accept) { pendingScreenSessionId = null; pendingScreenToken = null; }
            }
        });
    }

    private void pollTransfers() {
        if (pairedServer == null || pairedToken == null) return;
        HttpURLConnection connection = null;
        try {
            connection = (HttpURLConnection) new URL(pairedServer + "/api/tv-connect/device/transfers").openConnection();
            connection.setConnectTimeout(6000);
            connection.setReadTimeout(10000);
            connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
            int code = connection.getResponseCode();
            if (code == 401) throw new Exception("TV pairing was revoked. Pair this TV again.");
            if (code < 200 || code >= 300) throw new Exception("Transfer list unavailable (HTTP " + code + ").");
            StringBuilder body = new StringBuilder();
            try (BufferedReader reader = new BufferedReader(new InputStreamReader(connection.getInputStream(), StandardCharsets.UTF_8))) {
                String line; while ((line = reader.readLine()) != null) body.append(line);
            }
            JSONArray transfers = new JSONArray(body.toString());
            for (int i = 0; i < transfers.length(); i++) {
                JSONObject transfer = transfers.getJSONObject(i);
                String id = transfer.getString("id");
                if (!downloadedTransferIds.contains(id)) downloadTransfer(id, transfer.optString("fileName", "received-file"));
            }
        } catch (Exception ex) {
            // The heartbeat status is the primary connection indicator. Transfer polling
            // failures are retried on the next scheduled cycle.
        } finally {
            if (connection != null) connection.disconnect();
        }
    }

    private void downloadTransfer(String id, String originalName) {
        HttpURLConnection connection = null;
        File outputFile = null;
        try {
            String encodedId = java.net.URLEncoder.encode(id, "UTF-8");
            connection = (HttpURLConnection) new URL(pairedServer +
                    "/api/tv-connect/device/transfers/" + encodedId + "/download").openConnection();
            connection.setConnectTimeout(8000);
            connection.setReadTimeout(30000);
            connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
            int code = connection.getResponseCode();
            if (code < 200 || code >= 300) throw new Exception("Download failed (HTTP " + code + ").");

            File folder = getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS);
            if (folder == null) throw new Exception("TV storage is unavailable.");
            if (!folder.exists() && !folder.mkdirs()) throw new Exception("Could not create the downloads folder.");
            String safeName = new File(originalName.replace('\\', '/')).getName().replaceAll("[^A-Za-z0-9._ -]", "_");
            if (safeName.isEmpty() || safeName.equals(".") || safeName.equals("..")) safeName = "received-file";
            outputFile = new File(folder, System.currentTimeMillis() + "_" + safeName);
            try (InputStream input = connection.getInputStream();
                 FileOutputStream output = new FileOutputStream(outputFile)) {
                byte[] buffer = new byte[32768]; int count; long total = 0;
                while ((count = input.read(buffer)) != -1) {
                    total += count;
                    if (total > 100L * 1024 * 1024) throw new Exception("File exceeds the 100 MB transfer limit.");
                    output.write(buffer, 0, count);
                }
            }

            HttpURLConnection complete = null;
            try {
                complete = (HttpURLConnection) new URL(pairedServer +
                        "/api/tv-connect/device/transfers/" + encodedId + "/complete").openConnection();
                complete.setRequestMethod("POST");
                complete.setConnectTimeout(6000);
                complete.setReadTimeout(6000);
                complete.setRequestProperty("Authorization", "Bearer " + pairedToken);
                if (complete.getResponseCode() < 200 || complete.getResponseCode() >= 300)
                    throw new Exception("Downloaded, but server acknowledgement failed.");
            } finally {
                if (complete != null) complete.disconnect();
            }

            downloadedTransferIds.add(id);
            final File received = outputFile;
            runOnUiThread(() -> addReceivedFile(received));
        } catch (Exception ex) {
            if (outputFile != null && outputFile.exists()) outputFile.delete();
        } finally {
            if (connection != null) connection.disconnect();
        }
    }

    private void addReceivedFile(File file) {
        Button item = new Button(this);
        item.setText("Open · " + file.getName());
        item.setTextSize(14);
        item.setOnClickListener(v -> openReceivedFile(file));
        receivedFiles.addView(item, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, dp(48)));
    }

    private void openReceivedFile(File file) {
        try {
            Uri uri = FileProvider.getUriForFile(this, getPackageName() + ".files", file);
            String extension = "";
            int dot = file.getName().lastIndexOf('.');
            if (dot >= 0) extension = file.getName().substring(dot + 1).toLowerCase(java.util.Locale.ROOT);
            if ("apk".equals(extension) && Build.VERSION.SDK_INT >= 26 &&
                    !getPackageManager().canRequestPackageInstalls()) {
                status.setText("Allow WorkWatch TV Connect to install APKs in Android settings, then select the APK again. Android will still ask you to confirm installation.");
                Intent settings = new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                        Uri.parse("package:" + getPackageName()));
                startActivity(settings);
                return;
            }
            String mime = "apk".equals(extension) ? "application/vnd.android.package-archive" :
                    MimeTypeMap.getSingleton().getMimeTypeFromExtension(extension);
            if (mime == null) mime = "application/octet-stream";
            Intent view = new Intent(Intent.ACTION_VIEW);
            view.setDataAndType(uri, mime);
            view.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            startActivity(Intent.createChooser(view, "Open received file"));
        } catch (Exception ex) {
            status.setText("No compatible app could open this file: " + ex.getMessage());
        }
    }

    private void sendHeartbeat() {
        if (pairedServer == null || pairedToken == null) return;
        HttpURLConnection connection = null;
        try {
            connection = (HttpURLConnection) new URL(pairedServer + "/api/heartbeat").openConnection();
            connection.setRequestMethod("POST");
            connection.setConnectTimeout(6000);
            connection.setReadTimeout(6000);
            connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
            int code = connection.getResponseCode();
            if (code < 200 || code >= 300) throw new Exception("HTTP " + code);
            runOnUiThread(() -> status.setText("Connected to WorkWatch · TV is online"));
        } catch (Exception ex) {
            runOnUiThread(() -> status.setText("Paired, but WorkWatch is unreachable. Check the PC and trusted network."));
        } finally {
            if (connection != null) connection.disconnect();
        }
    }

    private void saveToken(String token) throws Exception {
        SecretKey key = getOrCreateKey();
        byte[] iv = new byte[12];
        new SecureRandom().nextBytes(iv);
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, key, new GCMParameterSpec(128, iv));
        byte[] encrypted = cipher.doFinal(token.getBytes(StandardCharsets.UTF_8));
        String value = Base64.encodeToString(iv, Base64.NO_WRAP) + ":" +
                Base64.encodeToString(encrypted, Base64.NO_WRAP);
        getSharedPreferences(PREFS, MODE_PRIVATE).edit().putString("device_token", value).apply();
    }

    private String loadToken() {
        try {
            String value = getSharedPreferences(PREFS, MODE_PRIVATE).getString("device_token", null);
            if (value == null) return null;
            String[] parts = value.split(":", 2);
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE, getOrCreateKey(),
                    new GCMParameterSpec(128, Base64.decode(parts[0], Base64.NO_WRAP)));
            return new String(cipher.doFinal(Base64.decode(parts[1], Base64.NO_WRAP)), StandardCharsets.UTF_8);
        } catch (Exception ex) {
            return null;
        }
    }

    private SecretKey getOrCreateKey() throws Exception {
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        if (store.containsAlias(KEY_ALIAS)) return (SecretKey) store.getKey(KEY_ALIAS, null);
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        generator.init(new KeyGenParameterSpec.Builder(KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setRandomizedEncryptionRequired(true)
                .build());
        return generator.generateKey();
    }

    @Override protected void onDestroy() {
        // Revoke any active remote-control session before the Activity's
        // executors are shut down. Use a bounded best-effort request so closing
        // the companion does not leave the PC viewer showing a live session.
        String controlId = activeControlSessionId;
        String controlToken = activeControlToken;
        activeControlSessionId = null;
        activeControlToken = null;
        stopControlPolling();
        if (controlId != null && controlToken != null && pairedServer != null && pairedToken != null) {
            Thread revoke = new Thread(() -> {
                HttpURLConnection connection = null;
                try {
                    connection = (HttpURLConnection) new URL(pairedServer +
                            "/api/tv-control/device/sessions/" + controlId + "/stop").openConnection();
                    connection.setRequestMethod("POST");
                    connection.setConnectTimeout(1200);
                    connection.setReadTimeout(1200);
                    connection.setRequestProperty("Authorization", "Bearer " + pairedToken);
                    connection.setRequestProperty("X-WorkWatch-Control-Token", controlToken);
                    connection.getResponseCode();
                } catch (Exception ignored) {
                } finally {
                    if (connection != null) connection.disconnect();
                }
            }, "WorkWatch-TV-Control-Revoke");
            revoke.start();
            try { revoke.join(1500); } catch (InterruptedException ex) { Thread.currentThread().interrupt(); }
        }
        try { stopService(new Intent(this, TvScreenCaptureService.class)); } catch (Exception ignored) { }
        executor.shutdownNow();
        if (heartbeatExecutor != null) heartbeatExecutor.shutdownNow();
        super.onDestroy();
    }
}
