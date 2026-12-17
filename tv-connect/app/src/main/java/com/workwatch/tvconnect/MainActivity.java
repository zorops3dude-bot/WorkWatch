package com.workwatch.tvconnect;

import android.app.Activity;
import android.os.Build;
import android.os.Bundle;
import android.graphics.Color;
import android.graphics.Typeface;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.LinearLayout;
import android.widget.TextView;

/** Initial Android TV shell. Network pairing and transfer are deliberately not
 * advertised as available until the authenticated protocol is implemented. */
public final class MainActivity extends Activity {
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

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().getDecorView().setSystemUiVisibility(0);
        getWindow().setStatusBarColor(Color.rgb(16, 19, 29));
        getWindow().setNavigationBarColor(Color.rgb(16, 19, 29));

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setGravity(Gravity.CENTER_VERTICAL);
        root.setPadding(dp(56), dp(32), dp(56), dp(32));
        root.setBackgroundColor(Color.rgb(16, 19, 29));

        TextView title = text("WorkWatch TV Connect",  thirty(), Color.WHITE, true);
        root.addView(title, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        TextView subtitle = text("Android TV companion", 18, Color.rgb(164, 175, 205), false);
        LinearLayout.LayoutParams subtitleParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        subtitleParams.topMargin = dp(8);
        root.addView(subtitle, subtitleParams);

        TextView status = text("Companion app installed", 22, Color.rgb(119, 220, 171), true);
        LinearLayout.LayoutParams statusParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        statusParams.topMargin = dp(38);
        root.addView(status, statusParams);

        TextView detail = text("This is the initial app foundation. Pairing and file transfer are not enabled yet.",
                16, Color.WHITE, false);
        LinearLayout.LayoutParams detailParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        detailParams.topMargin = dp(12);
        root.addView(detail, detailParams);

        TextView device = text("Device: " + Build.MODEL + "   ·   Android " + Build.VERSION.RELEASE,
                14, Color.rgb(164, 175, 205), false);
        LinearLayout.LayoutParams deviceParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        deviceParams.topMargin = dp(24);
        root.addView(device, deviceParams);
        setContentView(root);
    }

    private float thirty() { return 30f; }
}
