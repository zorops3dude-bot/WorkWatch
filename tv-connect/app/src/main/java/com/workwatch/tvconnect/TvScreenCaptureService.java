package com.workwatch.tvconnect;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.graphics.Bitmap;
import android.graphics.PixelFormat;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.media.Image;
import android.media.ImageReader;
import android.media.projection.MediaProjection;
import android.media.projection.MediaProjectionManager;
import android.os.Build;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.IBinder;
import android.util.DisplayMetrics;

import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.ByteBuffer;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicBoolean;

public final class TvScreenCaptureService extends Service {
    public static final String EXTRA_SERVER = "server";
    public static final String EXTRA_DEVICE_TOKEN = "device_token";
    public static final String EXTRA_SESSION_ID = "session_id";
    public static final String EXTRA_SESSION_TOKEN = "session_token";
    public static final String EXTRA_RESULT_CODE = "result_code";
    public static final String EXTRA_RESULT_DATA = "result_data";
    private static final String CHANNEL = "workwatch_screen_share";
    private final ExecutorService network = Executors.newSingleThreadExecutor();
    private final AtomicBoolean stopped = new AtomicBoolean(false);
    private MediaProjection projection;
    private VirtualDisplay display;
    private ImageReader reader;
    private HandlerThread imageThread;
    private String server, deviceToken, sessionId, sessionToken;
    private long lastFrameAt;

    @Override public void onCreate() {
        super.onCreate();
        NotificationManager manager = getSystemService(NotificationManager.class);
        if (Build.VERSION.SDK_INT >= 26) {
            manager.createNotificationChannel(new NotificationChannel(
                    CHANNEL, "WorkWatch screen sharing", NotificationManager.IMPORTANCE_LOW));
        }
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent == null) { stopSelf(); return START_NOT_STICKY; }
        server = intent.getStringExtra(EXTRA_SERVER);
        deviceToken = intent.getStringExtra(EXTRA_DEVICE_TOKEN);
        sessionId = intent.getStringExtra(EXTRA_SESSION_ID);
        sessionToken = intent.getStringExtra(EXTRA_SESSION_TOKEN);
        int resultCode = intent.getIntExtra(EXTRA_RESULT_CODE, 0);
        Intent resultData = intent.getParcelableExtra(EXTRA_RESULT_DATA);
        Notification.Builder notificationBuilder = Build.VERSION.SDK_INT >= 26
                ? new Notification.Builder(this, CHANNEL) : new Notification.Builder(this);
        Notification notification = notificationBuilder
                .setContentTitle("WorkWatch screen sharing is active")
                .setContentText("Your TV screen is being shared. Open WorkWatch TV Connect to stop.")
                .setSmallIcon(android.R.drawable.presence_video_online)
                .setOngoing(true).build();
        startForeground(4201, notification);
        try {
            MediaProjectionManager manager = (MediaProjectionManager)
                    getSystemService(Context.MEDIA_PROJECTION_SERVICE);
            projection = manager.getMediaProjection(resultCode, resultData);
            if (projection == null) throw new IllegalStateException("Android did not grant screen capture.");
            startCapture();
        } catch (Exception ex) {
            stopSharing();
        }
        return START_NOT_STICKY;
    }

    private void startCapture() {
        DisplayMetrics metrics = new DisplayMetrics();
        android.view.WindowManager wm = (android.view.WindowManager) getSystemService(WINDOW_SERVICE);
        wm.getDefaultDisplay().getRealMetrics(metrics);
        int sourceWidth = metrics.widthPixels;
        int sourceHeight = metrics.heightPixels;
        float scale = Math.min(1f, 1280f / Math.max(sourceWidth, sourceHeight));
        int width = Math.max(1, Math.round(sourceWidth * scale));
        int height = Math.max(1, Math.round(sourceHeight * scale));
        reader = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 2);
        imageThread = new HandlerThread("WorkWatchTvCapture");
        imageThread.start();
        Handler handler = new Handler(imageThread.getLooper());
        reader.setOnImageAvailableListener(this::onImage, handler);
        projection.registerCallback(new MediaProjection.Callback() {
            @Override public void onStop() { stopSharing(); }
        }, handler);
        display = projection.createVirtualDisplay("WorkWatch TV screen",
                width, height, metrics.densityDpi, DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                reader.getSurface(), null, handler);
    }

    private void onImage(ImageReader source) {
        if (stopped.get() || System.currentTimeMillis() - lastFrameAt < 950) return;
        Image image = null;
        try {
            image = source.acquireLatestImage();
            if (image == null) return;
            Image.Plane plane = image.getPlanes()[0];
            ByteBuffer buffer = plane.getBuffer();
            int pixelStride = plane.getPixelStride();
            int rowStride = plane.getRowStride();
            int paddedWidth = rowStride / pixelStride;
            Bitmap padded = Bitmap.createBitmap(paddedWidth, image.getHeight(), Bitmap.Config.ARGB_8888);
            padded.copyPixelsFromBuffer(buffer);
            Bitmap frame = Bitmap.createBitmap(padded, 0, 0, image.getWidth(), image.getHeight());
            padded.recycle();
            java.io.ByteArrayOutputStream bytes = new java.io.ByteArrayOutputStream();
            frame.compress(Bitmap.CompressFormat.JPEG, 55, bytes);
            frame.recycle();
            byte[] jpeg = bytes.toByteArray();
            lastFrameAt = System.currentTimeMillis();
            network.execute(() -> uploadFrame(jpeg));
        } catch (Exception ignored) {
            // A later frame can recover; never persist captured pixels.
        } finally {
            if (image != null) image.close();
        }
    }

    private void uploadFrame(byte[] jpeg) {
        if (stopped.get()) return;
        HttpURLConnection connection = null;
        try {
            connection = (HttpURLConnection) new URL(server + "/api/screen-share/device/sessions/" +
                    sessionId + "/frame").openConnection();
            connection.setRequestMethod("POST");
            connection.setConnectTimeout(5000);
            connection.setReadTimeout(5000);
            connection.setDoOutput(true);
            connection.setFixedLengthStreamingMode(jpeg.length);
            connection.setRequestProperty("Authorization", "Bearer " + deviceToken);
            connection.setRequestProperty("X-WorkWatch-Screen-Token", sessionToken);
            connection.setRequestProperty("Content-Type", "image/jpeg");
            try (OutputStream out = connection.getOutputStream()) { out.write(jpeg); }
            int code = connection.getResponseCode();
            if (code == 401 || code == 404 || code == 409) stopSharing();
        } catch (Exception ignored) {
            // Network interruptions are retried by the next frame.
        } finally {
            if (connection != null) connection.disconnect();
        }
    }

    private void stopSharing() {
        if (!stopped.compareAndSet(false, true)) return;
        network.execute(() -> {
            HttpURLConnection connection = null;
            try {
                connection = (HttpURLConnection) new URL(server + "/api/screen-share/device/sessions/" +
                        sessionId + "/stop").openConnection();
                connection.setRequestMethod("POST");
                connection.setConnectTimeout(4000);
                connection.setReadTimeout(4000);
                connection.setRequestProperty("Authorization", "Bearer " + deviceToken);
                connection.setRequestProperty("X-WorkWatch-Screen-Token", sessionToken);
                connection.getResponseCode();
            } catch (Exception ignored) {
            } finally {
                if (connection != null) connection.disconnect();
                stopSelf();
            }
        });
    }

    @Override public void onDestroy() {
        if (!stopped.get() && server != null && sessionId != null) {
            new Thread(() -> {
                HttpURLConnection connection = null;
                try {
                    connection = (HttpURLConnection) new URL(server + "/api/screen-share/device/sessions/" +
                            sessionId + "/stop").openConnection();
                    connection.setRequestMethod("POST");
                    connection.setConnectTimeout(3000);
                    connection.setReadTimeout(3000);
                    connection.setRequestProperty("Authorization", "Bearer " + deviceToken);
                    connection.setRequestProperty("X-WorkWatch-Screen-Token", sessionToken);
                    connection.getResponseCode();
                } catch (Exception ignored) {
                } finally {
                    if (connection != null) connection.disconnect();
                }
            }, "WorkWatchStopShare").start();
        }
        stopped.set(true);
        if (display != null) display.release();
        if (reader != null) reader.close();
        if (projection != null) projection.stop();
        if (imageThread != null) imageThread.quitSafely();
        network.shutdown();
        super.onDestroy();
    }

    @Override public IBinder onBind(Intent intent) { return null; }
}
