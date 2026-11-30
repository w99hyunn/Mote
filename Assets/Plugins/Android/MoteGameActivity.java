package com.openframe.mote;

import android.os.Build;
import android.view.KeyEvent;
import android.view.View;
import android.window.OnBackInvokedCallback;
import android.window.OnBackInvokedDispatcher;
import androidx.core.graphics.Insets;
import androidx.core.view.ViewCompat;
import androidx.core.view.WindowInsetsCompat;
import com.unity3d.player.UnityPlayerGameActivity;

public final class MoteGameActivity extends UnityPlayerGameActivity {
    @androidx.annotation.Keep
    public interface KeyboardListener { void changed(float fraction); }

    @androidx.annotation.Keep
    public interface BackListener { void pressed(); }

    private BackListener backListener;
    private OnBackInvokedCallback backCallback;

    @androidx.annotation.Keep
    public void setBackListener(BackListener listener) {
        runOnUiThread(() -> {
            backListener = listener;
            if (Build.VERSION.SDK_INT >= 33 && backCallback == null) {
                backCallback = this::onBackPressed;
                getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                        OnBackInvokedDispatcher.PRIORITY_DEFAULT, backCallback);
            }
        });
    }

    @Override
    public boolean dispatchKeyEvent(KeyEvent event) {
        if (backListener != null && event.getKeyCode() == KeyEvent.KEYCODE_BACK) {
            WindowInsetsCompat insets = ViewCompat.getRootWindowInsets(getWindow().getDecorView());
            if (insets == null || !insets.isVisible(WindowInsetsCompat.Type.ime())) {
                if (event.getAction() == KeyEvent.ACTION_UP && !event.isCanceled()) onBackPressed();
                return true;
            }
        }
        return super.dispatchKeyEvent(event);
    }

    @Override
    public void onBackPressed() {
        if (backListener != null) backListener.pressed();
        else super.onBackPressed();
    }

    @Override
    protected void onDestroy() {
        if (Build.VERSION.SDK_INT >= 33 && backCallback != null) {
            getOnBackInvokedDispatcher().unregisterOnBackInvokedCallback(backCallback);
        }
        backListener = null;
        super.onDestroy();
    }

    private KeyboardListener keyboardListener;
    private float keyboardOverlapFraction;

    @androidx.annotation.Keep
    public void setKeyboardListener(KeyboardListener listener) {
        runOnUiThread(() -> {
            keyboardListener = listener;
            listener.changed(keyboardOverlapFraction);
        });
    }

    private void updateKeyboardOverlap(float fraction) {
        if (fraction == keyboardOverlapFraction) return;
        keyboardOverlapFraction = fraction;
        if (keyboardListener != null) keyboardListener.changed(fraction);
    }

    @Override
    protected void onCreateSurfaceView() {
        super.onCreateSurfaceView();
        View content = findViewById(android.R.id.content);
        // Unity 6.6 uses visible insets as padding on the game surface.
        // Pass through keyboard and navigation insets, but draw under the status bar.
        ViewCompat.setOnApplyWindowInsetsListener(content, (view, insets) -> {
            WindowInsetsCompat applied = ViewCompat.onApplyWindowInsets(view, insets);
            return new WindowInsetsCompat.Builder(applied)
                    .setInsets(WindowInsetsCompat.Type.statusBars(), Insets.NONE)
                    .build();
        });
        // Compare the IME to the actual game surface. Some devices already resize it.
        View surface = mSurfaceView;
        int[] position = new int[2];
        android.graphics.Rect visible = new android.graphics.Rect();
        surface.getViewTreeObserver().addOnGlobalLayoutListener(() -> {
            View window = getWindow().getDecorView();
            WindowInsetsCompat insets = ViewCompat.getRootWindowInsets(window);
            if (insets == null || !insets.isVisible(WindowInsetsCompat.Type.ime()) || surface.getHeight() == 0) {
                updateKeyboardOverlap(0f);
                return;
            }
            window.getWindowVisibleDisplayFrame(visible);
            window.getLocationOnScreen(position);
            int keyboardTop = position[1] + window.getHeight() - insets.getInsets(WindowInsetsCompat.Type.ime()).bottom;
            if (!visible.isEmpty()) keyboardTop = Math.min(keyboardTop, visible.bottom);
            surface.getLocationOnScreen(position);
            float overlap = position[1] + surface.getHeight() - keyboardTop;
            updateKeyboardOverlap(Math.max(0f, Math.min(1f, overlap / surface.getHeight())));
        });
        ViewCompat.requestApplyInsets(content);
    }
}
