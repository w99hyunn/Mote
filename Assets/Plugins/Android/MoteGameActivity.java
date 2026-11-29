package com.openframe.mote;

import android.view.View;
import androidx.core.graphics.Insets;
import androidx.core.view.ViewCompat;
import androidx.core.view.WindowInsetsCompat;
import com.unity3d.player.UnityPlayerGameActivity;

public final class MoteGameActivity extends UnityPlayerGameActivity {
    @androidx.annotation.Keep
    public interface KeyboardListener { void changed(float fraction); }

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
