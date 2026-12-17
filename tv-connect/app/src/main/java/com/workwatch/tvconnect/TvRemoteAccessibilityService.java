package com.workwatch.tvconnect;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.GestureDescription;
import android.graphics.Path;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;

import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * Local accessibility bridge for explicitly approved WorkWatch TV control.
 * The service does not start remote sessions or accept network commands itself.
 */
public final class TvRemoteAccessibilityService extends AccessibilityService {
    private static volatile TvRemoteAccessibilityService instance;
    private static final Handler MAIN = new Handler(Looper.getMainLooper());

    @Override public void onServiceConnected() {
        super.onServiceConnected();
        instance = this;
    }

    @Override public void onAccessibilityEvent(AccessibilityEvent event) {
        // No event contents are collected or transmitted.
    }

    @Override public void onInterrupt() {
        // Android is interrupting the accessibility service.
    }

    @Override public void onDestroy() {
        if (instance == this) instance = null;
        super.onDestroy();
    }

    public static boolean isConnected() {
        return instance != null;
    }

    /*
     * Accessibility APIs and active-window node operations are marshalled onto
     * Android's main thread. The command poller is a background executor; calling
     * these APIs directly from it is not safe on every Android TV implementation.
     */
    private static boolean onMainThread(java.util.concurrent.Callable<Boolean> action) {
        if (Looper.myLooper() == Looper.getMainLooper()) {
            try { return action.call(); } catch (Exception ignored) { return false; }
        }
        CountDownLatch done = new CountDownLatch(1);
        AtomicBoolean result = new AtomicBoolean(false);
        if (!MAIN.post(() -> {
            try { result.set(action.call()); }
            catch (Exception ignored) { result.set(false); }
            finally { done.countDown(); }
        })) return false;
        try {
            return done.await(2, TimeUnit.SECONDS) && result.get();
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();
            return false;
        }
    }

    /** Touchpad coordinates are normalized to the 0..1000 range by the PC viewer. */
    public static boolean tapNormalized(int x, int y) {
        return onMainThread(() -> {
            TvRemoteAccessibilityService service = instance;
            if (service == null || Build.VERSION.SDK_INT < 24) return false;
            android.util.DisplayMetrics metrics = service.getResources().getDisplayMetrics();
            float px = Math.max(0, Math.min(1000, x)) * metrics.widthPixels / 1000f;
            float py = Math.max(0, Math.min(1000, y)) * metrics.heightPixels / 1000f;
            return dispatchTap(service, px, py);
        });
    }

    public static boolean swipeNormalized(int x, int y, int endX, int endY, long durationMs) {
        return onMainThread(() -> {
            TvRemoteAccessibilityService service = instance;
            if (service == null || Build.VERSION.SDK_INT < 24) return false;
            android.util.DisplayMetrics metrics = service.getResources().getDisplayMetrics();
            float sx = Math.max(0, Math.min(1000, x)) * metrics.widthPixels / 1000f;
            float sy = Math.max(0, Math.min(1000, y)) * metrics.heightPixels / 1000f;
            float ex = Math.max(0, Math.min(1000, endX)) * metrics.widthPixels / 1000f;
            float ey = Math.max(0, Math.min(1000, endY)) * metrics.heightPixels / 1000f;
            return dispatchSwipe(service, sx, sy, ex, ey, durationMs);
        });
    }

    /** Coordinates are display pixels; callers must clamp them to current display bounds. */
    public static boolean tap(float x, float y) {
        return onMainThread(() -> {
            TvRemoteAccessibilityService service = instance;
            return service != null && Build.VERSION.SDK_INT >= 24 && dispatchTap(service, x, y);
        });
    }

    private static boolean dispatchTap(TvRemoteAccessibilityService service, float x, float y) {
        Path path = new Path();
        path.moveTo(x, y);
        GestureDescription gesture = new GestureDescription.Builder()
                .addStroke(new GestureDescription.StrokeDescription(path, 0, 90))
                .build();
        return service.dispatchGesture(gesture, null, null);
    }

    public static boolean swipe(float startX, float startY, float endX, float endY, long durationMs) {
        return onMainThread(() -> {
            TvRemoteAccessibilityService service = instance;
            return service != null && Build.VERSION.SDK_INT >= 24 &&
                    dispatchSwipe(service, startX, startY, endX, endY, durationMs);
        });
    }

    private static boolean dispatchSwipe(TvRemoteAccessibilityService service,
            float startX, float startY, float endX, float endY, long durationMs) {
        Path path = new Path();
        path.moveTo(startX, startY);
        path.lineTo(endX, endY);
        GestureDescription gesture = new GestureDescription.Builder()
                .addStroke(new GestureDescription.StrokeDescription(path, 0,
                        Math.max(120, Math.min(durationMs, 1500))))
                .build();
        return service.dispatchGesture(gesture, null, null);
    }

    public static boolean back() {
        return onMainThread(() -> {
            TvRemoteAccessibilityService service = instance;
            return service != null && service.performGlobalAction(GLOBAL_ACTION_BACK);
        });
    }

    public static boolean home() {
        return onMainThread(() -> {
            TvRemoteAccessibilityService service = instance;
            return service != null && service.performGlobalAction(GLOBAL_ACTION_HOME);
        });
    }

    /** Sets text only in the currently focused editable accessibility node. */
    public static boolean setFocusedText(String value) {
        return onMainThread(() -> {
            TvRemoteAccessibilityService service = instance;
            if (service == null || value == null || value.length() > 2000) return false;
            AccessibilityNodeInfo root = service.getRootInActiveWindow();
            if (root == null) return false;
            AccessibilityNodeInfo focused = null;
            try {
                focused = root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
                if (focused == null || !focused.isEditable()) return false;
                android.os.Bundle args = new android.os.Bundle();
                args.putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, value);
                return focused.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, args);
            } finally {
                if (focused != null) focused.recycle();
                root.recycle();
            }
        });
    }
}
