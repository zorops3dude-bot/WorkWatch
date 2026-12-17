package com.workwatch.tvconnect;

import android.app.Activity;
import android.os.Build;
import android.os.Bundle;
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

import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.HttpURLConnection;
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
    private Button pairButton;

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
        root.setGravity(Gravity.CENTER_VERTICAL);
        root.setPadding(dp(48), dp(24), dp(48), dp(24));
        root.setBackgroundColor(Color.rgb(16, 19, 29));

        root.addView(text("WorkWatch TV Connect", 30, Color.WHITE, true));
        addGap(root, 6);
        root.addView(text("Pair this TV with your WorkWatch dashboard", 17, Color.rgb(164, 175, 205), false));
        addGap(root, 24);

        root.addView(text("WorkWatch HTTPS address", 15, Color.WHITE, true));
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
        root.addView(text("Device: " + Build.MODEL + "  ·  Android " + Build.VERSION.RELEASE,
                13, Color.rgb(130, 142, 170), false));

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
    private void startHeartbeat() {
        if (heartbeatExecutor != null) heartbeatExecutor.shutdownNow();
        heartbeatExecutor = Executors.newSingleThreadScheduledExecutor();
        heartbeatExecutor.scheduleAtFixedRate(this::sendHeartbeat, 0, 20, TimeUnit.SECONDS);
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
        executor.shutdownNow();
        if (heartbeatExecutor != null) heartbeatExecutor.shutdownNow();
        super.onDestroy();
    }
}
