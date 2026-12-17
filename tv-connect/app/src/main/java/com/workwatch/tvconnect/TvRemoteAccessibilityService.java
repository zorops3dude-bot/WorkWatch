package com.workwatch.tvconnect;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.GestureDescription;
import android.graphics.Path;
import android.os.Build;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;

/**
 * Local accessibility bridge for explicitly approved WorkWatch TV control.
 * The service does not start remote sessions or accept network commands itself.
 * Future commands must pass through a paired, consented, expiring control session.
 */
public final class TvRemoteAccessibilityService extends AccessibilityService {
    private static volatile TvRemoteAccessibilityService instance;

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

    /** Touchpad coordinates are normalized to the 0..1000 range by the PC viewer. */
    public static boolean tapNormalized(int x, int y) {
        TvRemoteAccessibilityService service = instance;
        if (service == null) return false;
        android.util.DisplayMetrics metrics = service.getResources().getDisplayMetrics();
        return tap(Math.max(0, Math.min(1000, x)) * metrics.widthPixels / 1000f,
                Math.max(0, Math.min(1000, y)) * metrics.heightPixels / 1000f);
    }

    public static boolean swipeNormalized(int x, int y, int endX, int endY, long durationMs) {
        TvRemoteAccessibilityService service = instance;
        if (service == null) return false;
        android.util.DisplayMetrics metrics = service.getResources().getDisplayMetrics();
        return swipe(
                Math.max(0, Math.min(1000, x)) * metrics.widthPixels / 1000f,
                Math.max(0, Math.min(1000, y)) * metrics.heightPixels / 1000f,
                Math.max(0, Math.min(1000, endX)) * metrics.widthPixels / 1000f,
                Math.max(0, Math.min(1000, endY)) * metrics.heightPixels / 1000f,
                durationMs);
    }

    /** Coordinates are display pixels; callers must clamp them to current display bounds. */
    public static boolean tap(float x, float y) {
        TvRemoteAccessibilityService service = instance;
        if (service == null || Build.VERSION.SDK_INT < 24) return false;
        Path path = new Path();
        path.moveTo(x, y);
        GestureDescription gesture = new GestureDescription.Builder()
                .addStroke(new GestureDescription.StrokeDescription(path, 0, 90))
                .build();
        return service.dispatchGesture(gesture, null, null);
    }

    public static boolean swipe(float startX, float startY, float endX, float endY, long durationMs) {
        TvRemoteAccessibilityService service = instance;
        if (service == null || Build.VERSION.SDK_INT < 24) return false;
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
        TvRemoteAccessibilityService service = instance;
        return service != null && service.performGlobalAction(GLOBAL_ACTION_BACK);
    }

    public static boolean home() {
        TvRemoteAccessibilityService service = instance;
        return service != null && service.performGlobalAction(GLOBAL_ACTION_HOME);
    }

    /** Sets text only in the currently focused editable accessibility node. */
    public static boolean setFocusedText(String value) {
        TvRemoteAccessibilityService service = instance;
        if (service == null || value == null || value.length() > 2000) return false;
        AccessibilityNodeInfo root = service.getRootInActiveWindow();
        if (root == null) return false;
        try {
            AccessibilityNodeInfo focused = root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
            if (focused == null || !focused.isEditable()) return false;
            android.os.Bundle args = new android.os.Bundle();
            args.putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, value);
            return focused.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, args);
        } finally {
            root.recycle();
        }
    }
}
